using System.Text;
using AgentSpeed.Core.Alma;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Tests.Locations;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// Alma's rules one by one (METRICS 4.25): reading through the WAL, a locked, a replaced and a linked database, whose thread is read
/// where, other agents' requests, the monitor's totals and the locations.
/// </summary>
public sealed class AlmaSourceTests : IDisposable
{
    private const long TodayStartMs = 1_798_502_400_000;
    private const long T0 = TodayStartMs + 3_600_000;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder => _temp.Combine("alma");

    private AlmaSource Source(params string[] folders) => new(folders.Length > 0 ? folders : [Folder], new Deduper());

    private static List<ParsedResponse> Responses(IEnumerable<AlmaUpdate> updates) => [.. updates.SelectMany(u => u.Responses).Select(r => r.Response)];

    private static AlmaAgent Agent(AlmaSource source, string id) => source.Agents.Single(a => a.Id == id);

    // Reading

    [Fact]
    public void RowsThatOnlyTheWalHoldsAreRead()
    {
        using var database = new AlmaChatDatabase(Folder);
        database.Thread("th");
        database.Op("m1", "th", T0);
        database.Step("m1", 1, T0 + 2_000);
        Assert.True(new FileInfo(database.Path + "-wal").Length > 0);
        var source = Source();
        var response = Assert.Single(Responses(source.Seed(TodayStartMs).Updates));
        Assert.Equal(("alma:op_m1__1", (long?)T0, T0 + 2_000), (response.Key, response.StartMs, response.EndMs));
        Assert.Equal(("claude-opus-5-6", "anthropic"), (response.Model, response.Provider));
        var id = database.Path + "#th";
        Assert.Equal((AgentPhase.Idle, "atlas", "/w/atlas"), (Agent(source, id).Phase, Agent(source, id).Project, Agent(source, id).CwdPath));

        database.Op("m2", "th", T0 + 10_000);
        database.Step("m2", 1, T0 + 13_000, durationMs: 3_000, type: "call_tool");
        var live = Assert.Single(source.Refresh());
        Assert.False(live.Seeded);
        var (tools, completion) = Assert.Single(live.Responses);
        Assert.Equal(("alma:op_m2__1", true), (tools.Key, completion));
        // Its tools ran inside the step: tokens, no speed.
        Assert.Null(tools.StartMs);
        Assert.Equal((AgentPhase.Generating, (long?)(T0 + 13_000)), (Agent(source, id).Phase, Agent(source, id).InFlightStartMs));
        Assert.Empty(source.Refresh());
    }

    /// <summary>A stopped turn writes no step: the op that keeps its agent busy is read again.</summary>
    [Fact]
    public void ATurnThatEndsWithoutAStepIdlesItsAgent()
    {
        using var database = new AlmaChatDatabase(Folder);
        database.Op("m1", "th", T0);
        var source = Source();
        source.Seed(TodayStartMs);
        var id = database.Path + "#th";
        // No thread row (it was deleted): no project.
        Assert.Equal((AgentPhase.Generating, "Alma"), (Agent(source, id).Phase, Agent(source, id).Project));

        database.End("m1", "aborted", T0 + 4_000);
        Assert.Empty(Responses(source.Refresh()));
        Assert.Equal((AgentPhase.Idle, (long?)(T0 + 4_000)), (Agent(source, id).Phase, Agent(source, id).LastLineMs));
    }

    [Fact]
    public void ALockedDatabaseIsReadAgainOnceItIsFree()
    {
        using var database = new AlmaChatDatabase(Folder);
        database.Op("m1", "th", T0);
        database.Execute("PRAGMA locking_mode=EXCLUSIVE");
        database.Step("m1", 1, T0 + 2_000);
        var source = Source();
        Assert.Empty(Responses(source.Seed(TodayStartMs).Updates));
        Assert.Equal((1, false, true), (source.UnreadableCount, source.Unsupported, source.Available));

        // The lock goes with the next write in the normal mode.
        database.Execute("PRAGMA locking_mode=NORMAL");
        database.Step("m1", 2, T0 + 4_000);
        Assert.Equal(["alma:op_m1__1", "alma:op_m1__2"], Responses(source.Refresh()).Select(r => r.Key));
        Assert.Equal(0, source.UnreadableCount);
    }

