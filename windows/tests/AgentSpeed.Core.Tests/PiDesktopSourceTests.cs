using System.Globalization;
using System.Text.Json;
using AgentSpeed.Core.History;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Pi;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// PI-Desktop in the running monitor, its database, its relocation pointer and the daily history (METRICS 4.13 <i>PI-Desktop</i>),
/// beyond the shared fixtures.
/// </summary>
public sealed class PiDesktopSourceTests : IDisposable
{
    private const string Session = "11111111-2222-4333-8444-555555555555";
    private static readonly HashSet<SourceKind> Enabled = [SourceKind.Pi];

    private readonly TempDirectory _temp = new();
    private readonly long _now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000 * 1000;

    private long TodayStart => _now - 3_600_000;

    private string Data => _temp.Combine("home", ".pi-desktop");

    private string Root => Path.Combine(Data, "sessions");

    public void Dispose() => _temp.Dispose();

    // Reading

    /// <summary>The session file exists before its header does: the first complete line decides, whenever it comes.</summary>
    [Fact]
    public void ATranscriptFoundEmptyTakesItsFormatFromItsFirstLine()
    {
        var path = Write(Root, Session);
        using var core = Core(Root);
        core.Seed(_now, TodayStart, CancellationToken.None);
        File.AppendAllText(path, Header(_now - 9000)[..20]);
        core.ProcessPaths([path], _now, TodayStart);
        File.AppendAllText(path, Header(_now - 9000)[20..] + "\n" + User("u", _now - 8000) + "\n" + Answer("a", _now - 6000, "op-1", 1000, "stop", 40) + "\n");
        Assert.True(core.ProcessPaths([path], _now, TodayStart));

        var agent = Assert.Single(Build(core).Agents);
        Assert.Equal((SourceKind.Pi, "pi-desktop", "nova", AgentPhase.Idle), (agent.Source, agent.Project, agent.Model, agent.Phase));
        Assert.Equal(40, Build(core).Today.Output);
    }

    /// <summary>PI-Desktop replaces a transcript whenever an earlier row changes; the session keeps its name and counts once.</summary>
    [Fact]
    public void AReplacedTranscriptCountsOnceAndKeepsItsProjectAndEffort()
    {
        var path = Write(Root, Session, Header(_now - 9000), User("u", _now - 8000), Answer("a", _now - 6000, "op-1", 1000, "stop", 40),
            Answer("gone", _now - 4000, "op-2", 1000, "stop", 7));
        Database(Data, "CREATE TABLE projects (id INTEGER PRIMARY KEY, path TEXT); CREATE TABLE sessions (id TEXT, project_id INTEGER, thinking_level TEXT);"
            + $"INSERT INTO projects VALUES (1, 'C:\\work\\atlas'); INSERT INTO sessions VALUES ('{Session}', 1, 'high')");
        using var core = Core(Root);
        core.Seed(_now, TodayStart, CancellationToken.None);
        AssertSession(core, 47);

        var next = Write(Data, "next.tmp", Header(_now - 9000), User("u", _now - 8000), Answer("a", _now - 6000, "op-1", 1000, "stop", 40),
            Answer("again", _now - 2000, "op-3", 1000, "stop", 5));
        File.Move(next, path, overwrite: true);
        Assert.True(core.ProcessPaths([path], _now, TodayStart));

        // The removed answer stays in today's totals; the project does not fall back before the next rediscovery.
        AssertSession(core, 52);
    }

    /// <summary>A long session is replaced as a whole: no tool result is delivered again, also none whose action went long ago.</summary>
    [Fact]
    public void AToolResultReadAgainIsDeliveredOnce()
    {
        const int calls = WorkLog.MaxActions + 6;
        string[] lines = [Header(_now - 90_000), User("u", _now - 80_000), .. Enumerable.Range(0, calls).Select(i => Tool("t" + i, _now - 70_000 + i))];
        var results = new ResultCollector();
        var parser = PiParser.ForPath(Path.Combine(Root, Session + ".jsonl"), new Deduper());
        parser.CallSink = results;
        Feed.Lines(parser, new RecordingSink(), lines);
        Assert.Equal(calls, results.Results.Count);

        parser.Reset();
        Feed.Lines(parser, new RecordingSink(), [.. lines, Tool("last", _now - 1_000)]);
        Assert.Equal(calls + 1, results.Results.Count);
        Assert.Equal((WorkLog.MaxActions, _now - 1_000), (parser.WorkActions.Count, parser.WorkActions[^1].AtMs));
    }

