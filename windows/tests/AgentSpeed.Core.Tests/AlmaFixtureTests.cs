using System.Text.Json;
using AgentSpeed.Core.Alma;
using AgentSpeed.Core.History;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// The shared Alma fixtures (<c>spec/fixtures/alma</c>, <c>alma-expected.json</c>, METRICS 4.25), like <c>alma_reference.py</c>: the
/// automatic folders, model values, the startup scenarios, one database read in turn through six states, and its dates in the history.
/// </summary>
public sealed class AlmaFixtureTests : IDisposable
{
    private static readonly Lazy<JsonDocument> Document = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureLocator.FixturesDirectory, "alma-expected.json"))));

    private readonly TempDirectory _temp = new();

    public AlmaFixtureTests() => CopyDirectory(FixtureLocator.PathOf("alma"), _temp.Combine("alma"));

    public void Dispose() => _temp.Dispose();

    public static TheoryData<string> Scenarios() => ["startup", "copyAlone", "fewTables"];

    private static JsonElement Expected => Document.Value.RootElement;

    private string PathOf(string relative) => _temp.Combine(relative.Split('/'));

    private string Relative(string path) => Path.GetRelativePath(_temp.Path, path).Replace('\\', '/');

    private string? AgentRelative(string? agentId)
    {
        if (agentId is null)
        {
            return null;
        }

        var hash = agentId.IndexOf('#', _temp.Path.Length);
        return Relative(agentId[..hash]) + agentId[hash..];
    }

    [Fact]
    public void TheAutomaticEntryIsTheDataFolderOfEachPlatform()
    {
        foreach (var wanted in Expected.GetProperty("automatic").EnumerateArray())
        {
            var env = wanted.GetProperty("env").EnumerateObject().ToDictionary(e => e.Name, e => e.Value.GetString());
            var platform = wanted.GetProperty("platform").GetString();
            var folders = AlmaPaths.AutomaticFolders(name => env.GetValueOrDefault(name), platform == "windows", platform == "macos",
                wanted.GetProperty("home").GetString()!);
            Assert.Equal(Strings(wanted.GetProperty("folders")), folders);
        }
    }

    [Fact]
    public void AModelIsSplitFromItsProvider()
    {
        foreach (var model in Expected.GetProperty("models").EnumerateObject())
        {
            Assert.Equal((Text(model.Value[0]), Text(model.Value[1])), AlmaCalls.Split(model.Name));
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void TheLiveSourceReadsEveryScenario(string name)
    {
        var scenario = Expected.GetProperty("scenarios").GetProperty(name);
        var databases = Strings(scenario.GetProperty("databases"));
        var unsupported = Strings(scenario.GetProperty("unsupported"));
        var source = new AlmaSource([.. Strings(scenario.GetProperty("locations")).Select(PathOf)], new Deduper());
        var (updates, discovered, read, _) = source.Seed(TodayOf(scenario));

        Assert.True(source.Available);
        Assert.Equal((databases.Count, databases.Count - unsupported.Count), (discovered, read));
        Assert.Equal(databases, source.Readers.Select(r => Relative(r.Path)));
        Assert.Equal(unsupported, source.Readers.Where(r => r.Status == AlmaStatus.Unsupported).Select(r => Relative(r.Path)));
        Assert.Equal((unsupported.Count > 0, 0), (source.Unsupported, source.UnreadableCount));
        Assert.All(updates, update => Assert.True(update.Seeded || update.Responses.Count == 0));
        Assert.All(updates.SelectMany(u => u.Responses), r => Assert.True(r.Completion));
        AssertRead(name, scenario, source, updates.SelectMany(u => u.Responses).ToDictionary(r => r.Response.Key, r => r.Response));
        Assert.Empty(CreatedFiles());
    }

    /// <summary>Six states copied over one database: new steps, a turn that ends, a steered turn, rows that moved, a deleted thread.</summary>
    [Fact]
    public void OneReaderFollowsTheDatabaseThroughItsStates()
    {
        var live = Expected.GetProperty("live");
        var database = live.GetProperty("database").GetString()!;
        var source = new AlmaSource([Path.GetDirectoryName(PathOf(database))!], new Deduper());
        var responses = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
        var completions = new List<string>();
        var step = 0;
        foreach (var state in Strings(live.GetProperty("states")))
        {
            Overwrite("alma/live-states/" + state, database, step);
            foreach (var update in step == 0 ? source.Seed(TodayOf(live)).Updates : source.Refresh())
            {
                // In the last two states the rows are not where they were: the startup window is read again, silently.
                Assert.True(update.Responses.Count == 0 || update.Seeded == (step is 0 or >= 4), "live step " + step);
                Assert.Empty(update.Removed);
                foreach (var (response, completion) in update.Responses)
                {
                    responses[response.Key] = response;
                    if (completion)
                    {
                        completions.Add(response.Key);
                    }
                }
            }

            AssertRead("live step " + step, live.GetProperty("steps")[step], source, responses);
            step++;
        }

        Assert.Equal(responses.Keys.Order(StringComparer.Ordinal), completions.Order(StringComparer.Ordinal));
        Assert.Empty(source.Refresh());
        Assert.Empty(CreatedFiles());
    }

    /// <summary>The dates before and after Alma's clean-up, stored by the rule for fewer rows, and an analysis that starts after it.</summary>
    [Fact]
    public void TheHistoryKeepsTheDatesThatLostRows()
    {
        var history = Expected.GetProperty("history");
        var database = history.GetProperty("database").GetString()!;
        var stored = new SortedDictionary<string, (AlmaDateStats Stats, List<ParsedResponse> Responses)>(StringComparer.Ordinal);
        var step = 0;
        foreach (var state in Strings(history.GetProperty("states")))
        {
            Overwrite("alma/history-states/" + state, database, step);
            foreach (var (date, found) in Dates(database))
            {
                if (!stored.TryGetValue(date, out var before) || found.Stats.Rows >= before.Stats.Rows)
                {
                    stored[date] = found;
                }
            }

            AssertDates("history step " + step, history.GetProperty("steps")[step], stored);
            step++;
        }

        AssertDates("fresh", history.GetProperty("fresh"), Dates(database));
        Assert.Empty(CreatedFiles());
    }

    private SortedDictionary<string, (AlmaDateStats Stats, List<ParsedResponse> Responses)> Dates(string relative)
    {
        using var database = AlmaDatabase.Open(PathOf(relative));
        var stats = database.DateStats();
        var responses = HistoryAnalyzer.AlmaResponses(database, stats.Keys);
        var dates = new SortedDictionary<string, (AlmaDateStats Stats, List<ParsedResponse> Responses)>(StringComparer.Ordinal);
        foreach (var (date, counts) in stats)
        {
            dates[date] = (counts, responses[date]);
        }

        return dates;
    }

    private void AssertDates(string name, JsonElement wanted,
        SortedDictionary<string, (AlmaDateStats Stats, List<ParsedResponse> Responses)> dates)
    {
        Assert.Equal(wanted.EnumerateObject().Select(d => d.Name).Order(StringComparer.Ordinal), dates.Keys);
        foreach (var date in wanted.EnumerateObject())
        {
            long Of(string count) => date.Value.GetProperty(count).GetInt64();
            var (stats, responses) = dates[date.Name];
            Assert.Equal(new AlmaDateStats(Of("ops"), Of("stepCount"), Of("steps"), Of("aux"), Of("usage")), stats);
            AssertResponses(name + " " + date.Name, date.Value.GetProperty("responses"), responses);
        }
    }

    /// <summary>Every agent of the source with its calls, and the calls whose agent is not tracked.</summary>
    private void AssertRead(string name, JsonElement wanted, AlmaSource source, Dictionary<string, ParsedResponse> responses)
    {
        var agents = source.Agents.ToDictionary(a => AgentRelative(a.Id)!);
        var expected = wanted.GetProperty("agents").EnumerateObject().ToList();
        Assert.Equal(expected.Select(a => a.Name).Order(StringComparer.Ordinal), agents.Keys.Order(StringComparer.Ordinal));
        var parents = ParentLinks.Resolve(
            [.. agents.Values.Select(a => new AgentLink(a.Id, LinkKind.AlmaThread, a.Id, a.ParentId, null))], StringComparer.Ordinal);
        foreach (var (key, want) in expected.Select(a => (a.Name, a.Value)))
        {
            var agent = agents[key];
            var label = name + " " + key;
            Assert.True(want.GetProperty("project").GetString() == agent.Project, label + " project: " + agent.Project);
            Assert.True(Text(want.GetProperty("cwdPath")) == agent.CwdPath, label + " cwd: " + agent.CwdPath);
            Assert.True(Text(want.GetProperty("model")) == agent.Model, label + " model: " + agent.Model);
            Assert.True(want.GetProperty("isSubagent").GetBoolean() == agent.IsSubagent, label + " sub-agent");
            Assert.True(Text(want.GetProperty("parentId")) == AgentRelative(parents.GetValueOrDefault(agent.Id)), label + " parent");
            Assert.True(want.GetProperty("phase").GetString() == ParserFixtureTests.PhaseName(agent.Phase), label + " phase: " + agent.Phase);
            Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("inFlightStartMs")) == agent.InFlightStartMs, label + " in flight");
            Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("lastLineMs")) == agent.LastLineMs, label + " last line: " + agent.LastLineMs);
            Assert.True(want.GetProperty("malformedLines").GetInt32() == agent.MalformedRows, label + " malformed: " + agent.MalformedRows);
            AssertResponses(label, want.GetProperty("responses"), Ordered(responses.Values.Where(r => r.AgentId == agent.Id)));
        }

        var tracked = agents.Values.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        AssertResponses(name + " others", wanted.GetProperty("others"), Ordered(responses.Values.Where(r => !tracked.Contains(r.AgentId))));
    }

    private void AssertResponses(string label, JsonElement wanted, List<ParsedResponse> responses)
    {
        var expected = wanted.EnumerateArray().ToList();
        Assert.True(expected.Select(r => r.GetProperty("key").GetString()).SequenceEqual(responses.Select(r => r.Key)),
            label + ": " + string.Join(", ", responses.Select(r => r.Key)));
        foreach (var (want, response) in expected.Zip(responses))
        {
            long Of(string name) => want.GetProperty(name).GetInt64();
            var key = label + " " + response.Key;
            Assert.True(want.GetProperty("agentId").GetString() == AgentRelative(response.AgentId), key + " agent: " + response.AgentId);
            Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("startMs")) == response.StartMs, key + " start: " + response.StartMs);
            Assert.True(Of("endMs") == response.EndMs, key + " end: " + response.EndMs);
            Assert.True(ParserFixtureTests.NullableLong(want.GetProperty("firstMs")) == response.FirstMs, key + " first: " + response.FirstMs);
            Assert.Equal((Of("input"), Of("cachedInput"), Of("cacheWriteInput"), Of("cacheWrite1hInput"), Of("output"), Of("reasoning")),
                (response.Tokens.Input, response.Tokens.CachedInput, response.Tokens.CacheWriteInput, response.Tokens.CacheWrite1hInput,
                    response.Tokens.Output, response.Tokens.Reasoning));
            Assert.Equal((Text(want.GetProperty("model")), Text(want.GetProperty("provider"))), (response.Model, response.Provider));
            Assert.Equal((want.GetProperty("final").GetBoolean(), want.GetProperty("fast").GetBoolean()), (response.Final, response.Fast));
            Assert.Equal((Of("requestCount"), SourceKind.Alma), (response.Requests, response.Source));
        }
    }

    private static List<ParsedResponse> Ordered(IEnumerable<ParsedResponse> responses)
    {
        List<ParsedResponse> ordered = [.. responses];
        ordered.Sort(AlmaCalls.InTimeOrder);
        return ordered;
    }

    private static long TodayOf(JsonElement scenario) => scenario.GetProperty("sinceMs").GetInt64() + MonitorCore.BacklogWindowMs;

    /// <summary>Writes a state's bytes into the database file itself (the same file, as SQLite writes it), with its own time.</summary>
    private void Overwrite(string state, string database, int step)
    {
        using (var target = new FileStream(PathOf(database), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            target.SetLength(0);
            target.Write(File.ReadAllBytes(PathOf(state)));
        }

        File.SetLastWriteTimeUtc(PathOf(database), new DateTime(2027, 1, 15, 8, 0, 0, DateTimeKind.Utc).AddMinutes(step));
    }

    private List<string> CreatedFiles() =>
        [.. Directory.EnumerateFiles(PathOf("alma"), "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith("-wal", StringComparison.Ordinal) || f.EndsWith("-shm", StringComparison.Ordinal)
                || f.EndsWith("-journal", StringComparison.Ordinal))
            .Select(Relative)];

    private static List<string> Strings(JsonElement values) => [.. values.EnumerateArray().Select(v => v.GetString()!)];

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