    [Fact]
    public void AReplacedDatabaseIsReadAgainLikeAtStartup()
    {
        string path;
        using (var database = new AlmaChatDatabase(Folder, wal: false))
        {
            path = database.Path;
            database.Op("m1", "old", T0);
            database.Step("m1", 1, T0 + 2_000);
        }

        var source = Source();
        source.Seed(TodayStartMs);
        using (var database = new AlmaChatDatabase(_temp.Combine("other"), wal: false))
        {
            database.Op("m1", "new", T0);
            database.Step("m1", 1, T0 + 2_000);
            database.Step("m1", 2, T0 + 5_000);
        }

        File.Move(_temp.Combine("other", "chat_threads.db"), path, overwrite: true);
        var update = Assert.Single(source.Refresh());
        Assert.True(update.Seeded, "a replaced database is read like at startup");
        Assert.Equal([path + "#old"], update.Removed);
        Assert.Equal([path + "#new"], source.Agents.Select(a => a.Id));
        Assert.Equal([("alma:op_m1__1", false), ("alma:op_m1__2", true)], update.Responses.Select(r => (r.Response.Key, r.Completion)));

        File.Delete(path);
        Assert.Equal([path + "#new"], source.Rediscover(TodayStartMs).SelectMany(u => u.Removed));
        Assert.False(source.Available);
    }

    /// <summary>
    /// Alma gives free pages back to the disk: a smaller file is the same database, and a deleted newest row, whose <c>rowid</c> the next
    /// one takes, is noticed by its id.
    /// </summary>
    [Fact]
    public void ADatabaseThatShrankIsReadOnAndARowInPlaceOfAnotherIsNoticed()
    {
        using var database = new AlmaChatDatabase(Folder, wal: false);
        database.Op("m1", "th", T0);
        database.Step("m1", 1, T0 + 2_000);
        database.Execute("CREATE TABLE filler (x BLOB); INSERT INTO filler VALUES (zeroblob(200000)); DELETE FROM filler");
        var source = Source();
        source.Seed(TodayStartMs);
        var length = new FileInfo(database.Path).Length;
        database.Execute("VACUUM");
        database.Step("m1", 2, T0 + 5_000);
        Assert.True(new FileInfo(database.Path).Length < length);
        var update = Assert.Single(source.Refresh());
        Assert.Equal((false, "alma:op_m1__2"), (update.Seeded, Assert.Single(update.Responses).Response.Key));

        database.Execute("DELETE FROM agent_op_trace_steps WHERE id = 'op_m1__2'");
        database.Step("m1", 3, T0 + 8_000);
        update = Assert.Single(source.Refresh());
        Assert.True(update.Seeded, "the startup window is read again, silently");
        Assert.Equal([("alma:op_m1__1", false), ("alma:op_m1__3", true)], update.Responses.Select(r => (r.Response.Key, r.Completion)));
    }

    [FileLinkFact]
    public void ALinkedFileIsNoDatabase()
    {
        using (var database = new AlmaChatDatabase(Folder, wal: false))
        {
            Directory.CreateDirectory(_temp.Combine("linked"));
            File.CreateSymbolicLink(_temp.Combine("linked", "chat_threads.db"), database.Path);
        }

        Assert.Null(AlmaPaths.DatabaseOf(_temp.Combine("linked")));
        Assert.False(AutomaticLocations.IsReadable(LocationFolder.Alma, _temp.Combine("linked")));
    }

    [Fact]
    public void ALinkedFolderNamesTheSameDatabase()
    {
        string path;
        using (var database = new AlmaChatDatabase(Folder, wal: false))
        {
            path = database.Path;
        }

        Links.ToFolder(_temp.Combine("linked"), Folder);
        Assert.NotNull(AlmaPaths.DatabaseOf(_temp.Combine("linked")));
        Assert.Equal([path], AlmaPaths.Databases([Folder, _temp.Combine("linked"), _temp.Combine("missing"), string.Empty]));

        // .NET cannot delete a junction inside a folder it deletes.
        Directory.Delete(_temp.Combine("linked"));
    }

    /// <summary>A thread belongs to the first database of the list that reads a row of it (METRICS 2.1).</summary>
    [Fact]
    public void ACopyOfADatabaseAddsOnlyItsOwnThreads()
    {
        using var database = new AlmaChatDatabase(Folder);
        using var copy = new AlmaChatDatabase(_temp.Combine("copy"));
        foreach (var one in new[] { database, copy })
        {
            one.Op("m1", "th", T0);
            one.Step("m1", 1, T0 + 2_000);
        }

        copy.Step("m1", 2, T0 + 5_000);
        copy.Op("m2", "own", T0 + 6_000);
        copy.Step("m2", 1, T0 + 8_000);
        var source = Source(Folder, _temp.Combine("copy"));
        Assert.Equal(["alma:op_m1__1", "alma:op_m2__1"], Responses(source.Seed(TodayStartMs).Updates).Select(r => r.Key));
        Assert.Equal([database.Path + "#th", copy.Path + "#own"], source.Agents.Select(a => a.Id));
        Assert.Equal(2, source.ActiveSessionCount(TodayStartMs));
    }