    private void AssertSession(MonitorCore core, long output)
    {
        var snapshot = Build(core);
        var agent = Assert.Single(snapshot.Agents);
        Assert.Equal("atlas", agent.Project);
        Assert.Equal("high", agent.Current(ExecutionModeKind.Effort).Mode);
        Assert.Equal((output, 1), (snapshot.Today.Output, snapshot.Sources.Single(s => s.Kind == SourceKind.Pi).SessionCount));
    }

    /// <summary>A session is a main session wherever its file lies, also in a folder named after another session file.</summary>
    [Fact]
    public void ATranscriptInASubAgentsFolderIsAMainSession()
    {
        Write(Root, "parent", Header(_now - 9000), User("u", _now - 8000));
        var path = Write(Path.Combine(Root, "parent"), Session, Header(_now - 9000), User("u2", _now - 7000));
        using var core = Core(Root);
        core.Seed(_now, TodayStart, CancellationToken.None);

        var snapshot = Build(core);
        var agent = snapshot.Agents.Single(a => a.Id == path);
        Assert.Equal((false, (string?)null), (agent.IsSubagent, agent.ParentId));
        Assert.Equal(2, snapshot.Sources.Single(s => s.Kind == SourceKind.Pi).SessionCount);
    }

    /// <summary>A read that fails after the header was taken loses its lines, so the next read takes the header again.</summary>
    [Fact]
    public void AReadThatFailedTakesTheHeaderAgain()
    {
        var path = Write(Root, Session, Header(_now - 9000), User("u", _now - 8000));
        var parser = PiParser.ForPath(path, new Deduper());
        var tailer = new FileTailer(path);
        tailer.StartAt(new FileInfo(path).Length, StartAlignment.SkipPartialLine);
        parser.PrepareBatch(parser.NewBatch(), tailer.Offset);

        File.AppendAllText(path, Answer("a", _now - 6000, "op-1", 1000, "stop", 40) + "\n");
        var sink = new RecordingSink();
        var batch = parser.NewBatch();
        parser.PrepareBatch(batch, tailer.Offset);
        tailer.ReadAppended(batch);
        batch.ApplyTo(sink);

        Assert.True(parser.IsDesktop);
        Assert.Equal(["pi-desktop:op-1"], sink.Latest.Select(r => r.Key));
    }

    // Locations

    /// <summary>The checks of the reference's <c>check_pointer_file</c>.</summary>
    [Fact]
    public void ThePointerCountsOnlyAsASmallRegularFile()
    {
        var home = _temp.Combine("home");
        string? Variable(string name) => name == "XDG_CONFIG_HOME" ? _temp.Combine("cfg") : null;
        string Automatic() => PiDesktopPaths.AutomaticRoot(Variable, windows: false, macOS: false, home);
        var pointer = PiDesktopPaths.PointerPath(Variable, windows: false, macOS: false, home);
        var moved = _temp.Combine("moved");
        var folder = OperatingSystem.IsWindows() ? "/moved" : moved;
        var document = JsonSerializer.Serialize(new { version = 1, roots = new { data = folder, browser = folder }, backups = Array.Empty<string>() });
        Directory.CreateDirectory(Path.GetDirectoryName(pointer)!);

        Assert.Equal(Root, Automatic());
        File.WriteAllText(pointer, document);
        Assert.Equal(Path.GetFullPath(folder + "/sessions"), Automatic());
        File.WriteAllText(pointer, document[..^1]);
        Assert.Equal(Root, Automatic());
        File.WriteAllText(pointer, """{"roots":{"data":"/x\ud800"}}""");
        Assert.Equal(Root, Automatic());
        File.WriteAllText(pointer, document + new string(' ', 1024 * 1024));
        Assert.Equal(Root, Automatic());
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.Delete(pointer);
        File.WriteAllText(_temp.Combine("elsewhere.json"), document);
        File.CreateSymbolicLink(pointer, _temp.Combine("elsewhere.json"));
        Assert.Equal(Root, Automatic());
    }

