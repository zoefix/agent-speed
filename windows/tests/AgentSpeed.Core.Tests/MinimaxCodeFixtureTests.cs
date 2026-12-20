using System.Text.Json;
using AgentSpeed.Core.History;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// The shared MiniMax Code fixtures (<c>spec/fixtures/minimax</c>, <c>minimax-expected.json</c>, METRICS 4.24) through the
/// live source, the history and the paths, like <c>minimax_reference.py</c>: locations, the automatic entry, the startup,
/// history and unsupported scenarios, and three states of one database read in turn by one reader.
/// </summary>
public sealed class MinimaxCodeFixtureTests : IDisposable
{
    private static readonly Lazy<JsonDocument> Document = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureLocator.FixturesDirectory, "minimax-expected.json"))));

    private readonly TempDirectory _temp = new();

    public MinimaxCodeFixtureTests() => CopyDirectory(FixtureLocator.PathOf("minimax"), _temp.Combine("minimax"));

    public void Dispose() => _temp.Dispose();

    public static TheoryData<string> Scenarios() => ["history", "startup", "unsupported", "advisor"];

    private static JsonElement Expected => Document.Value.RootElement;

    private string Home => PathOf("minimax/home");

    private string PathOf(string relative) => _temp.Combine(relative.Split('/'));

    private string Relative(string path) => Path.GetRelativePath(_temp.Path, path).Replace('\\', '/');

    private string? AgentRelative(string? agentId)
    {
        if (agentId is null)
        {
            return null;
        }

        var hash = agentId.LastIndexOf('#');
        return Relative(agentId[..hash]) + agentId[hash..];
    }

    /// <summary>A scenario's roots: <c>@auto</c> is the automatic entry without variables and with the fixture home.</summary>
    private List<MinimaxCodeRoot> Roots(JsonElement scenario) =>
        [.. scenario.GetProperty("locations").EnumerateArray().Select(l => l.GetString()!)
            .Select(l => l == "@auto" ? MinimaxCodeRoot.Automatic : MinimaxCodeRoot.Location(PathOf(l)))];

    private IReadOnlyList<string> AutomaticFolders(Func<string, string?> environment) =>
        MinimaxCodePaths.AutomaticFolders(environment, Home, OperatingSystem.IsWindows());

    private IReadOnlyList<string> NoVariables() => AutomaticFolders(_ => null);

    [Fact]
    public void LocationsResolveToTheRuntimeDatabaseOnly()
    {
        foreach (var location in Expected.GetProperty("resolve").EnumerateObject())
        {
            var database = MinimaxCodeRoot.Location(PathOf(location.Name)).DatabaseNow;
            Assert.True(Text(location.Value) == (database is null ? null : Relative(database)), location.Name);
        }
    }

    [Fact]
    public void TheAutomaticEntryReadsTheDataFolderAndEveryProfile()
    {
        foreach (var testCase in Expected.GetProperty("automatic").EnumerateObject())
        {
            var env = testCase.Value.GetProperty("env").EnumerateObject().ToDictionary(e => e.Name,
                e => e.Name.EndsWith("_DIR", StringComparison.Ordinal) && e.Value.GetString()!.Trim().Length > 0
                    ? PathOf(e.Value.GetString()!) : e.Value.GetString());
            var folders = AutomaticFolders(key => env.GetValueOrDefault(key));
            var databases = MinimaxCodePaths.Databases([MinimaxCodeRoot.Automatic], () => folders).Select(Relative);
            Assert.Equal(testCase.Value.GetProperty("databases").EnumerateArray().Select(d => d.GetString()), databases);
        }

        Assert.Equal([".minimax", ".minimax-code", ".minimax-work"], NoVariables().Select(Path.GetFileName));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void TheLiveSourceReadsEveryScenario(string name)
    {
        var scenario = Expected.GetProperty("scenarios").GetProperty(name);
        var source = new MinimaxCodeSource(Roots(scenario), new Deduper(), NoVariables);
        Assert.Equal(scenario.GetProperty("databases").EnumerateArray().Select(d => d.GetString()), source.Databases().Select(Relative));

        // The history scenario reads every session: a start of day whose window starts at 0 takes them all.
        var todayStartMs = (scenario.TryGetProperty("sinceMs", out var since) ? since.GetInt64() : 0) + MonitorCore.BacklogWindowMs;
        var (updates, _, _, _) = source.Seed(todayStartMs);
        Assert.True(source.Available);
        Assert.All(updates, update => Assert.True(update.Seeded || update.ResponseCount == 0));
        Assert.Equal(name == "unsupported", source.Unsupported);
        if (name == "unsupported")
        {
            Assert.Equal(["minimax/old/v2/sqlite/runtime-state.sqlite"],
                source.Readers.Where(r => r.Status == MinimaxCodeStatus.Unsupported).Select(r => Relative(r.Path)));
        }

        AssertAgents(name, scenario.GetProperty("agents"), [.. source.Agents], updates);
        Assert.Empty(CreatedFiles());
    }

    /// <summary>The live fixture: three states copied over one database in turn and read again by the same reader.</summary>
    [Fact]
    public void OneReaderFollowsTheDatabaseThroughItsStates()
    {
        var live = Expected.GetProperty("live");
        var path = PathOf("minimax/live/v2/sqlite/runtime-state.sqlite");
        var reader = new MinimaxCodeReader(path, new SessionClaims(), 0, new Deduper());
        var updates = new List<MinimaxCodeUpdate>();
        var step = 0;
        foreach (var state in live.GetProperty("states").EnumerateArray().Select(s => s.GetString()!))
        {
            Overwrite(PathOf("minimax/live-states/" + state), path, step);
            var todayStartMs = live.GetProperty("sinceMs").GetInt64() + MonitorCore.BacklogWindowMs;
            var update = reader.Refresh(todayStartMs);
            Assert.NotNull(update);
            Assert.Equal(step == 0, update.Seeded);
            Assert.Empty(update.Removed);
            updates.Add(update);
            AssertAgents("live step " + step, live.GetProperty("steps")[step], [.. reader.Agents], updates);
            step++;
        }

        // The finished run_code step: its response and its call's result are live (METRICS 11.10), in that order.
        var second = updates[1].Completions;
        Assert.Equal(["minimaxCode:uuid-x", "run_code", "minimaxCode:uuid-y"],
            second.Select(c => c.Response?.Key ?? c.Call.Tool));
        Assert.True(second[0].IsCompletion);
        Assert.Empty(CreatedFiles());
    }

    /// <summary>The history scenario through the analysis: its days hold exactly the expected responses, its calls the expected actions.</summary>
    [Fact]
    public void TheHistoryHoldsTheScenarioResponsesAndActions()
    {
        var scenario = Expected.GetProperty("scenarios").GetProperty("history");
        var expected = scenario.GetProperty("agents").EnumerateObject().ToList();
        var responses = expected.SelectMany(a => a.Value.GetProperty("responses").EnumerateArray()).ToList();
        var actions = expected.SelectMany(a => a.Value.GetProperty("actions").EnumerateArray()).ToList();

        var roots = MinimaxCodePaths.Expand([MinimaxCodeRoot.Automatic], NoVariables);
        var locations = new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, []) { MinimaxCodeRoots = roots };
        var enabled = new HashSet<SourceKind> { SourceKind.MinimaxCode };
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        var report = analyzer.Run(locations, enabled, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.Equal(expected.Count, report.SessionsAnalyzed);
        Assert.Equal(expected.Select(a => a.Name).Order(StringComparer.Ordinal),
            analyzer.Entries.Keys.Select(AgentRelative).Order(StringComparer.Ordinal));

        var days = analyzer.Days(enabled);
        var byDay = responses.GroupBy(r => DateTimeOffset.FromUnixTimeMilliseconds(r.GetProperty("endMs").GetInt64()).ToString("yyyy-MM-dd"))
            .OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        Assert.Equal(byDay.Select(g => g.Key), days.Select(d => d.Day));
        foreach (var (want, day) in byDay.Zip(days))
        {
            Assert.Equal(
                (want.LongCount(), want.Sum(r => r.GetProperty("input").GetInt64()), want.Sum(r => r.GetProperty("cachedInput").GetInt64()),
                    want.Sum(r => r.GetProperty("cacheWriteInput").GetInt64()), want.Sum(r => r.GetProperty("output").GetInt64()), 0L),
                (day.Totals.Requests, day.Totals.Input, day.Totals.CachedInput, day.Totals.CacheWriteInput, day.Totals.Output, day.Totals.Reasoning));
            var models = want.GroupBy(r => r.GetProperty("model").GetString() ?? string.Empty)
                .ToDictionary(g => g.Key, g => (g.LongCount(), g.Sum(r => r.GetProperty("output").GetInt64())));
            Assert.Equal(models.OrderBy(m => m.Key, StringComparer.Ordinal),
                day.Models.ToDictionary(m => m.Model, m => (m.Requests, m.Output)).OrderBy(m => m.Key, StringComparer.Ordinal));
        }

        var records = analyzer.PerfRecords().Where(r => r.Source == SourceKind.MinimaxCode).ToList();
        Assert.Equal(actions.Count(a => a.GetProperty("resultMs").ValueKind != JsonValueKind.Null), records.Sum(r => r.Sums.ToolN));
        Assert.Equal(actions.Count(a => a.GetProperty("failed").ValueKind == JsonValueKind.True), records.Sum(r => r.Sums.ToolFailed));

        var again = analyzer.Run(locations, enabled, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.Equal((0, 0), (again.FilesAnalyzed, again.SessionsAnalyzed));
        Assert.Empty(CreatedFiles());
    }

    private void AssertAgents(string name, JsonElement wanted, List<MinimaxCodeAgent> agents, List<MinimaxCodeUpdate> updates)
    {
        var latest = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var (response, _, _, _) in updates.SelectMany(u => u.Completions))
        {
            if (response is null)
            {
                continue;
            }

            if (!latest.ContainsKey(response.Key))
            {
                order.Add(response.Key);
            }

            latest[response.Key] = response;
        }

        var byAgent = order.Select(key => latest[key]).GroupBy(r => AgentRelative(r.AgentId)!).ToDictionary(g => g.Key, g => g.ToList());
        var states = agents.ToDictionary(a => AgentRelative(a.Id)!);
        var parents = ParentLinks.Resolve(
            [.. agents.Select(a => new AgentLink(a.Id, LinkKind.MinimaxCodeSession, a.Id, a.ParentId, null))], StringComparer.Ordinal);
        Assert.Equal(wanted.EnumerateObject().Select(a => a.Name).Order(StringComparer.Ordinal), states.Keys.Order(StringComparer.Ordinal));
        foreach (var agent in wanted.EnumerateObject())
        {
            var want = agent.Value;
            var label = name + " " + agent.Name;
            var responses = want.GetProperty("responses").EnumerateArray().ToList();
            var records = byAgent.GetValueOrDefault(agent.Name) ?? [];
            Assert.Equal(responses.Select(r => r.GetProperty("key").GetString()), records.Select(r => r.Key));
            foreach (var (record, expected) in records.Zip(responses))
            {
                Compare(record, expected);
            }

            var state = states[agent.Name];
            Assert.True(want.GetProperty("project").GetString() == state.Project, label + " project");
            Assert.True(Text(want.GetProperty("cwdPath")) == state.CwdPath, label + " cwd");
            Assert.True(Text(want.GetProperty("model")) == state.Model, label + " model: " + state.Model);
            Assert.True(want.GetProperty("isSubagent").GetBoolean() == state.IsSubagent, label + " sub-agent");
            Assert.True(Text(want.GetProperty("parentId")) == AgentRelative(parents.GetValueOrDefault(state.Id)), label + " parent");
            Assert.True(want.GetProperty("phase").GetString() == ParserFixtureTests.PhaseName(state.Phase), label + " phase: " + state.Phase);
            Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("inFlightStartMs")) == state.InFlightStartMs, label + " in flight");
            Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("lastLineMs")) == state.LastLineMs, label + " last line: " + state.LastLineMs);
            Assert.True(want.GetProperty("malformedLines").GetInt32() == state.MalformedRows, label + " malformed");
            ParserFixtureTests.AssertActions(want, label, state.Work);
        }
    }

    private void Compare(ParsedResponse record, JsonElement want)
    {
        var label = record.Key;
        Assert.True(want.GetProperty("agentId").GetString() == AgentRelative(record.AgentId), label + " agent");
        Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("startMs")) == record.StartMs, label + " start: " + record.StartMs);
        Assert.True(want.GetProperty("endMs").GetInt64() == record.EndMs, label + " end: " + record.EndMs);
        Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("firstMs")) == record.FirstMs, label + " first: " + record.FirstMs);
        Assert.Equal(
            (want.GetProperty("input").GetInt64(), want.GetProperty("cachedInput").GetInt64(), want.GetProperty("cacheWriteInput").GetInt64(),
                want.GetProperty("cacheWrite1hInput").GetInt64(), want.GetProperty("output").GetInt64(), want.GetProperty("reasoning").GetInt64()),
            (record.Tokens.Input, record.Tokens.CachedInput, record.Tokens.CacheWriteInput, record.Tokens.CacheWrite1hInput, record.Tokens.Output,
                record.Tokens.Reasoning));
        Assert.Equal(Text(want.GetProperty("model")), record.Model);
        Assert.Equal(Text(want.GetProperty("provider")), record.Provider);
        Assert.Equal((want.GetProperty("final").GetBoolean(), want.GetProperty("fast").GetBoolean()), (record.Final, record.Fast));
        Assert.Equal((1L, SourceKind.MinimaxCode), (record.Requests, record.Source));
    }

    /// <summary>Writes a state's bytes into the database file itself (the same file, as the reference's copy does), with its own time.</summary>
    private static void Overwrite(string state, string path, int step)
    {
        using (var target = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            target.SetLength(0);
            target.Write(File.ReadAllBytes(state));
        }

        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc).AddMinutes(step));
    }

    private List<string> CreatedFiles() =>
        [.. Directory.EnumerateFiles(PathOf("minimax"), "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith("-wal", StringComparison.Ordinal) || f.EndsWith("-shm", StringComparison.Ordinal)
                || f.EndsWith("-journal", StringComparison.Ordinal))
            .Select(Relative)];

    private static string? Text(JsonElement element) => element.ValueKind == JsonValueKind.Null ? null : element.GetString();

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var folder in Directory.EnumerateDirectories(from))
        {
            CopyDirectory(folder, Path.Combine(to, Path.GetFileName(folder)));
        }
    }
}
