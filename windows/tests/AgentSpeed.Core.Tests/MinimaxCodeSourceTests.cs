using AgentSpeed.Core.Locations;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Pricing;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// MiniMax Code read live (METRICS 4.24 <i>Reading</i>): new rows, snapshot rows replaced in place, turns that end by their
/// ingress row, sessions forked while running, the monitor, and its locations.
/// </summary>
public sealed class MinimaxCodeSourceTests : IDisposable
{
    private const long TodayStartMs = 1_797_465_600_000;
    private const long NowMs = TodayStartMs + 10 * 3_600_000;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string DataFolder => _temp.Combine(".minimax");

    private MinimaxCodeSource Source() => new([MinimaxCodeRoot.Location(DataFolder)], new Deduper(), () => []);

    private static Dictionary<string, MinimaxCodeAgent> Agents(MinimaxCodeSource source) => source.Agents.ToDictionary(a => a.SessionId);

    private static List<ParsedResponse> Responses(IEnumerable<MinimaxCodeUpdate> updates) =>
        [.. updates.SelectMany(u => u.Completions).Select(c => c.Response).OfType<ParsedResponse>()];

    /// <summary>A step whose run_code runs is a snapshot row until the runtime replaces it in place with the finished step.</summary>
    [Fact]
    public void ASnapshotRowReplacedInPlaceBecomesItsStep()
    {
        using var database = new MinimaxRuntimeDatabase(DataFolder);
        database.Session("atlas", NowMs - 60_000);
        database.Turn("turn-1", "atlas", "accepted", NowMs - 10_000);
        database.User("atlas", "user-1", "turn-1", NowMs - 10_000);
        database.Token("atlas", "turn-1", NowMs - 9_700, 1_000, 50);
        var snapshot = database.Pending("atlas", "uuid-x", "turn-1", NowMs - 9_000);
        var source = Source();
        var (seeded, _, read, _) = source.Seed(TodayStartMs);
        Assert.Equal((1, 0), (read, Responses(seeded).Count));
        // The token row of a step whose tools run shows tools from the step's start; the snapshot row moves nothing but the time.
        Assert.Equal((AgentPhase.Tools, NowMs - 9_000), (Agents(source)["atlas"].Phase, Agents(source)["atlas"].LastLineMs));
        Assert.Equal(1, source.Readers[0].PendingRows);

        database.Finish(snapshot, NowMs - 5_000, 1_000, 50, requestMs: 800, decodeMs: 300);
        database.Step("atlas", "uuid-y", "turn-1", NowMs - 3_000, 1_100, 20, requestMs: 900, decodeMs: 200);
        var live = source.Refresh();
        var responses = Responses(live);
        Assert.Equal(["minimaxCode:uuid-x", "minimaxCode:uuid-y"], responses.Select(r => r.Key));
        // Matched to its token row: the step's own interval, not the tools' time after it.
        Assert.Equal((NowMs - 9_700, NowMs - 8_900, NowMs - 9_200), (responses[0].StartMs, responses[0].EndMs, responses[0].FirstMs));
        Assert.Equal(("MiniMax-M3", "minimax"), (responses[0].Model, responses[0].Provider));
        Assert.Equal((NowMs - 3_900, NowMs - 3_000, NowMs - 3_200), (responses[1].StartMs, responses[1].EndMs, responses[1].FirstMs));
        Assert.True(live.Single().Completions.First().IsCompletion);
        Assert.False(live.Single().Seeded);
        var call = live.Single().Completions.Single(c => c.Response is null);
        Assert.Equal(("run_code", NowMs - 8_900, NowMs - 5_000, (bool?)false), (call.Call.Tool, call.Call.AtMs, call.Call.ResultMs, call.Call.Failed));
        var agent = Agents(source)["atlas"];
        Assert.Equal((AgentPhase.Idle, NowMs - 3_000, "MiniMax-M3"), (agent.Phase, agent.LastLineMs, agent.Model));
        Assert.Equal(["run_code"], agent.Work.Select(w => w.Tool));
        Assert.Equal(0, source.Readers[0].PendingRows);
        Assert.Empty(source.Refresh());
    }

    /// <summary>A failed or aborted turn writes no step: its ingress row ends the agent's turn and its snapshot row stops being read.</summary>
    [Fact]
    public void AnEndedTurnIdlesTheAgentAndDropsItsSnapshotRow()
    {
        using var database = new MinimaxRuntimeDatabase(DataFolder);
        database.Session("atlas", NowMs - 60_000);
        database.Turn("turn-1", "atlas", "accepted", NowMs - 10_000);
        database.User("atlas", "user-1", "turn-1", NowMs - 10_000);
        database.Pending("atlas", "uuid-x", "turn-1", NowMs - 9_000);
        var source = Source();
        source.Seed(TodayStartMs);
        Assert.Equal((AgentPhase.Generating, (long?)(NowMs - 10_000)), (Agents(source)["atlas"].Phase, Agents(source)["atlas"].InFlightStartMs));

        database.Turn("turn-1", "atlas", "aborted", NowMs - 10_000, NowMs - 2_000);
        var update = Assert.Single(source.Refresh());
        Assert.Equal(0, update.ResponseCount);
        Assert.Equal((AgentPhase.Idle, NowMs - 2_000), (Agents(source)["atlas"].Phase, Agents(source)["atlas"].LastLineMs));
        Assert.Equal(0, source.Readers[0].PendingRows);
    }