    /// <summary>The folder the data left is a backup of the same sessions: only the one in force is read, and nothing counts twice.</summary>
    [Fact]
    public void MovedDataIsFollowedWhileRunning()
    {
        string[] lines = [Header(_now - 9000), User("u", _now - 8000), Answer("a", _now - 6000, "op-1", 1000, "stop", 40)];
        Write(Root, Session, lines);
        var pi = _temp.Combine("home", ".pi", "agent", "sessions");
        var moved = _temp.Combine("big", "pi", "sessions");
        var root = Root;
        using var core = Core([pi, root], () => [pi, root], () => root);
        core.Seed(_now, TodayStart, CancellationToken.None);
        Assert.Equal(40, Build(core).Today.Output);

        var path = Write(moved, Session, [.. lines, Answer("b", _now - 3000, "op-2", 1000, "stop", 5)]);
        root = moved;
        Assert.True(core.Rediscover(_now, TodayStart, CancellationToken.None));

        var snapshot = Build(core);
        Assert.Equal(path, Assert.Single(snapshot.Agents).Id);
        Assert.Equal(45, snapshot.Today.Output);
        Assert.Equal([pi, moved], core.Roots.Where(r => r.Family == RootFamily.Pi).Select(r => r.Path));
        core.Rediscover(_now, TodayStart, CancellationToken.None);
        Assert.Equal(1, core.TrackedFileCount);
    }

    [Fact]
    public void AUserLocationOfTheFormerFolderStays()
    {
        Write(Root, Session, Header(_now - 9000), User("u", _now - 8000));
        var root = Root;
        using var core = Core([root], () => [root], () => root, userRoots: [Root]);
        core.Seed(_now, TodayStart, CancellationToken.None);
        root = _temp.Combine("moved", "sessions");
        core.Rediscover(_now, TodayStart, CancellationToken.None);

        Assert.Equal([Root, root], core.Roots.Where(r => r.Family == RootFamily.Pi).Select(r => r.Path));
        Assert.Single(Build(core).Agents);
    }

    // pi.sqlite

    /// <summary>Each question stands on its own: what an older or newer schema lacks leaves the other answer.</summary>
    [Theory]
    [InlineData("CREATE TABLE sessions (id TEXT, thinking_level TEXT); INSERT INTO sessions VALUES ('s', 'low')", null, "low")]
    [InlineData("CREATE TABLE sessions (id TEXT, project_id INTEGER); CREATE TABLE projects (id INTEGER, path TEXT);"
        + "INSERT INTO sessions VALUES ('s', 4); INSERT INTO projects VALUES (4, '/work/atlas/')", "atlas", null)]
    [InlineData("CREATE TABLE sessions (id TEXT, project_id INTEGER, thinking_level TEXT); CREATE TABLE projects (id INTEGER, path TEXT);"
        + "INSERT INTO sessions VALUES ('s', NULL, 'omit')", null, null)]
    [InlineData("CREATE TABLE sessions (id TEXT, project_id INTEGER, thinking_level); CREATE TABLE projects (id INTEGER, path);"
        + "INSERT INTO sessions VALUES ('s', 4, 3); INSERT INTO projects VALUES (4, 5)", null, null)]
    [InlineData("CREATE TABLE other (id TEXT)", null, null)]
    public void WhatTheDatabaseLacksGivesNothing(string schema, string? project, string? effort)
    {
        var store = new PiDesktopStore(Database(_temp.Path, schema));
        store.Refresh(["s"]);

        Assert.Equal(project, store.Of("s").Project);
        Assert.Equal(effort, EffortAndSpeed.Effort(store.Of("s").Modes)?.Mode);
        Assert.False(store.Refresh(["s"]));
        Assert.Same(PiDesktopSession.None, store.Of("unknown"));
    }

    [Fact]
    public void AMissingDatabaseGivesNothing()
    {
        var store = new PiDesktopStore(PiDesktopPaths.DatabaseOf(Path.Combine(Root, Session + ".jsonl")));
        Assert.Equal(Path.Combine(Data, "pi.sqlite"), store.Path);
        Assert.False(store.Refresh([Session]));
        Assert.Same(PiDesktopSession.None, store.Of(Session));
        Assert.Equal(string.Empty, PiDesktopPaths.DatabaseOf("session.jsonl"));
    }

    // History

