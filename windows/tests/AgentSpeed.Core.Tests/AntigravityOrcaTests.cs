using System.Collections.Concurrent;
using System.Diagnostics;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.History;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Monitoring;

namespace AgentSpeed.Core.Tests;

/// <summary>Orca's session folders (METRICS 4.8): one Antigravity root each, whose slots are stores.</summary>
public sealed class AntigravityOrcaTests : IDisposable
{
    private const string First = "11111111-2222-4333-8444-555555555555";
    private const string Second = "22222222-3333-4444-8555-666666666666";
    private const string Third = "33333333-4444-4555-8666-777777777777";
    private static readonly HashSet<SourceKind> Enabled = [SourceKind.Antigravity];

    private readonly TempDirectory _temp = new();
    private readonly long _now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private long TodayStart => _now - 3_600_000;

    private string Sessions => _temp.Combine("data", "orca", "agy-sessions");

    private string Gemini => _temp.Combine("home", ".gemini");

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(true, false, "D:\\Roaming", null, "C:\\Users\\dev", "D:\\Roaming\\orca\\agy-sessions", "C:\\Users\\dev\\.gemini\\sessions")]
    [InlineData(true, false, " D:\\Roaming\t", null, "C:\\Users\\dev", "D:\\Roaming\\orca\\agy-sessions", "C:\\Users\\dev\\.gemini\\sessions")]
    [InlineData(true, false, " ", "D:\\Config", "C:\\Users\\dev", "C:\\Users\\dev\\AppData\\Roaming\\orca\\agy-sessions", "C:\\Users\\dev\\.gemini\\sessions")]
    [InlineData(true, false, null, null, "C:\\Users\\dev", "C:\\Users\\dev\\AppData\\Roaming\\orca\\agy-sessions", "C:\\Users\\dev\\.gemini\\sessions")]
    [InlineData(false, true, "/ignored", "/ignored", "/Users/dev", "/Users/dev/Library/Application Support/orca/agy-sessions")]
    [InlineData(false, false, null, " /srv/cfg ", "/home/dev", "/srv/cfg/orca/agy-sessions")]
    [InlineData(false, false, "/ignored", "", "/home/dev", "/home/dev/.config/orca/agy-sessions")]
    [InlineData(false, false, null, null, "/home/dev", "/home/dev/.config/orca/agy-sessions")]
    public void SessionFoldersFollowElectronsDataFolder(
        bool windows, bool macOS, string? appData, string? config, string home, params string[] expected)
    {
        string? Variable(string name) => name switch
        {
            "APPDATA" => appData,
            "XDG_CONFIG_HOME" => config,
            _ => null,
        };
        Assert.Equal(expected, AntigravityPaths.OrcaSessionFolders(Variable, windows, macOS, home));
    }

    [Fact]
    public void TheAutomaticEntryEndsWithEverySessionFolderFoundOrNot()
    {
        var home = _temp.Combine("home");
        var folders = AntigravityPaths.OrcaSessionFolders(
            name => name == "APPDATA" ? " " : null, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), home);

        var roots = AntigravityPaths.AutomaticRoots(Gemini, null, folders);

        Assert.Equal(OperatingSystem.IsWindows() ? 2 : 1, folders.Count);
        Assert.All(folders, folder => Assert.StartsWith(home, folder, StringComparison.Ordinal));
        Assert.All(folders, folder => Assert.False(Directory.Exists(folder)));
        var stores = AntigravityPaths.StoreNames.Select(name => AntigravityRoot.Store(Path.Combine(Gemini, name)));
        Assert.Equal([.. stores, .. folders.Select(AntigravityRoot.SessionFolder)], roots);
        Assert.Equal(TranscriptNaming.AntigravitySlots, roots[^1].Naming);
        Assert.Equal(folders[^1], roots[^1].Folder);
    }

    [Fact]
    public void ASessionFolderReadsTheConversationsOfEverySlot()
    {
        var older = Database("aa", First, 1_000);
        var newer = Database("bb", Second, 2_000);
        Directory.CreateDirectory(Path.Combine(Sessions, "cc-without-conversations"));
        File.WriteAllText(Path.Combine(Sessions, "a-file"), "not a slot");
        string[] skipped =
        [
            Database("dd-backup", First, 3_000),
            Empty(Path.Combine(Sessions, "aa", "conversations", "notes.db")),
            Empty(Path.Combine(Sessions, "aa", First + ".db")),
            Empty(Path.Combine(Sessions, "conversations", First + ".db")),
            Empty(Path.Combine(Sessions, "aa", "conversations", "nested", Second + ".db")),
            .. Linked(Path.Combine(Sessions, "ab-link"), Path.Combine("conversations", Second + ".db")),
            .. Linked(Path.Combine(Sessions, "ee", "conversations"), Second + ".db"),
        ];

        Assert.Equal([older, newer], Discover(Sessions).Select(file => file.Path));
        Assert.Equal([newer], Discover(Sessions, limit: 1).Select(file => file.Path));
        Assert.All(new[] { older, newer, newer + AntigravityPaths.WalSuffix }, path => Assert.True(IsWatched(path), path));
        Assert.All(skipped, path => Assert.False(IsWatched(path), path));
    }

    [Fact]
    public void ASlotCreatedWhileRunningIsReadWithoutANewRoot()
    {
        Conversation("slot-a", First, "a", 20);
        var locations = Locations(AntigravityRoot.SessionFolder(Sessions));
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), locations, TodayStart);
        Assert.Equal(1, core.Seed(_now, TodayStart, CancellationToken.None).FilesDiscovered);

        var watched = Conversation("slot-b", Second, "b", 30);
        Assert.True(core.ProcessPaths([watched + AntigravityPaths.WalSuffix], _now, TodayStart));
        Conversation("slot-c", Third, "c", 40);
        Assert.True(core.Rediscover(_now, TodayStart, CancellationToken.None));

        Assert.Equal(3, core.TrackedFileCount);
        var root = Assert.Single(core.WatchRoots, root => root.Family == RootFamily.Antigravity);
        Assert.Equal((Sessions, TranscriptNaming.AntigravitySlots), (root.Path, root.Naming));
        Assert.Equal((3L, 90L), (Today(core).Requests, Today(core).Output));

        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        Assert.Equal(3, analyzer.Run(locations, Enabled, TimeZoneInfo.Utc, CancellationToken.None).FilesDiscovered);
        Assert.Equal(90, analyzer.Days().Sum(day => day.Totals.Output));
    }

    [Fact]
    public void ASessionFolderCreatedAfterStartupIsReadLikeAStoreThatAppears()
    {
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), Locations(AntigravityRoot.SessionFolder(Sessions)), TodayStart);
        Assert.Equal(0, core.Seed(_now, TodayStart, CancellationToken.None).FilesDiscovered);
        Assert.False(core.AnyEnabledRootAvailable);

        Conversation("slot-a", First, "a", 20);
        Assert.True(core.Rediscover(_now, TodayStart, CancellationToken.None));

        Assert.True(core.AnyEnabledRootAvailable);
        Assert.Equal(20, Today(core).Output);
    }

    [Fact]
    public async Task TheSessionFolderWatcherSeesADatabaseInANewSlot()
    {
        Directory.CreateDirectory(Sessions);
        var paths = new ConcurrentQueue<string>();
        using var watcher = RootWatcher.TryCreate(Sessions, TranscriptNaming.AntigravitySlots, paths.Enqueue, static () => { });
        Assert.NotNull(watcher);

        var database = Conversation("slot-new", First, "new", 10);
        var watch = Stopwatch.StartNew();
        while (!paths.Any(path => AntigravityPaths.DatabaseOf(path) == database) && watch.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(25);
        }

        Assert.Contains(paths, path => AntigravityPaths.DatabaseOf(path) == database && IsWatched(path));
    }

    [Fact]
    public void AConversationOfASlotWithoutAWorkspaceShowsOrcaHoweverItsRootIsGiven()
    {
        var bare = Conversation("slot-a", First, "a", 20);
        var named = Conversation("slot-b", Second, "b", 30, "file:///w/nova");

        Assert.Equal([(bare, "orca"), (named, "nova")], Projects(AntigravityRoot.SessionFolder(Sessions)));
        Assert.Equal([(bare, "orca")], Projects(AntigravityRoot.Store(Path.Combine(Sessions, "slot-a"))));
    }

    [Theory]
    [InlineData("orca/agy-sessions/4f2a/conversations", "orca")]
    [InlineData(".gemini/sessions/4f2a/conversations", "orca")]
    [InlineData("work/sessions/4f2a/conversations", "4f2a")]
    [InlineData(".gemini/antigravity-cli/conversations", "antigravity-cli")]
    [InlineData(".t3/userdata/providers/antigravity/9c1e/antigravity-acp/conversations", "antigravity-acp")]
    [InlineData("orca/agy-sessions/4f2a", null)]
    public void AConversationWithoutAWorkspaceShowsItsStoreOrOrca(string folder, string? expected) =>
        Assert.Equal(expected, AntigravityPaths.StoreNameOf(Path.Combine(_temp.Combine(folder.Split('/')), First + ".db")));

    [Fact]
    public void ASlotTakesTheConfiguredTierOfAgysOwnFolder()
    {
        WriteTier(Gemini, "priority");
        WriteTier(Sessions, "flex");
        WriteTier(Path.GetDirectoryName(Sessions)!, "flex");
        var database = Conversation("slot-a", First, "a", 20);

        Assert.Equal("priority", TierOf(database, AntigravityRoot.SessionFolder(Sessions)));
        Assert.Equal("flex", TierOf(database, AntigravityRoot.Store(Path.Combine(Sessions, "slot-a"))));
    }

    [Fact]
    public void ASessionFolderNamedAsAUserLocationReadsNothingAndASlotIsAStore()
    {
        Conversation("slot-a", First, "a", 20);
        foreach (var (location, found) in new[] { (Sessions, 0), (Path.Combine(Sessions, "slot-a"), 1) })
        {
            var locations = Locations(AntigravityRoot.Store(location));
            Assert.Equal(
                [(RootFamily.Antigravity, Path.Combine(location, "conversations"), TranscriptNaming.AntigravityDatabase)],
                locations.FileRoots().Where(root => root.Family == RootFamily.Antigravity));
            using var core = new MonitorCore(new MonitorConfiguration(Enabled), locations, TodayStart);
            Assert.Equal(found, core.Seed(_now, TodayStart, CancellationToken.None).FilesDiscovered);
        }
    }

    /// <summary>Antigravity roots alone; Orca's slots take their configured value from the test's agy folder.</summary>
    private SourceLocations Locations(params AntigravityRoot[] roots) =>
        new(string.Empty, string.Empty, string.Empty, string.Empty, [], AntigravityRoots: roots)
        {
            OrcaConfig = ConfiguredValues.AntigravityConfigIn(Gemini),
        };

    private IReadOnlyList<(string Id, string Project)> Projects(AntigravityRoot root)
    {
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), Locations(root), TodayStart);
        core.Seed(_now, TodayStart, CancellationToken.None);
        return [.. Snapshot(core).Agents.Select(agent => (agent.Id, agent.Project)).Order()];
    }

    private string? TierOf(string database, AntigravityRoot root)
    {
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), Locations(root), TodayStart);
        core.Seed(_now, TodayStart, CancellationToken.None);
        var agent = Assert.Single(Snapshot(core).Agents, agent => agent.Id == database);
        return agent.ConfiguredModes.Facts.SingleOrDefault(fact => fact.Kind == ExecutionModeKind.ServiceTier)?.RawValue;
    }

    private SpeedSnapshot Snapshot(MonitorCore core) => core.BuildSnapshot(_now, TodayStart, MonitorState.Running, false).Snapshot;

    private TokenTotals Today(MonitorCore core) => Snapshot(core).Sources.Single(s => s.Kind == SourceKind.Antigravity).Today;

    /// <summary>A conversation in a slot with one response of <paramref name="output"/> tokens; no workspace unless named.</summary>
    private string Conversation(string slot, string id, string responseId, long output, string workspace = "")
    {
        var path = AgWriter.ConversationPath(Path.Combine(Sessions, slot, "conversations"), id);
        using (var writer = new AgWriter(path))
        {
            writer.Trajectory(AgBlobs.Trajectory(_now - 60_000, workspace))
                .Step(0, AgWriter.Planner, AgWriter.Done,
                    AgBlobs.Step(_now - 2_000, _now - 1_000, usage: AgBlobs.Usage(100, output, responseId: responseId)));
        }

        return Path.GetFullPath(path);
    }

    private string Database(string slot, string id, long modifiedSeconds)
    {
        var path = Empty(Path.Combine(Sessions, slot, "conversations", id + ".db"));
        File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeSeconds(modifiedSeconds).UtcDateTime);
        return path;
    }

    private static string Empty(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    /// <summary>
    /// <paramref name="link"/> as a link to a folder elsewhere that holds the database <paramref name="relative"/>: that database
    /// as seen through the link, or nothing when this system refuses links.
    /// </summary>
    private string[] Linked(string link, string relative)
    {
        var target = _temp.Combine("elsewhere", Path.GetFileName(link));
        Empty(Path.Combine(target, relative));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            Directory.CreateSymbolicLink(link, target);
            return [Path.Combine(link, relative)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void WriteTier(string folder, string tier)
    {
        var path = ConfiguredValues.AntigravityConfigIn(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $$$"""{"userSettings":{"vertexServiceTier":"{{{tier}}}"}}""");
    }

    private static List<DiscoveredFile> Discover(string sessions, int limit = TranscriptDiscovery.MaxFilesPerRoot) =>
        TranscriptDiscovery.Enumerate(sessions, TranscriptNaming.AntigravitySlots, CancellationToken.None, limit);

    private bool IsWatched(string path) => TranscriptDiscovery.IsAcceptablePath(Sessions, path, TranscriptNaming.AntigravitySlots);
}