    /// <summary>A fork copies the rows it keeps into a new session: the copies add nothing but the fork's own time.</summary>
    [Fact]
    public void ASessionForkedWhileRunningCountsOnlyItsOwnSteps()
    {
        using var database = new MinimaxRuntimeDatabase(DataFolder);
        database.Session("atlas", NowMs - 60_000);
        database.User("atlas", "user-1", "turn-1", NowMs - 30_000);
        database.Token("atlas", "turn-1", NowMs - 29_800, 1_000, 50);
        database.Step("atlas", "uuid-a", "turn-1", NowMs - 29_000, 1_000, 50, 700, 300, ["read:call-1"]);
        database.Step("atlas", "uuid-b", "turn-1", NowMs - 28_000, 1_200, 30, 900, 400);
        var source = Source();
        var (seeded, _, _, _) = source.Seed(TodayStartMs);
        Assert.Equal(2, Responses(seeded).Count);

        database.Session("fork", NowMs - 1_000);
        database.User("fork", "user-1", "turn-1", NowMs - 30_000);
        database.Step("fork", "uuid-a", "turn-1", NowMs - 29_000, 1_000, 50, 700, 300, ["read:call-1"]);
        database.Step("fork", "uuid-b", "turn-1", NowMs - 28_000, 1_200, 30, 900, 400);
        database.User("fork", "user-2", "turn-2", NowMs - 2_000);
        database.Step("fork", "uuid-f", "turn-2", NowMs - 1_000, 1_300, 40, 600, 250);
        var live = source.Refresh();
        Assert.Equal(["minimaxCode:uuid-f"], Responses(live).Select(r => r.Key));
        var fork = Agents(source)["fork"];
        Assert.Equal((AgentPhase.Idle, NowMs - 1_000, 0), (fork.Phase, fork.LastLineMs, fork.Work.Count));
        Assert.Equal(["read"], Agents(source)["atlas"].Work.Select(w => w.Tool));
    }