    // Rules

    /// <summary>The ids of the entries Alma offers itself tell also after their provider was deleted.</summary>
    [Theory]
    [InlineData("acp", true)]
    [InlineData("codex-acp", true)]
    [InlineData("antigravity-acp", true)]
    [InlineData("my-agent", true)]
    [InlineData("openai", false)]
    [InlineData("Codex-ACP", false)]
    [InlineData("acp-tools", false)]
    [InlineData("macp", false)]
    [InlineData(null, false)]
    public void OtherAgentsAreToldByTheIdOrTheTypeOfTheirProvider(string? id, bool isOther)
    {
        var providers = new AlmaProviders(new Dictionary<string, string?> { ["my-agent"] = "acp", ["openai"] = "openai" });
        Assert.Equal(isOther, providers.IsOtherAgent(id));
        Assert.Equal(isOther && id != "my-agent", AlmaProviders.None.IsOtherAgent(id));
    }

    [Fact]
    public void AnotherAgentsTurnsAddNoCallAndNoAgent()
    {
        using var database = new AlmaChatDatabase(Folder);
        database.Op("m1", "handed", T0, model: "codex-acp:default", provider: "codex-acp");
        database.Step("m1", 1, T0 + 2_000, input: 90_000);
        database.Op("m2", "added", T0, model: "p2:default", provider: "p2");
        database.Step("m2", 1, T0 + 2_000, input: 90_000);
        var source = Source();
        Assert.Empty(Responses(source.Seed(TodayStartMs).Updates));
        Assert.Empty(source.Agents);
    }

    [Theory]
    [InlineData("""{"side":{"base":4,"parent":"th-1","run":true},"goal":"(never kept)"}""", "th-1")]
    [InlineData("""{"side":{"parent":"a"},"side":{"parent":"b"}}""", "b")]
    [InlineData("{}", null)]
    [InlineData("""{"side":null}""", null)]
    [InlineData("""{"side":{"parent":7}}""", null)]
    [InlineData("""{"side":{"parent":"  "}}""", null)]
    [InlineData("[1]", null)]
    [InlineData("not json", null)]
    [InlineData("""{"side":{"parent":"a"}} x""", null)]
    public void OnlyTheParentOfASideChatIsReadFromTheMetadata(string metadata, string? parent) =>
        Assert.Equal(parent, AlmaDatabase.SideParent(Encoding.UTF8.GetBytes(metadata)));

    // Monitor