    /// <summary>The fixture folder analysed as a user location that names the data folder: the totals of its files' responses.</summary>
    [Fact]
    public void TheHistoryCountsEverySessionOnce()
    {
        var expected = JsonDocument.Parse(File.ReadAllBytes(FixtureLocator.PathOf("pi-desktop-expected.json"))).RootElement;
        var responses = expected.GetProperty("files").EnumerateObject().SelectMany(f => f.Value.GetProperty("responses").EnumerateArray()).ToList();
        var folder = _temp.Combine("data", "sessions");
        Directory.CreateDirectory(folder);
        var order = expected.GetProperty("order").EnumerateArray().Select(e => FixtureLocator.PathOf(e.GetString()!)).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            // Startup order decides who owns a forked key: the document's order.
            var copy = Path.Combine(folder, Path.GetFileName(order[i]));
            File.WriteAllBytes(copy, File.ReadAllBytes(order[i]));
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(i - order.Count));
        }

        Database(_temp.Combine("data"), "CREATE TABLE sessions (id TEXT)");
        var configuration = new MonitorConfiguration(Enabled, PiRoot: _temp.Combine("data"));
        using var store = HistoryStore.Open(_temp.Combine("store", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        var report = analyzer.Run(SourceLocations.Resolve(configuration), Enabled, TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(order.Count, report.FilesAnalyzed);
        var totals = analyzer.Days().Select(d => d.Totals).ToList();
        Assert.Equal(responses.Count, totals.Sum(t => t.Requests));
        Assert.Equal(responses.Sum(r => r.GetProperty("output").GetInt64()), totals.Sum(t => t.Output));
        Assert.Equal(0, analyzer.Run(SourceLocations.Resolve(configuration), Enabled, TimeZoneInfo.Utc, CancellationToken.None).FilesAnalyzed);
    }

    // Helpers

    private MonitorCore Core(params string[] roots) => Core(roots, null, null);

    private MonitorCore Core(string[] roots, Func<IReadOnlyList<string>>? automatic, Func<string>? desktop, string[]? userRoots = null) => new(
        new MonitorConfiguration(Enabled),
        new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, [], PiRoots: roots, PiAutomatic: automatic is not null)
        {
            PiDesktopRoot = desktop?.Invoke(),
            PiUserRoots = userRoots ?? [],
        },
        TodayStart)
    {
        AutomaticPiRoots = automatic ?? (() => []),
        AutomaticPiDesktopRoot = desktop ?? (() => string.Empty),
    };

    private SpeedSnapshot Build(MonitorCore core) =>
        core.BuildSnapshot(_now, TodayStart, MonitorState.Running, observeLive: false).Snapshot;

    private static string Write(string folder, string name, params string[] lines)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name.Contains('.') ? name : name + ".jsonl");
        File.WriteAllText(path, string.Concat(lines.Select(l => l + "\n")));
        return path;
    }

    private static string Database(string folder, string schema)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "pi.sqlite");
        using var writer = SqliteConnection.Open(path, SqliteOpenMode.ReadWriteCreate);
        writer.Execute(schema);
        return path;
    }

    private static string Header(long ms) =>
        "{\"type\":\"session\",\"schema\":2,\"sessionId\":\"" + Session + "\",\"createdAt\":\"" + Ts.Iso(ms) + "\"}";

    private static string User(string id, long ms) => Row("user", id, ms, "{\"status\":\"complete\"}");

    /// <summary>An answer whose stream opened at <paramref name="ms"/> and lasted as long as its whole request.</summary>
    private static string Answer(string id, long ms, string operation, long duration, string stop, long output) => Row("assistant", id, ms,
        "{\"status\":\"complete\",\"modelId\":\"nova\",\"usage\":{\"operationId\":\"" + operation + "\",\"inputTokens\":100,\"outputTokens\":"
        + output.ToString(CultureInfo.InvariantCulture) + ",\"modelCall\":{\"durationMs\":" + duration.ToString(CultureInfo.InvariantCulture)
        + ",\"stopReason\":\"" + stop + "\"}}}");

    /// <summary>A tool that ended after 5 ms.</summary>
    private static string Tool(string id, long ms) =>
        Row("tool", id, ms, "{}", "{\"type\":\"tool_call\",\"callId\":\"call-" + id + "\",\"name\":\"Read\",\"durationMs\":5}");

    private static string Row(string role, string id, long ms, string meta, string block = "") => "{\"type\":\"message\",\"role\":\"" + role
        + "\",\"id\":\"" + id + "\",\"createdAt\":\"" + Ts.Iso(ms) + "\",\"meta\":" + meta + ",\"blocks\":[" + block + "]}";
}