    /// <summary>Through the monitor and the engine: today's calls, sessions without sub-agents, the parent link, actions and the watch.</summary>
    [Fact]
    public void TheMonitorCountsTodayAndLinksSubAgents()
    {
        using var database = new MinimaxRuntimeDatabase(DataFolder);
        database.Session("atlas", NowMs - 20_000, "C:\\work\\atlas");
        database.Session("explore", NowMs - 15_000, "C:\\work\\atlas", parent: "atlas");
        database.User("atlas", "user-1", "turn-1", NowMs - 30_000);
        database.Token("atlas", "turn-1", NowMs - 29_800, 1_000, 50);
        database.Step("atlas", "uuid-a", "turn-1", NowMs - 20_000, 1_000, 50, 700, 300, ["task:call-1"]);
        database.User("explore", "user-s", "turn-s", NowMs - 19_000);
        database.Step("explore", "uuid-s", "turn-s", NowMs - 16_000, 500, 20, 900, 400);
        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.MinimaxCode })
        {
            Locations = LocationLists.Automatic.With(LocationFolder.MinimaxCode, [DataLocation.At(DataFolder)]),
        };
        using var core = new MonitorCore(configuration, SourceLocations.Resolve(configuration), TodayStartMs);
        core.Seed(NowMs, TodayStartMs, CancellationToken.None);
        SpeedSnapshot Snapshot() => core.BuildSnapshot(NowMs, TodayStartMs, MonitorState.Running, observeLive: false).Snapshot;

        Assert.Equal((2L, 70L, 1_500L), (Snapshot().Today.Requests, Snapshot().Today.Output, Snapshot().Today.Input));
        var status = Snapshot().Sources.Single(s => s.Kind == SourceKind.MinimaxCode);
        Assert.Equal((1, true, DataFolder), (status.SessionCount, status.Available, status.RootPath));
        Assert.Contains(core.WatchRoots, root => root.Family == RootFamily.MinimaxCode && root.Path == Path.GetDirectoryName(database.Path));
        var agents = Snapshot().Agents.Where(a => a.Source == SourceKind.MinimaxCode).ToDictionary(a => a.Id);
        var main = agents[database.Path + "#atlas"];
        Assert.Equal(("atlas", "MiniMax-M3", false, (string?)null), (main.Project, main.Model, main.IsSubagent, main.ParentId));
        Assert.Equal(["task"], core.MinimaxCode!.Agents.Single(a => a.SessionId == "atlas").Work.Select(w => w.Tool));
        Assert.Equal((true, database.Path + "#atlas"), (agents[database.Path + "#explore"].IsSubagent, agents[database.Path + "#explore"].ParentId));
        Assert.Empty(Snapshot().Warnings);

        database.User("atlas", "user-2", "turn-2", NowMs - 2_000);
        database.Step("atlas", "uuid-b", "turn-2", NowMs - 1_000, 10, 5, 600, 100);
        Assert.True(core.PollRecent(NowMs));
        Assert.Equal((3L, 75L), (Snapshot().Today.Requests, Snapshot().Today.Output));
    }

    [Fact]
    public void ADatabaseWithoutTheColumnsIsUnsupported()
    {
        var path = Path.Combine(DataFolder, "v2", "sqlite", "runtime-state.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var old = IO.Sqlite.SqliteConnection.Open(path, IO.Sqlite.SqliteOpenMode.ReadWriteCreate))
        {
            old.Execute("CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL, updated_at_ms INTEGER NOT NULL)");
        }

        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.MinimaxCode }, MinimaxCodeRoot: DataFolder);
        using var core = new MonitorCore(configuration, SourceLocations.Resolve(configuration), TodayStartMs);
        core.Seed(NowMs, TodayStartMs, CancellationToken.None);
        Assert.Contains(new MonitorWarning.UnsupportedFormat(SourceKind.MinimaxCode), core.Warnings());
    }

    /// <summary>A data folder, its v2 folder and its v2/sqlite folder are one location; the automatic entry is wider than its first folder.</summary>
    [Fact]
    public void LocationsAndTheAutomaticEntry()
    {
        using (new MinimaxRuntimeDatabase(DataFolder))
        {
        }

        var v2 = Path.Combine(DataFolder, "v2");
        var sqlite = Path.Combine(v2, "sqlite");
        var key = LocationLists.LocationKey(DataFolder, LocationFolder.MinimaxCode);
        Assert.Equal(key, LocationLists.LocationKey(v2, LocationFolder.MinimaxCode));
        Assert.Equal(key, LocationLists.LocationKey(sqlite, LocationFolder.MinimaxCode));
        Assert.True(AutomaticLocations.IsReadable(LocationFolder.MinimaxCode, sqlite));
        Assert.False(AutomaticLocations.IsReadable(LocationFolder.MinimaxCode, _temp.Path));

        var lists = LocationLists.Automatic;
        Assert.Equal(LocationAddOutcome.AlreadyAutomatic, lists.Add(v2, LocationFolder.MinimaxCode, [key]).Outcome);
        var (only, added) = lists.Add(_temp.Combine("custom"), LocationFolder.MinimaxCode, [key]);
        Assert.Equal(LocationAddOutcome.Added, added);
        only = only.Remove(DataLocation.Automatic, LocationFolder.MinimaxCode);
        Assert.Equal(LocationAddOutcome.Added, only.Add(DataFolder, LocationFolder.MinimaxCode, [key]).Outcome);

        var home = _temp.Path;
        string[] names = [".minimax-work", ".minimax-Dev.2", ".minimax-a..b", ".minimax-bad!name", ".minimax-", ".minimaxx"];
        // Windows drops a trailing dot from a folder name, so that case only exists elsewhere.
        foreach (var name in OperatingSystem.IsWindows() ? names : [.. names, ".minimax-end."])
        {
            Directory.CreateDirectory(Path.Combine(home, name));
        }

        string? Variables(string name) => name == "MAVIS_DATA_DIR" ? "  " + _temp.Combine("mavis") + "\t" : null;
        Assert.Equal([_temp.Combine("mavis"), _temp.Combine(".minimax-Dev.2"), _temp.Combine(".minimax-work")],
            MinimaxCodePaths.AutomaticFolders(Variables, home, OperatingSystem.IsWindows()));
        Assert.Equal([_temp.Combine(".minimax")], MinimaxCodePaths.AutomaticFolders(_ => " ", home, OperatingSystem.IsWindows()).Take(1));
    }

    [Fact]
    public void ScoreComponentsPricesAndNames()
    {
        Assert.True(PerfSources.RecordsLatency(SourceKind.MinimaxCode));
        Assert.True(PerfSources.RecordsActions(SourceKind.MinimaxCode));
        Assert.True(PerfSources.NotRecorded(PerfComponentId.R, SourceKind.MinimaxCode));
        Assert.Equal(SourceKind.MinimaxCode, History.SourceNames.Parse("minimaxCode"));
        Assert.Equal("minimaxCode", History.SourceNames.Of(SourceKind.MinimaxCode));
        Assert.Equal("minimax", PriceBook.Bundled.Entry("MiniMax-M3", "minimax")?.Provider);
        Assert.Null(PriceBook.Bundled.Entry("MiniMax-M9-Preview", "minimax"));
        Assert.Equal(("qwen3-coder:30b", "custom_provider:my-ollama"), MinimaxCodeModels.Split(" custom_provider:my-ollama/qwen3-coder:30b "));
        Assert.Equal(("/MiniMax-M3", (string?)null), MinimaxCodeModels.Split("/MiniMax-M3"));
        Assert.Equal(((string?)null, (string?)null), MinimaxCodeModels.Split("   "));
    }
}