    /// <summary>
    /// The run's total, the other agent's turn and the reply that repeats its steps add nothing; a call without a thread counts in the
    /// totals and is no agent.
    /// </summary>
    [Fact]
    public void TheMonitorCountsEveryRequestOnce()
    {
        const long now = T0 + 60_000;
        using var database = new AlmaChatDatabase(Folder);
        database.Thread("th");
        database.Thread("side", """{"side":{"parent":"th","base":2}}""");
        database.Op("m1", "th", now - 30_000);
        database.Step("m1", 1, now - 26_000, input: 1_000, output: 40, durationMs: 4_000, type: "call_tool");
        database.Op("sub_1", "th", now - 29_000, surface: "subagent", model: "claude-haiku-5-5", provider: "anthropic");
        database.Step("sub_1", 1, now - 28_000, input: 500, output: 10, durationMs: 1_000);
        database.Aux("aux_run", now - 28_000, 500, 10, purpose: "subagent", thread: "th");
        database.Aux("aux_title", now - 25_000, 60, 6);
        database.Op("m2", "side", now - 20_000);
        database.Step("m2", 1, now - 18_000, input: 300, output: 30);
        database.Op("m3", "handed", now - 15_000, model: "p2:default", provider: "p2");
        database.Step("m3", 1, now - 12_000, input: 90_000, output: 900);
        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.Alma })
        {
            Locations = LocationLists.Automatic.With(LocationFolder.Alma, [DataLocation.At(Folder)]),
        };
        using var core = new MonitorCore(configuration, SourceLocations.Resolve(configuration), TodayStartMs);
        core.Seed(now, TodayStartMs, CancellationToken.None);
        SpeedSnapshot Snapshot() => core.BuildSnapshot(now, TodayStartMs, MonitorState.Running, observeLive: false).Snapshot;

        Assert.Equal((4L, 86L, 1_860L), (Snapshot().Today.Requests, Snapshot().Today.Output, Snapshot().Today.Input));
        var status = Snapshot().Sources.Single(s => s.Kind == SourceKind.Alma);
        // A side chat is a session, a sub-agent's run is not.
        Assert.Equal((2, true, Folder), (status.SessionCount, status.Available, status.RootPath));
        Assert.DoesNotContain(core.WatchRoots, root => root.Path.StartsWith(Folder, StringComparison.OrdinalIgnoreCase));
        var agents = Snapshot().Agents.ToDictionary(a => a.Id);
        var (main, run, side) = (database.Path + "#th", database.Path + "#op_sub_1", database.Path + "#side");
        Assert.Equal(new[] { main, run, side }.Order(StringComparer.Ordinal), agents.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("atlas", "claude-opus-5-6", false, (string?)null),
            (agents[main].Project, agents[main].Model, agents[main].IsSubagent, agents[main].ParentId));
        Assert.Equal(("claude-haiku-5-5", true, main), (agents[run].Model, agents[run].IsSubagent, agents[run].ParentId));
        Assert.Equal((false, main), (agents[side].IsSubagent, agents[side].ParentId));
        Assert.Empty(Snapshot().Warnings);

        database.Step("m1", 2, now - 1_000, input: 1_100, output: 20);
        database.Reply("m1", "th", now - 900, 2_100, 60);
        Assert.True(core.PollRecent(now));
        Assert.Equal((5L, 106L), (Snapshot().Today.Requests, Snapshot().Today.Output));
    }

    [Fact]
    public void ADatabaseWithoutTheTraceTablesIsUnsupported()
    {
        File.Copy(FixtureLocator.PathOf("alma/old/chat_threads.db"), Path.Combine(Directory.CreateDirectory(Folder).FullName, "chat_threads.db"));
        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.Alma }, AlmaRoot: Folder);
        using var core = new MonitorCore(configuration, SourceLocations.Resolve(configuration), TodayStartMs);
        core.Seed(T0, TodayStartMs, CancellationToken.None);
        Assert.Contains(new MonitorWarning.UnsupportedFormat(SourceKind.Alma), core.Warnings());
    }

    // Locations and registrations

    [Fact]
    public void LocationsAndTheAutomaticEntry()
    {
        var custom = _temp.Combine("custom");
        Directory.CreateDirectory(custom);
        Assert.False(AutomaticLocations.IsReadable(LocationFolder.Alma, custom));
        File.WriteAllBytes(Path.Combine(custom, "chat_threads.db"), []);
        Assert.True(AutomaticLocations.IsReadable(LocationFolder.Alma, custom));

        var key = LocationLists.LocationKey(Folder, LocationFolder.Alma);
        var lists = LocationLists.Automatic;
        Assert.Equal(LocationAddOutcome.AlreadyAutomatic, lists.Add(Folder, LocationFolder.Alma, [key]).Outcome);
        (lists, var added) = lists.Add(custom, LocationFolder.Alma, [key]);
        Assert.Equal(LocationAddOutcome.Added, added);
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(custom, LocationFolder.Alma, [key]).Outcome);

        var none = new HashSet<SourceKind>();
        var both = SourceLocations.Resolve(new MonitorConfiguration(none) { Locations = lists });
        Assert.Equal([.. LiveMonitor.DefaultAlmaFolders.Select(LocationPaths.Normalized), custom], both.AlmaRoots);
        Assert.Equal([custom], SourceLocations.Resolve(new MonitorConfiguration(none, AlmaRoot: custom)).AlmaRoots);
        Assert.NotEqual(SourceLocations.Resolve(new MonitorConfiguration(none)).Signature(), both.Signature());

        lists = lists.Remove(DataLocation.Automatic, LocationFolder.Alma);
        Assert.Equal(LocationAddOutcome.RestoredAutomatic, lists.Add(Folder, LocationFolder.Alma, [key]).Outcome);
        Assert.False(LocationFolder.Alma.AutomaticIsWiderThanDefault());
    }

    /// <summary>Alma has no first-token time and no tool calls, and its reasoning is counted apart (METRICS 6.9).</summary>
    [Fact]
    public void NamesAndScoreComponents()
    {
        Assert.Equal(SourceKind.Alma, History.SourceNames.Parse("alma"));
        Assert.Equal("alma", History.SourceNames.Of(SourceKind.Alma));
        PerfComponentId[] missing = [PerfComponentId.L, PerfComponentId.N, PerfComponentId.U, PerfComponentId.S];
        Assert.Equal(missing.Order(), Enum.GetValues<PerfComponentId>().Where(id => PerfSources.NotRecorded(id, SourceKind.Alma)).Order());
    }
}
