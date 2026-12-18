using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.OpenBitFun;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Traffic.Engine;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// OpenBitFun's rules one by one (METRICS 2.1, 4.21, 6.7, 6.9, 10.5): ledger records, the monitor with live updates, the location
/// lists and the traffic rows.
/// </summary>
public sealed class OpenBitFunSourceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly long _now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly long _todayStart;

    public OpenBitFunSourceTests()
    {
        _todayStart = _now - 3_600_000;
    }

    public void Dispose() => _temp.Dispose();

    private OpenBitFunWorkspace W => new(_temp.Path, _now);

    private string User => W.User;

    private string Home => W.Home;

    private string Ledger => W.Ledger;

    // Records

    [Fact]
    public void ARecordKeepsOnlyItsFieldsAndItsTokenRules()
    {
        var read = OpenBitFunLedger.Parse(Utf8("""
            {"version":1,"records":[
              1,
              {"session_id":"  ","timestamp":"2026-11-20T10:00:00Z","input_tokens":5},
              {"session_id":"s","input_tokens":5},
              {"session_id":"s","timestamp":"2026-11-20T10:00:00Z","input_tokens":5,"token_details":{"openbitfunModelRequest":
                {"version":1,"attemptId":"r1:attempt:1","startedAt":"soon"}}},
              {"session_id":"s","timestamp":"2026-11-20T10:00:01.5Z","turn_id":"t","input_tokens":100,"cached_tokens":250,"cache_write_tokens":9,
               "output_tokens":7,"effective_model_name":"wire","token_details":{"reasoningTokenCount":70,"openbitfunModelRequest":
                {"version":1.0,"attemptId":"r2:attempt:2","attemptIndex":2,"roundId":"r2","startedAt":"2026-11-20T09:59:58.25Z",
                 "outcome":"completed","responseModel":" echo ","requestedModel":"asked","usageKnown":true}}},
              {"session_id":"s","timestamp":"2026-11-20T10:00:02Z","input_tokens":10,"output_tokens":2,"effective_model_name":" m ",
               "token_details":{"openbitfunModelRequest":{"version":true,"attemptId":"r3:attempt:1"}}},
              {"session_id":"s","timestamp":"2026-11-20T10:00:03Z","input_tokens":10,"output_tokens":0,
               "token_details":{"openbitfunModelRequest":{"version":1,"attemptId":"r4:attempt:1","usageKnown":false}}},
              {"session_id":"s","timestamp":"2026-11-20T10:00:04Z","input_tokens":0,"output_tokens":0,"attemptIndex":"x"}
            ]}
            """));

        Assert.True(read.Readable);
        Assert.Equal(3, read.Malformed);
        Assert.Equal(["openbitfun:r1:attempt:1", "openbitfun:r2:attempt:2", "openbitfun:s@2026-11-20T10:00:02Z", "openbitfun:r4:attempt:1",
            "openbitfun:s@2026-11-20T10:00:04Z"], read.Records.Select(r => r.Key));
        Assert.Equal(["s", "s", "s", "s", "s", "s"], read.SessionIds);

        // A context's start falls back to the record's timestamp.
        Assert.Equal(Ts.Ms("2026-11-20T10:00:00Z"), read.Records[0].StartMs);

        var timed = read.Records[1];
        Assert.Equal((Ts.Ms("2026-11-20T09:59:58.250Z"), true, "t", "r2", "2", "completed", "100", "7"),
            (timed.StartMs, timed.HasContext, timed.TurnId, timed.RoundId, timed.AttemptIndex, timed.Outcome, timed.RawInput, timed.RawOutput));
        Assert.Equal(new Parsing.TokenCounts(100, 100, 0, 7, 7), timed.Tokens);
        Assert.Equal(("echo", false), (timed.Model, timed.Empty));

        // `version` true is no context: the record keeps its timestamp key and its own model.
        Assert.Equal((false, "m"), (read.Records[2].HasContext, read.Records[2].Model));
        Assert.True(read.Records[3].Empty);
        Assert.True(read.Records[4].Empty);
    }

    [Theory]
    [InlineData("""{"records":[]} x""")]
    [InlineData("""{"records":{}}""")]
    [InlineData("""{"version":1}""")]
    [InlineData("""[{"records":[]}]""")]
    [InlineData("""{"records":[{"session_id":"s","timestamp":"2026-11-20T10:00:00Z","input_tokens":NaN}]}""")]
    [InlineData("""{"records":[{"session_id":"s","timestamp":"2026-11-20T10:00""")]
    public void ADocumentThatIsNoObjectWithARecordsArrayIsUnreadable(string json)
    {
        Assert.False(OpenBitFunLedger.Parse(Utf8(json)).Readable);
        Assert.False(OpenBitFunLedger.Parse([0xEF, 0xBB, 0xBF, .. Utf8("""{"records":[]}""")]).Readable);
        Assert.False(OpenBitFunLedger.Parse([.. Utf8("""{"records":[{"session_id":"""), 0xC3, 0x28, .. Utf8("\"}]}")]).Readable);
    }

    [Fact]
    public void ALaterRecordsMemberReplacesAnEarlierOne()
    {
        var read = OpenBitFunLedger.Parse(Utf8("""
            {"records":[{"session_id":"a","timestamp":"2026-11-20T10:00:00Z","input_tokens":1}],
             "records":[{"session_id":"b","timestamp":"2026-11-20T10:00:00Z","input_tokens":1,"input_tokens":4}]}
            """));
        var record = Assert.Single(read.Records);
        Assert.Equal(("b", 4L), (record.SessionId, record.Tokens.Input));
    }

    /// <summary>Only <c>D.json</c> and <c>model-attempts/D.json</c> are ledger files: never temporary files, locks or the model totals.</summary>
    [Fact]
    public void OnlyDateFilesAreLedgerFiles()
    {
        foreach (var name in new[] { "2026-11-20.json", "model-attempts/2026-11-20.json", "model-attempts/2026-11-19.json", "2026-11-20.json.lock",
            ".2026-11-20.json.1.2.0.tmp", "2026-11-2.json", "2026-11-20.JSON", "model_stats.json", "model-attempts/2026-11-20.json.lock" })
        {
            OpenBitFunWorkspace.Write(Path.Combine(Ledger, name), """{"records":[]}""", _now);
        }

        Directory.CreateDirectory(Path.Combine(Ledger, "2026-11-21.json"));
        Assert.Equal(["model-attempts/2026-11-19.json", "model-attempts/2026-11-20.json", "2026-11-20.json"],
            OpenBitFunLedger.Files(Ledger).Select(f => Path.GetRelativePath(Ledger, f.Path).Replace('\\', '/')));
    }

    /// <summary>A <c>metadata.json</c> that does not parse keeps its folder a session; one without its id or too large does not.</summary>
    [Fact]
    public void TheSessionIndexKeepsFoldersWhoseMetadataDoesNotParse()
    {
        var sessions = Path.Combine(Home, "projects", "k1", "sessions");
        OpenBitFunWorkspace.Write(Path.Combine(sessions, "s1", "metadata.json"), """{"sessionId":"s1""", _now);
        OpenBitFunWorkspace.Write(Path.Combine(sessions, "s2", "metadata.json"), """{"schema_version":2}""", _now);
        OpenBitFunWorkspace.Write(Path.Combine(sessions, "s3", "metadata.json"), """{"sessionId":"other"}""", _now);
        OpenBitFunWorkspace.Write(Path.Combine(sessions, "s4", "metadata.json"), """{"sessionId":"s4","workspacePath":"C:\\work\\nova"}""", _now);
        Directory.CreateDirectory(Path.Combine(sessions, "s5"));
        using (var large = File.Create(Path.Combine(Directory.CreateDirectory(Path.Combine(sessions, "s6")).FullName, "metadata.json")))
        {
            large.SetLength(OpenBitFunFiles.MaxMetadata + 1);
        }

        OpenBitFunWorkspace.Write(Path.Combine(Home, "projects", "k0", "sessions", "s4", "metadata.json"), """{"sessionId":"s4"}""", _now);
        var index = new OpenBitFunIndex();
        index.Refresh([Home]);

        Assert.Equal(["s1", "s4", "s6"], index.Sessions.Keys.Order(StringComparer.Ordinal));
        Assert.Null(index.Sessions["s1"].Metadata);
        Assert.Null(index.Sessions["s6"].Metadata);
        Assert.Equal(Path.Combine(Home, "projects", "k0", "sessions", "s4"), index.Sessions["s4"].Folder);
    }

    // The monitor

    [Fact]
    public void SessionsSubAgentsAndLiveUpdatesThroughTheMonitor()
    {
        var t = _now - 120_000;
        W.Session("s1", t + 40_000, lastTurn: ("t1", "completed", t + 40_000));
        W.Session("s2", t + 30_000, lastTurn: ("t2", "completed", t + 30_000), parent: "s1");
        W.Turn("s1", 0, "t1", t, ("r1", 1, 600, 590, 3000));
        W.Turn("s2", 0, "t2", t + 10_000, ("r2", 1, 400, 380, 2000));
        var records = new List<string> { OpenBitFunWorkspace.Record("s1", "r1", "t1", t, 1000, 300), OpenBitFunWorkspace.Record("s2", "r2", "t2", t + 10_000, 800, 200), OpenBitFunWorkspace.Record("s3", "r3", "t3", t + 20_000, 500, 50) };
        W.WriteLedger(records, t + 41_000);

        using var core = Core([OpenBitFunRoot.Location(User), OpenBitFunRoot.Location(Home)]);
        var seed = core.Seed(_now, _todayStart, CancellationToken.None);
        Assert.Equal((1, 3), (seed.FilesRead, seed.Responses));
        Assert.Equal([Path.Combine(Home, "projects"), Ledger],
            core.WatchRoots.Where(r => r.Family == RootFamily.OpenBitFun).Select(r => r.Path).Order(StringComparer.Ordinal));

        var snapshot = Build(core);
        var agents = snapshot.Agents.ToDictionary(a => a.Id);
        var s1 = W.SessionFolder("s1");
        var s2 = W.SessionFolder("s2");
        Assert.Equal(new[] { Ledger + "#s3", s1, s2 }.Order(StringComparer.Ordinal), agents.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((false, (string?)null, "nova"), (agents[s1].IsSubagent, agents[s1].ParentId, agents[s1].Project));
        Assert.Equal((true, s1), (agents[s2].IsSubagent, agents[s2].ParentId));
        Assert.Equal("s3", agents[Ledger + "#s3"].Project);
        var status = snapshot.Sources.Single(s => s.Kind == SourceKind.OpenBitFun);
        Assert.Equal((true, 2, 550L, User), (status.Available, status.SessionCount, status.Today.Output, status.RootPath));

        // A new request of s1: its turn runs, so it waits; when the turn ends with the round's timing it is timed exactly.
        var start = _now - 20_000;
        records.Add(OpenBitFunWorkspace.Record("s1", "r4", "t4", start, 1200, 400));
        W.WriteLedger(records, _now - 9_000);
        W.Session("s1", _now - 9_000, lastTurn: ("t4", "inprogress", null));
        Assert.True(core.ProcessPaths([Path.Combine(Ledger, OpenBitFunPaths.RecordFolder, OpenBitFunWorkspace.LedgerName(start)), Path.Combine(s1, "metadata.json")],
            _now, _todayStart));
        Assert.Equal(550L, Build(core).Sources.Single(s => s.Kind == SourceKind.OpenBitFun).Today.Output);
        Assert.Equal(AgentPhase.Generating, Build(core).Agents.Single(a => a.Id == s1).Phase);

        W.Turn("s1", 1, "t4", start, ("r4", 1, 700, 650, 4000));
        W.Session("s1", _now - 5_000, lastTurn: ("t4", "completed", _now - 5_000));
        Assert.True(core.ProcessPaths([Path.Combine(s1, "metadata.json"), Path.Combine(s1, "turns", "turn-0001.json")], _now, _todayStart));
        var after = Build(core);
        Assert.Equal(950L, after.Sources.Single(s => s.Kind == SourceKind.OpenBitFun).Today.Output);
        Assert.Equal(AgentPhase.Idle, after.Agents.Single(a => a.Id == s1).Phase);
        Assert.Equal(start + 700 - 650 + 4000, after.Agents.Single(a => a.Id == s1).LastResponseEnd?.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ADisabledSourceIsNotReadAndAMissingOneIsNotDetected()
    {
        W.WriteLedger([OpenBitFunWorkspace.Record("s1", "r1", "t1", _now - 60_000, 100, 10)], _now - 50_000);
        using (var off = new MonitorCore(new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.Codex }),
            new SourceLocations("", "", "", "", []) { OpenBitFunRoots = [OpenBitFunRoot.Location(User)] }, _todayStart))
        {
            off.Seed(_now, _todayStart, CancellationToken.None);
            var status = Build(off).Sources.Single(s => s.Kind == SourceKind.OpenBitFun);
            Assert.Equal((false, 0L, 0), (status.Enabled, status.Today.Output, status.SessionCount));
        }

        using var missing = Core([OpenBitFunRoot.Ledger(_temp.Combine("none", "data", "token_usage", "records")),
            OpenBitFunRoot.Home(_temp.Combine("none", ".openbitfun"))]);
        missing.Seed(_now, _todayStart, CancellationToken.None);
        var none = Build(missing).Sources.Single(s => s.Kind == SourceKind.OpenBitFun);
        Assert.Equal((false, _temp.Combine("none")), (none.Available, none.RootPath));
        Assert.False(missing.AnyEnabledRootAvailable);

        // The folders appear: rediscovery starts the source over and reads today's records.
        Directory.CreateDirectory(_temp.Combine("none", ".openbitfun"));
        missing.Rediscover(_now, _todayStart, CancellationToken.None);
        var found = Build(missing).Sources.Single(s => s.Kind == SourceKind.OpenBitFun);
        Assert.Equal((true, _temp.Combine("none", ".openbitfun")), (found.Available, found.RootPath));
    }

    /// <summary>
    /// A ledger file the startup read skipped is read when it changes, with the window of the day it is read then: its records that
    /// end before it emit nothing (METRICS 4.21 <i>Reading</i>).
    /// </summary>
    [Fact]
    public void ASkippedLedgerFileIsReadWithTheWindowOfTheDayItChanges()
    {
        var old = _todayStart - 30 * 60_000;
        var file = Path.Combine(Ledger, OpenBitFunPaths.RecordFolder, OpenBitFunWorkspace.LedgerName(old));
        var other = Path.Combine(Ledger, OpenBitFunPaths.RecordFolder, OpenBitFunWorkspace.LedgerName(old - 86_400_000));
        OpenBitFunWorkspace.Write(file, "{\"records\":[" + OpenBitFunWorkspace.Record("s1", "r1", "t1", old, 100, 10) + "]}", old + 1_000);
        OpenBitFunWorkspace.Write(other, "{\"records\":[" + OpenBitFunWorkspace.Record("s2", "r3", "t3", old - 86_400_000, 100, 10) + "]}", old - 86_400_000);
        var source = new OpenBitFunSource([OpenBitFunRoot.Location(User)], new Parsing.Deduper());
        var (seeded, discovered, read, _) = source.Seed(_todayStart, _now);
        Assert.Equal((0, 2, 0), (seeded.Responses.Count, discovered, read));

        var late = _todayStart + 60_000;
        OpenBitFunWorkspace.Write(file, "{\"records\":[" + OpenBitFunWorkspace.Record("s1", "r1", "t1", old, 100, 10) + "," + OpenBitFunWorkspace.Record("s1", "r2", "t2", late, 200, 20) + "]}", _now);
        Assert.Equal(["openbitfun:r2:attempt:1"], source.Refresh([file], _now, _todayStart)!.Responses.Select(r => r.Response.Key));

        // A day later the window has moved with the day: a record of the day before ends before it.
        OpenBitFunWorkspace.Write(other, "{\"records\":[" + OpenBitFunWorkspace.Record("s2", "r3", "t3", old - 86_400_000, 100, 10) + "," + OpenBitFunWorkspace.Record("s2", "r4", "t4", late, 300, 30) + "]}",
            _now + 1_000);
        var nextDay = source.Rediscover(_todayStart + 86_400_000, _now + 86_400_000);
        Assert.Empty(nextDay?.Responses ?? []);
    }

    // Location lists

    [Fact]
    public void AUserDataFolderAndItsTokenUsageFolderNameOneLedgerUnlessOneIsAHome()
    {
        string Key(string relative) => LocationLists.LocationKey(_temp.Combine(relative.Split('/')), LocationFolder.OpenBitFun);
        Directory.CreateDirectory(_temp.Combine("obf", "data", "token_usage", "records"));
        Directory.CreateDirectory(_temp.Combine("both", "data", "token_usage", "records"));
        Directory.CreateDirectory(_temp.Combine("both", "projects"));
        Directory.CreateDirectory(_temp.Combine(".openbitfun", "projects"));

        Assert.Equal(Key("obf"), Key("obf/data/token_usage"));
        Assert.Equal(LocationPaths.Resolved(_temp.Combine("obf", "data", "token_usage", "records")), Key("obf"));
        Assert.NotEqual(Key("both"), Key("both/data/token_usage"));
        Assert.Equal(LocationPaths.Resolved(_temp.Combine("both")), Key("both"));
        Assert.Equal(LocationPaths.Resolved(_temp.Combine(".openbitfun")), Key(".openbitfun"));
        Assert.Equal(Key("later"), Key("later/data/token_usage"));
        Assert.NotEqual(Key(".openbitfun"), Key("obf"));

        var automatic = new[] { OpenBitFunRoot.Ledger(_temp.Combine("obf", "data", "token_usage", "records")).LocationKey,
            OpenBitFunRoot.Home(_temp.Combine(".openbitfun")).LocationKey };
        var lists = LocationLists.Automatic;
        Assert.Equal(LocationAddOutcome.AlreadyAutomatic, lists.Add(_temp.Combine("obf"), LocationFolder.OpenBitFun, automatic).Outcome);
        Assert.Equal(LocationAddOutcome.AlreadyAutomatic, lists.Add(_temp.Combine(".openbitfun"), LocationFolder.OpenBitFun, automatic).Outcome);
        (lists, var added) = lists.Add(_temp.Combine("both"), LocationFolder.OpenBitFun, automatic);
        Assert.Equal(LocationAddOutcome.Added, added);
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(_temp.Combine("both"), LocationFolder.OpenBitFun, automatic).Outcome);

        var chosen = LocationLists.Automatic.With(LocationFolder.OpenBitFun, [DataLocation.At(_temp.Combine("both"))]);
        Assert.Equal(LocationAddOutcome.RestoredAutomatic, chosen.Add(_temp.Combine("obf", "data", "token_usage"), LocationFolder.OpenBitFun, automatic).Outcome);
    }

    [Fact]
    public void TheListResolvesToTheAutomaticLedgerAndHomeThenTheUserLocations()
    {
        Assert.Equal((LocationFolder.OpenBitFun, "openbitfun"), (LocationFolders.Of(SourceKind.OpenBitFun), LocationFolder.OpenBitFun.Key()));
        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.OpenBitFun })
        {
            Locations = LocationLists.Automatic.With(LocationFolder.OpenBitFun,
                [DataLocation.Automatic, DataLocation.At(_temp.Combine("obf"))]),
        };
        var roots = SourceLocations.Resolve(configuration).OpenBitFunRoots;
        Assert.Equal([OpenBitFunRoot.Ledger(LocationPaths.Normalized(LiveMonitor.DefaultOpenBitFunLedger)),
            OpenBitFunRoot.Home(LocationPaths.Normalized(LiveMonitor.DefaultOpenBitFunHome)), OpenBitFunRoot.Location(_temp.Combine("obf"))], roots);
        Assert.Equal([OpenBitFunRoot.Location(_temp.Combine("one"))],
            SourceLocations.Resolve(new MonitorConfiguration(new HashSet<SourceKind>(), OpenBitFunRoot: _temp.Combine("one"))).OpenBitFunRoots);
        Assert.Equal(LocationRoots.Automatic(LocationFolder.OpenBitFun), [LiveMonitor.DefaultOpenBitFunLedger, LiveMonitor.DefaultOpenBitFunHome]);
        Assert.Equal(["records", "token_usage", "data"], AncestorNames(LiveMonitor.DefaultOpenBitFunLedger));
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable(OpenBitFunPaths.UserRootVariable) is not { Length: > 0 })
        {
            Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LiveMonitor.DefaultOpenBitFunLedger,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    // Performance score and traffic

    [Fact]
    public void OpenBitFunRecordsFirstTokenLatencyButNoActions()
    {
        Assert.True(PerfSources.RecordsLatency(SourceKind.OpenBitFun));
        Assert.False(PerfSources.NotRecorded(PerfComponentId.L, SourceKind.OpenBitFun));
        Assert.True(PerfSources.NotRecorded(PerfComponentId.N, SourceKind.OpenBitFun));
        Assert.Equal(SourceKind.OpenBitFun, History.SourceNames.Parse("openbitfun"));
        Assert.Equal("openbitfun", History.SourceNames.Of(SourceKind.OpenBitFun));
    }

    [Theory]
    [InlineData("classify-macos", 5, 3)]
    [InlineData("classify-windows", 2, 2)]
    [InlineData("classify-openbitfun-linux", 7, 5)]
    public void TheAppAndTheCliAreAgentsWithTheirWholeTrees(string name, int rows, int classified)
    {
        var document = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureLocator.FixturesDirectory, "traffic-cases.json")))!;
        var testCase = document["cases"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == name)!.AsObject();
        var classes = new TrafficCaseRunner(testCase).Run()["classes"]!.AsObject();
        var wanted = testCase["expected"]!["classes"]!.AsObject()
            .Where(pair => name.Contains("openbitfun", StringComparison.Ordinal) ? int.Parse(pair.Key, CultureInfo.InvariantCulture) is >= 101 and < 200
                : int.Parse(pair.Key, CultureInfo.InvariantCulture) is >= 1800 and < 1900)
            .ToList();

        Assert.Equal((rows, classified), (wanted.Count, wanted.Count(pair => pair.Value is not null)));
        foreach (var (pid, want) in wanted)
        {
            Assert.True(want?.GetValue<string>() == classes[pid]?.GetValue<string>(), $"{name} {pid}: got {classes[pid]?.ToJsonString() ?? "null"}");
        }
    }

    [Fact]
    public void OnlyTheAgentRuntimesExecutablesCount()
    {
        var mac = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.MacOS, "/Users/dev"));
        var windows = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.Windows, @"C:\Users\dev"));
        SourceKind? Mac(string exe) => mac.Source(exe, () => null, []);
        SourceKind? Win(string exe) => windows.Source(exe, () => null, []);

        Assert.Equal(SourceKind.OpenBitFun, Mac("/Applications/OpenBitFun.app/Contents/MacOS/openbitfun-desktop"));
        Assert.Equal(SourceKind.OpenBitFun, Mac("/home/dev/.local/bin/openbitfun"));
        Assert.Equal(SourceKind.OpenBitFun, Win(@"C:\Users\dev\AppData\Local\OpenBitFun\OpenBitFun-Desktop.exe"));
        Assert.Equal(SourceKind.OpenBitFun, Win(@"C:\Users\dev\.cargo\bin\openbitfun.exe"));
        Assert.Null(Mac("/Applications/OpenBitFun.app/Contents/MacOS/openbitfun-miniapp-shell"));
        Assert.Null(Mac("/Applications/OpenBitFun.app/Contents/MacOS/OpenBitFun"));
        Assert.Null(Win(@"C:\Users\dev\AppData\Local\OpenBitFun\openbitfun-miniapp-shell.exe"));
    }

    // Helpers

    private MonitorCore Core(IReadOnlyList<OpenBitFunRoot> roots) => new(
        new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.OpenBitFun }),
        new SourceLocations("", "", "", "", []) { OpenBitFunRoots = roots }, _todayStart);

    private SpeedSnapshot Build(MonitorCore core) => core.BuildSnapshot(_now, _todayStart, MonitorState.Running, observeLive: false).Snapshot;

    private static List<string> AncestorNames(string path) =>
        [Path.GetFileName(path), Path.GetFileName(Path.GetDirectoryName(path)!), Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!)];

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
