using System.Text;
using System.Text.Json;
using AgentSpeed.Core.History;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.OpenBitFun;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// The shared OpenBitFun fixtures (<c>spec/fixtures/openbitfun</c>, <c>openbitfun-expected.json</c>, METRICS 4.21) through the live
/// reader, the history and the live update sequence, like <c>openbitfun_reference.py</c>.
/// </summary>
public sealed class OpenBitFunFixtureTests : IDisposable
{
    private static readonly Lazy<JsonDocument> Document = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureLocator.FixturesDirectory, "openbitfun-expected.json"))));

    private static readonly Func<string, string?> NoVariables = _ => null;

    private readonly TempDirectory _temp = new();

    public OpenBitFunFixtureTests()
    {
        CopyDirectory(FixtureLocator.PathOf("openbitfun"), _temp.Combine("openbitfun"));
        foreach (var file in Expected.GetProperty("mtimes").EnumerateObject())
        {
            File.SetLastWriteTimeUtc(PathOf(file.Name), DateTime.UnixEpoch.AddMilliseconds(file.Value.GetInt64()));
        }
    }

    public void Dispose() => _temp.Dispose();

    public static TheoryData<string> Scenarios()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in Expected.GetProperty("scenarios").EnumerateObject())
        {
            data.Add(scenario.Name);
        }

        return data;
    }

    public static TheoryData<string> HistoryScenarios()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in Expected.GetProperty("scenarios").EnumerateObject().Where(s => !s.Value.TryGetProperty("todayStartMs", out _)))
        {
            data.Add(scenario.Name);
        }

        return data;
    }

    private static JsonElement Expected => Document.Value.RootElement;

    private static JsonElement Scenario(string name) => Expected.GetProperty("scenarios").GetProperty(name);

    private string PathOf(string relative) => _temp.Combine(relative.Split('/'));

    private string Relative(string path) => Path.GetRelativePath(_temp.Path, path).Replace('\\', '/');

    /// <summary>A session folder relative; <c>&lt;ledger&gt;#&lt;session&gt;</c> with its ledger relative.</summary>
    private string? AgentRelative(string? agentId)
    {
        if (agentId is null)
        {
            return null;
        }

        var hash = agentId.IndexOf('#', _temp.Path.Length);
        return hash < 0 ? Relative(agentId) : Relative(agentId[..hash]) + agentId[hash..];
    }

    /// <summary>A scenario's roots: <c>@auto</c> is the automatic entry with its <c>home</c> as the macOS home folder, without variables.</summary>
    private List<OpenBitFunRoot> Roots(JsonElement scenario)
    {
        var home = PathOf(scenario.GetProperty("home").GetString()!);
        var roots = new List<OpenBitFunRoot>();
        foreach (var location in scenario.GetProperty("locations").EnumerateArray().Select(l => l.GetString()!))
        {
            if (location == "@auto")
            {
                var (ledger, obfHome) = OpenBitFunPaths.Automatic(NoVariables, windows: false, macOS: true, home);
                roots.AddRange([OpenBitFunRoot.Ledger(ledger), OpenBitFunRoot.Home(obfHome)]);
            }
            else
            {
                roots.Add(OpenBitFunRoot.Location(PathOf(location)));
            }
        }

        return roots;
    }

    [Fact]
    public void TheAutomaticEntryFollowsEachPlatformAndItsVariables()
    {
        foreach (var testCase in Expected.GetProperty("automatic").EnumerateArray())
        {
            var platform = testCase.GetProperty("platform").GetString();
            var env = testCase.GetProperty("env").EnumerateObject().ToDictionary(e => e.Name, e => e.Value.GetString());
            var (ledger, home) = OpenBitFunPaths.Automatic(key => env.GetValueOrDefault(key), platform == "windows", platform == "macos",
                testCase.GetProperty("home").GetString()!);
            Assert.Equal((testCase.GetProperty("ledger").GetString(), testCase.GetProperty("openbitfunHome").GetString()), (ledger, home));
        }
    }

    /// <summary>On Windows the automatic entry is below <c>%APPDATA%</c>, else <c>~\AppData\Roaming</c>, and the home below the profile.</summary>
    [Fact]
    public void TheWindowsAutomaticEntryIsBelowAppData()
    {
        Assert.Equal((@"C:\Users\dev\AppData\Roaming\openbitfun\data\token_usage\records", @"C:\Users\dev\.openbitfun"),
            OpenBitFunPaths.Automatic(NoVariables, windows: true, macOS: false, @"C:\Users\dev"));
        Assert.Equal((@"E:\roaming\openbitfun\data\token_usage\records", @"C:\Users\dev\.openbitfun"),
            OpenBitFunPaths.Automatic(key => key == "APPDATA" ? @"E:\roaming" : null, windows: true, macOS: false, @"C:\Users\dev"));
        Assert.Equal((@"D:\obf\data\token_usage\records", @"D:\home"),
            OpenBitFunPaths.Automatic(key => key switch { "OPENBITFUN_USER_ROOT" => @"D:\obf", "OPENBITFUN_HOME" => @"D:\home", _ => " " },
                windows: true, macOS: false, @"C:\Users\dev"));
    }

    [Fact]
    public void LocationsResolveToALedgerAndAHome()
    {
        foreach (var location in Expected.GetProperty("resolve").EnumerateObject())
        {
            var root = OpenBitFunRoot.Location(PathOf(location.Name));
            var ledger = root.LedgerNow is { } found ? Relative(found) : null;
            var home = root.HomeNow is { } folder ? Relative(folder) : null;
            Assert.True((Text(location.Value, "ledger"), Text(location.Value, "home")) == (ledger, home), location.Name);
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void TheReaderMatchesEveryScenario(string name)
    {
        var scenario = Scenario(name);
        var reader = new OpenBitFunReader(Roots(scenario), new Deduper());
        var startup = scenario.TryGetProperty("todayStartMs", out var start);
        var update = startup
            ? reader.Startup(start.GetInt64() - OpenBitFunTimings.WindowMs, scenario.GetProperty("nowMs").GetInt64())
            : reader.Complete();
        Assert.True(update.Seeded);

        Assert.Equal(Strings(scenario, "ledgers"), reader.Ledgers.Select(Relative));
        Assert.Equal(Strings(scenario, "homes"), reader.Homes.Select(Relative));
        Assert.Equal(scenario.GetProperty("malformed").EnumerateObject().ToDictionary(m => m.Name, m => m.Value.GetInt32()),
            reader.MalformedByLedger().ToDictionary(m => Relative(m.Key), m => m.Value));
        Assert.Equal(Strings(scenario, "unreadable"), reader.Unreadable.Select(Relative));
        if (startup)
        {
            Assert.Equal(scenario.GetProperty("detected").GetBoolean(), reader.Detected);
            Assert.Equal(scenario.GetProperty("sessionCount").GetInt32(), reader.ActiveSessionCount(start.GetInt64()));
            Assert.Equal(Strings(scenario, "waiting"), reader.WaitingKeys);
        }

        // Every emission is in the update, in order; a key's latest one is what the agent holds.
        var emitted = update.Responses.Select(r => r.Response).ToList();
        Assert.Equal(emitted.Count, emitted.Select(r => r.Key).Distinct().Count());
        AssertAgents(name, scenario.GetProperty("agents"), reader, emitted);
        Assert.All(update.Responses, r => Assert.True(r.Completion));
    }

    [Theory]
    [MemberData(nameof(HistoryScenarios))]
    public void TheHistoryContributionsAreKeptPerLedgerDate(string name)
    {
        var scenario = Scenario(name);
        var history = new OpenBitFunHistory();
        var dates = history.Discover(Roots(scenario));
        var wanted = scenario.GetProperty("contributions");
        Assert.Equal(wanted.EnumerateObject().Select(c => c.Name), dates.Select(d => AgentRelative(d.Key)));
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var date in dates)
        {
            var want = wanted.GetProperty(AgentRelative(date.Key)!);
            Assert.Equal(Identities(want.GetProperty("files")), date.Files.ToDictionary(f => Relative(f.Path), f => (f.Stamp.Length, f.Stamp.ModifiedMs)));
            Assert.Equal(Identities(want.GetProperty("sessions")),
                history.SessionMetadata(date).ToDictionary(Relative, p => OpenBitFunFiles.Stamp(p) is { } s ? (s.Length, s.ModifiedMs) : (-1L, -1L)));
            Assert.Equal(Strings(want, "keys"), history.Responses(date).Select(r => r.Key).Where(owned.Add));
        }

        var identities = dates.Select(history.Identity).ToList();
        Assert.Equal(identities, history.Discover(Roots(scenario)).Select(history.Identity));
    }

    [Theory]
    [MemberData(nameof(HistoryScenarios))]
    public void TheHistoryMatchesTheScenarioDays(string name)
    {
        var scenario = Scenario(name);
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        var first = Run(analyzer, Roots(scenario));
        Assert.Equal(scenario.GetProperty("contributions").EnumerateObject().Count(), first.SessionsAnalyzed);
        AssertDays(analyzer, scenario.GetProperty("history"));

        var second = Run(analyzer, Roots(scenario));
        Assert.Equal((0, 0), (second.FilesAnalyzed, second.SessionsAnalyzed));
        AssertDays(new HistoryAnalyzer(store), scenario.GetProperty("history"));
    }

    /// <summary>
    /// A local day spans two UTC ledger dates: a session with responses in both counts once among the day's agents, and a date read
    /// again replaces its own contributions only.
    /// </summary>
    [Fact]
    public void AnAgentCountsOnceOnALocalDayAcrossTwoLedgerDates()
    {
        var ledger = _temp.Combine("two-dates", "data", "token_usage", "records");
        Directory.CreateDirectory(ledger);
        static string Record(string session, string at, int output) =>
            $$"""{"records":[{"session_id":"{{session}}","timestamp":"{{at}}","input_tokens":100,"output_tokens":{{output}}}]}""";
        File.WriteAllText(Path.Combine(ledger, "2026-11-20.json"), Record("s1", "2026-11-20T23:00:00Z", 10));
        File.WriteAllText(Path.Combine(ledger, "2026-11-21.json"), Record("s1", "2026-11-21T01:00:00Z", 20));
        var zone = TimeZoneInfo.CreateCustomTimeZone("obf-test", TimeSpan.FromHours(-8), "obf-test", "obf-test");
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        var locations = new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, [])
        {
            OpenBitFunRoots = [OpenBitFunRoot.Location(_temp.Combine("two-dates"))],
        };
        var enabled = new HashSet<SourceKind> { SourceKind.OpenBitFun };
        Assert.Equal(2, analyzer.Run(locations, enabled, zone, CancellationToken.None).SessionsAnalyzed);
        var day = Assert.Single(analyzer.Days(enabled));
        Assert.Equal(("2026-11-20", 2L, 30L, 1), (day.Day, day.Totals.Requests, day.Totals.Output, day.Agents));

        File.WriteAllText(Path.Combine(ledger, "2026-11-21.json"), Record("s2", "2026-11-21T01:00:00Z", 40));
        File.SetLastWriteTimeUtc(Path.Combine(ledger, "2026-11-21.json"), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(1, analyzer.Run(locations, enabled, zone, CancellationToken.None).SessionsAnalyzed);
        day = Assert.Single(new HistoryAnalyzer(store).Days(enabled));
        Assert.Equal((2L, 50L, 2), (day.Totals.Requests, day.Totals.Output, day.Agents));
    }

    [Fact]
    public void TheLiveSequenceUpdatesResponsesWhenTheirTimingImproves()
    {
        var live = Expected.GetProperty("live");
        var scratch = _temp.Combine("live");
        Directory.CreateDirectory(scratch);
        var roots = live.GetProperty("locations").EnumerateArray().Select(l => OpenBitFunRoot.Location(Path.Combine(scratch, l.GetString()!))).ToList();
        var reader = new OpenBitFunReader(roots, new Deduper());
        var engine = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
        var step = 0;
        foreach (var item in live.GetProperty("steps").EnumerateArray())
        {
            step++;
            if (item.TryGetProperty("write", out var write))
            {
                var path = Path.Combine([scratch, .. write.GetString()!.Split('/')]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var text = item.TryGetProperty("text", out var raw) ? raw.GetString()! : Compact(item.GetProperty("doc"));
                File.WriteAllText(path, text, new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddMilliseconds(item.GetProperty("mtime").GetInt64()));
                continue;
            }

            var nowMs = item.GetProperty("nowMs").GetInt64();
            var update = item.GetProperty("read").GetString() == "startup"
                ? reader.Startup(live.GetProperty("todayStartMs").GetInt64() - OpenBitFunTimings.WindowMs, nowMs)
                : reader.Cycle(nowMs, OpenBitFunScope.All);
            var label = "step " + step;
            var emitted = item.GetProperty("emitted").EnumerateArray().ToList();
            Assert.True(emitted.Count == update.Responses.Count, label + " emitted " + string.Join(", ", update.Responses.Select(r => r.Response.Key)));
            foreach (var ((response, completion), want) in update.Responses.Zip(emitted))
            {
                Compare(response, want, AgentRelativeTo(scratch));
                Assert.Equal(!engine.ContainsKey(response.Key), completion);
                engine[response.Key] = response;
            }

            var agents = reader.Agents.ToDictionary(a => Path.GetRelativePath(scratch, a.Id).Replace('\\', '/'));
            var wanted = item.GetProperty("agents");
            Assert.True(wanted.EnumerateObject().Select(a => a.Name).Order(StringComparer.Ordinal).SequenceEqual(agents.Keys.Order(StringComparer.Ordinal)),
                label + " agents " + string.Join(", ", agents.Keys));
            foreach (var agent in wanted.EnumerateObject())
            {
                // An empty entry only says the agent exists.
                var state = agents[agent.Name];
                if (agent.Value.TryGetProperty("phase", out var phase))
                {
                    Assert.True(phase.GetString() == ParserFixtureTests.PhaseName(state.Phase), label + " phase " + agent.Name);
                }

                if (agent.Value.TryGetProperty("phaseSinceMs", out _))
                {
                    Assert.True(Number(agent.Value, "phaseSinceMs") == state.PhaseSinceMs, label + " phase since " + agent.Name);
                }

                if (agent.Value.TryGetProperty("lastLineMs", out _))
                {
                    Assert.True(Number(agent.Value, "lastLineMs") == state.LastLineMs, label + " last line " + agent.Name);
                }
            }

            if (item.TryGetProperty("malformed", out var malformed))
            {
                Assert.Equal(malformed.EnumerateObject().ToDictionary(m => m.Name, m => m.Value.GetInt32()),
                    reader.MalformedByLedger().ToDictionary(m => Path.GetRelativePath(scratch, m.Key).Replace('\\', '/'), m => m.Value));
            }
        }
    }

    /// <summary>The agents, each with its responses as emitted: in first-emission order, the latest value of each key.</summary>
    private void AssertAgents(string name, JsonElement agents, OpenBitFunReader reader, List<ParsedResponse> emitted)
    {
        var states = reader.Agents.ToDictionary(a => AgentRelative(a.Id)!);
        var latest = emitted.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Last());
        var responses = emitted.Select(r => r.Key).Distinct().Select(key => latest[key])
            .GroupBy(r => AgentRelative(r.AgentId)!).ToDictionary(g => g.Key, g => g.ToList());
        Assert.Equal(agents.EnumerateObject().Select(a => a.Name).Order(StringComparer.Ordinal), states.Keys.Order(StringComparer.Ordinal));
        foreach (var agent in agents.EnumerateObject())
        {
            var wanted = agent.Value;
            var state = states[agent.Name];
            var label = name + " " + agent.Name;
            Assert.True(wanted.GetProperty("project").GetString() == state.Project, label + " project");
            Assert.True(Text(wanted, "cwdPath") == state.CwdPath, label + " cwd");
            Assert.True(Text(wanted, "model") == state.Model, label + " model");
            Assert.True(wanted.GetProperty("isSubagent").GetBoolean() == state.IsSubagent, label + " sub-agent");
            Assert.True(Text(wanted, "parentId") == AgentRelative(state.ParentId), label + " parent");
            Assert.True(wanted.GetProperty("phase").GetString() == ParserFixtureTests.PhaseName(state.Phase), label + " phase");
            Assert.True(Number(wanted, "phaseSinceMs") == state.PhaseSinceMs, label + " phase since");
            Assert.True(Number(wanted, "inFlightStartMs") == state.InFlightStartMs, label + " in flight");
            Assert.True(Number(wanted, "lastLineMs") == state.LastLineMs, label + " last line");
            var want = wanted.GetProperty("responses").EnumerateArray().ToList();
            var got = responses.GetValueOrDefault(agent.Name) ?? [];
            Assert.Equal(want.Select(r => r.GetProperty("key").GetString()), got.Select(r => r.Key));
            foreach (var (record, expected) in got.Zip(want))
            {
                Compare(record, expected, AgentRelative);
            }
        }
    }

    private static HistoryReport Run(HistoryAnalyzer analyzer, IReadOnlyList<OpenBitFunRoot> roots)
    {
        var locations = new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, []) { OpenBitFunRoots = roots };
        return analyzer.Run(locations, new HashSet<SourceKind> { SourceKind.OpenBitFun }, TimeZoneInfo.Utc, CancellationToken.None);
    }

    private static void AssertDays(HistoryAnalyzer analyzer, JsonElement wanted)
    {
        var days = analyzer.Days(new HashSet<SourceKind> { SourceKind.OpenBitFun });
        Assert.Equal(wanted.EnumerateObject().Select(d => d.Name).Order(StringComparer.Ordinal), days.Select(d => d.Day));
        foreach (var day in days)
        {
            var want = wanted.GetProperty(day.Day);
            Assert.Equal(
                (want.GetProperty("requests").GetInt64(), want.GetProperty("input").GetInt64(), want.GetProperty("cachedInput").GetInt64(),
                    want.GetProperty("cacheWriteInput").GetInt64(), want.GetProperty("output").GetInt64(), want.GetProperty("reasoning").GetInt64()),
                (day.Totals.Requests, day.Totals.Input, day.Totals.CachedInput, day.Totals.CacheWriteInput, day.Totals.Output, day.Totals.Reasoning));
            Assert.Equal((want.GetProperty("measuredOutput").GetInt64(), want.GetProperty("measuredMs").GetInt64(), want.GetProperty("agents").GetInt32()),
                (day.MeasuredOutput, day.MeasuredMs, day.Agents));
            var models = want.GetProperty("models").EnumerateObject().ToDictionary(m => m.Name, m => (m.Value.GetProperty("requests").GetInt64(),
                m.Value.GetProperty("output").GetInt64(), m.Value.GetProperty("measuredOutput").GetInt64(), m.Value.GetProperty("measuredMs").GetInt64()));
            Assert.Equal(models.OrderBy(m => m.Key, StringComparer.Ordinal),
                day.Models.ToDictionary(m => m.Model, m => (m.Requests, m.Output, m.MeasuredOutput, m.MeasuredMs)).OrderBy(m => m.Key, StringComparer.Ordinal));
        }
    }

    private static void Compare(ParsedResponse record, JsonElement want, Func<string?, string?> agentRelative)
    {
        var label = record.Key;
        Assert.True(want.GetProperty("key").GetString() == record.Key, label);
        Assert.True(want.GetProperty("agentId").GetString() == agentRelative(record.AgentId), label + " agent");
        Assert.True(Number(want, "startMs") == record.StartMs, label + " start");
        Assert.True(want.GetProperty("endMs").GetInt64() == record.EndMs, label + " end");
        Assert.True(Number(want, "firstMs") == record.FirstMs, label + " first");
        Assert.Equal(
            (want.GetProperty("input").GetInt64(), want.GetProperty("cachedInput").GetInt64(), want.GetProperty("cacheWriteInput").GetInt64(),
                want.GetProperty("cacheWrite1hInput").GetInt64(), want.GetProperty("output").GetInt64(), want.GetProperty("reasoning").GetInt64()),
            (record.Tokens.Input, record.Tokens.CachedInput, record.Tokens.CacheWriteInput, record.Tokens.CacheWrite1hInput, record.Tokens.Output,
                record.Tokens.Reasoning));
        Assert.Equal(Text(want, "model"), record.Model);
        Assert.Equal(Text(want, "provider"), record.Provider);
        Assert.Equal((want.GetProperty("final").GetBoolean(), want.GetProperty("fast").GetBoolean()), (record.Final, record.Fast));
        Assert.Equal((1L, SourceKind.OpenBitFun), (record.Requests, record.Source));
    }

    private static Func<string?, string?> AgentRelativeTo(string scratch) =>
        id => id is null ? null : id.IndexOf('#', scratch.Length) is var hash and >= 0
            ? Path.GetRelativePath(scratch, id[..hash]).Replace('\\', '/') + id[hash..]
            : Path.GetRelativePath(scratch, id).Replace('\\', '/');

    private static Dictionary<string, (long, long)> Identities(JsonElement element) =>
        element.EnumerateObject().ToDictionary(e => e.Name, e => (e.Value[0].GetInt64(), e.Value[1].GetInt64()));

    private static string Compact(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static List<string> Strings(JsonElement element, string name) => [.. element.GetProperty(name).EnumerateArray().Select(e => e.GetString()!)];

    private static string? Text(JsonElement element, string name) =>
        element.GetProperty(name).ValueKind == JsonValueKind.Null ? null : element.GetProperty(name).GetString();

    private static long? Number(JsonElement element, string name) =>
        element.GetProperty(name).ValueKind == JsonValueKind.Null ? null : element.GetProperty(name).GetInt64();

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
