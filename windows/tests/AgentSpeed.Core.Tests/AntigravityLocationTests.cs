using System.Security.AccessControl;
using System.Security.Principal;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.History;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;

namespace AgentSpeed.Core.Tests;

public sealed class AntigravityLocationTests : IDisposable
{
    private const string ConversationId = "11111111-2222-4333-8444-555555555555";
    private readonly TempDirectory _temp = new();
    private readonly long _now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static readonly HashSet<SourceKind> Enabled = [SourceKind.Antigravity];

    public void Dispose() => _temp.Dispose();

    private string Store(string relative, string responseId, long output)
    {
        var store = _temp.Combine(relative);
        using var writer = new AgWriter(AgWriter.ConversationPath(Path.Combine(store, "conversations"), ConversationId));
        writer.Trajectory(AgBlobs.Trajectory(_now - 60_000, "/synthetic"))
            .Step(0, AgWriter.Planner, AgWriter.Done,
                AgBlobs.Step(_now - 2000, _now - 1000, usage: AgBlobs.Usage(100, output, responseId: responseId)));
        return store;
    }

    private static SourceLocations Resolve(params string[] stores) => SourceLocations.Resolve(new MonitorConfiguration(Enabled)
    {
        Locations = LocationLists.Automatic.With(LocationFolder.Antigravity, stores.Select(DataLocation.At)),
    });

    [Fact]
    public void ExplicitLocationsReadNativeAndT3TogetherWithoutCountingCopiesTwice()
    {
        var native = Store("home/.gemini/antigravity-cli", "native", 10);
        var first = Store("home/.t3/userdata/providers/antigravity/hash-a/antigravity-acp", "t3-a", 20);
        var second = Store("home/.t3/userdata/providers/antigravity/hash-b/antigravity-acp", "t3-b", 30);
        var copy = _temp.Combine("copy", "conversations");
        Directory.CreateDirectory(copy);
        File.Copy(Path.Combine(first, "conversations", ConversationId + ".db"), Path.Combine(copy, ConversationId + ".db"));
        var locations = Resolve(native, first, second, copy, Path.Combine(first, "conversations"), _temp.Combine("missing"));
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), locations, _now - 3_600_000);
        core.Seed(_now, _now - 3_600_000, CancellationToken.None);
        var source = core.BuildSnapshot(_now, _now - 3_600_000, MonitorState.Running, false).Snapshot.Sources.Single(s => s.Kind == SourceKind.Antigravity);
        Assert.Equal((3L, 60L), (source.Today.Requests, source.Today.Output));

        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        analyzer.Run(locations, Enabled, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.Equal(60, analyzer.Days().Sum(day => day.Totals.Output));
        analyzer.Run(locations, Enabled, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.Equal(60, analyzer.Days().Sum(day => day.Totals.Output));
    }

    [Fact]
    public void AutomaticStoresIncludeT3InstancesWhenRootsAreResolvedAgain()
    {
        var native = Store("home/.gemini/antigravity-cli", "native", 10);
        var first = Store("home/.t3/userdata/providers/antigravity/hash-a/antigravity-acp", "t3-a", 20);
        var second = Store("home/.t3/userdata/providers/antigravity/hash-b/antigravity-acp", "t3-b", 30);
        Directory.CreateDirectory(_temp.Combine("home/.t3/userdata/providers/antigravity/not-a-store"));
        var gemini = _temp.Combine("home/.gemini");
        var t3 = _temp.Combine("home/.t3");
        var roots = AntigravityPaths.Stores(gemini, null, t3);
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), Resolve([.. roots]), _now - 3_600_000);
        Assert.Equal(3, core.Seed(_now, _now - 3_600_000, CancellationToken.None).FilesDiscovered);
        Assert.Equal(60,
            core.BuildSnapshot(_now, _now - 3_600_000, MonitorState.Running, false).Snapshot.Sources.Single(s => s.Kind == SourceKind.Antigravity).Today.Output);
        Assert.Equal([native], AntigravityPaths.Stores(gemini, native, t3));
        Assert.Equal([Path.Combine(first, "conversations")], AntigravityPaths.Stores(gemini, Path.Combine(first, "conversations"), t3));

        var third = Store("home/.t3/userdata/providers/antigravity/hash-c/antigravity-acp", "t3-c", 40);
        core.Rediscover(_now, _now - 3_600_000, CancellationToken.None);
        Assert.Equal(3, core.TrackedFileCount);
        var refreshed = AntigravityPaths.Stores(gemini, null, t3);
        Assert.Contains(Path.GetFullPath(third), refreshed.Select(Path.GetFullPath));
        using var restarted = new MonitorCore(new MonitorConfiguration(Enabled), Resolve([.. refreshed]), _now - 3_600_000);
        Assert.Equal(4, restarted.Seed(_now, _now - 3_600_000, CancellationToken.None).FilesDiscovered);
    }

    [Fact]
    public void T3InstancesAreReadInOrdinalOrderWithoutLinksOrStoresWithoutConversations()
    {
        var providers = _temp.Combine("home", ".t3", "userdata", "providers", "antigravity");
        string[] names = ["b", "a", "C"];
        foreach (var name in names)
        {
            Directory.CreateDirectory(Path.Combine(providers, name, "antigravity-acp", "conversations"));
        }

        Directory.CreateDirectory(Path.Combine(providers, "c-without-conversations", "antigravity-acp"));
        Directory.CreateDirectory(Path.Combine(providers, "d-without-store"));
        File.WriteAllText(Path.Combine(providers, "e-file"), "not an instance");
        var linked = _temp.Combine("elsewhere", "linked");
        Directory.CreateDirectory(Path.Combine(linked, "antigravity-acp", "conversations"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(providers, "a-link"), linked);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var gemini = _temp.Combine("home", ".gemini");
        var stores = AntigravityPaths.DefaultStores(gemini, _temp.Combine("home", ".t3"));
        Assert.Equal(AntigravityPaths.StoreNames.Select(name => Path.Combine(gemini, name)), stores.Take(3));
        Assert.Equal(["C", "a", "b"], stores.Skip(3).Select(store => Path.GetFileName(Path.GetDirectoryName(store))));
        Assert.All(stores.Skip(3), store => Assert.Equal("antigravity-acp", Path.GetFileName(store)));
    }

    [Fact]
    public void T3CodeHomeMovesTheStoresAndARelativeOneFindsNone()
    {
        var home = _temp.Combine("home");
        var gemini = Path.Combine(home, ".gemini");
        Store("home/.t3/userdata/providers/antigravity/hash-a/antigravity-acp", "t3-a", 20);
        var custom = Store("home/custom-t3/userdata/providers/antigravity/hash-x/antigravity-acp", "t3-x", 30);
        var windows = OperatingSystem.IsWindows();
        IReadOnlyList<string> StoresFor(string? value) =>
            AntigravityPaths.Stores(gemini, null, AntigravityPaths.T3CodeHome(name => name == "T3CODE_HOME" ? value : null, windows, home));

        var fallback = StoresFor(null);
        Assert.Equal(4, fallback.Count);
        Assert.Equal(fallback, StoresFor(" \t "));
        Assert.Equal(Path.GetFullPath(custom), Path.GetFullPath(Assert.Single(StoresFor("~/custom-t3").Skip(3))));
        Assert.Equal(Path.GetFullPath(custom), Path.GetFullPath(Assert.Single(StoresFor(Path.Combine(home, "custom-t3")).Skip(3))));
        Assert.Equal(3, StoresFor("custom-t3").Count);
        Assert.Equal(3, StoresFor(Path.Combine(home, "missing")).Count);
    }

    [Theory]
    [InlineData(false, null, "/home/dev", "/home/dev/.t3")]
    [InlineData(false, " \t\n", "/home/dev", "/home/dev/.t3")]
    [InlineData(false, "~", "/home/dev", "/home/dev")]
    [InlineData(false, " ~/t3-work ", "/Users/dev", "/Users/dev/t3-work")]
    [InlineData(false, "~\\t3", "/home/dev", "/home/dev/t3")]
    [InlineData(false, "/srv/t3", "/home/dev", "/srv/t3")]
    [InlineData(false, "t3-data", "/home/dev", null)]
    [InlineData(false, "./t3", "/Users/dev", null)]
    [InlineData(false, "~t3", "/Users/dev", null)]
    [InlineData(true, null, "C:\\Users\\dev", "C:\\Users\\dev\\.t3")]
    [InlineData(true, "~\\t3", "C:\\Users\\dev", "C:\\Users\\dev\\t3")]
    [InlineData(true, "~/t3", "C:\\Users\\dev", "C:\\Users\\dev\\t3")]
    [InlineData(true, "D:/t3", "C:\\Users\\dev", "D:/t3")]
    [InlineData(true, "\\\\server\\share\\t3", "C:\\Users\\dev", "\\\\server\\share\\t3")]
    [InlineData(true, "\\t3", "C:\\Users\\dev", null)]
    [InlineData(true, "D:t3", "C:\\Users\\dev", null)]
    public void T3CodeHomeFollowsTheVariable(bool windows, string? value, string home, string? expected) =>
        Assert.Equal(expected, AntigravityPaths.T3CodeHome(name => name == "T3CODE_HOME" ? value : null, windows, home));

    [Fact]
    public void MissingInvalidAndInaccessibleProvidersKeepTheNativeDefaults()
    {
        var gemini = _temp.Combine("home", ".gemini");
        var t3 = _temp.Combine("home", ".t3");
        var expected = AntigravityPaths.StoreNames.Select(name => Path.Combine(gemini, name)).ToArray();
        Assert.Equal(expected, AntigravityPaths.DefaultStores(gemini, t3));
        var provider = _temp.Combine("home", ".t3", "userdata", "providers", "antigravity");
        Directory.CreateDirectory(Path.GetDirectoryName(provider)!);
        File.WriteAllText(provider, "not a directory");
        Assert.Equal(expected, AntigravityPaths.DefaultStores(gemini, t3));
        File.Delete(provider);
        var directory = Directory.CreateDirectory(provider);
        if (OperatingSystem.IsWindows())
        {
            var original = directory.GetAccessControl();
            var denied = directory.GetAccessControl();
            denied.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
            try
            {
                directory.SetAccessControl(denied);
                Assert.Equal(expected, AntigravityPaths.DefaultStores(gemini, t3));
            }
            finally
            {
                directory.SetAccessControl(original);
            }
        }

        Assert.Equal(expected, AntigravityPaths.DefaultStores(gemini, t3));
        Assert.Equal(expected, AntigravityPaths.DefaultStores(gemini));
    }

    [Fact]
    public void AProviderParentOrWildcardDoesNotReadItsInstances()
    {
        Store("home/.t3/userdata/providers/antigravity/hash-a/antigravity-acp", "a", 20);
        var provider = _temp.Combine("home/.t3/userdata/providers/antigravity");
        foreach (var root in new[] { provider, Path.Combine(provider, "*", "antigravity-acp") })
        {
            var locations = Resolve(root);
            using var core = new MonitorCore(new MonitorConfiguration(Enabled), locations, _now - 3_600_000);
            Assert.Equal(0, core.Seed(_now, _now - 3_600_000, CancellationToken.None).FilesDiscovered);
        }
    }

    [Fact]
    public void OrcaSlotsAreDiscoveredInOrdinalOrderAcrossPrimaryAndGeminiSessionsFallback()
    {
        var gemini = _temp.Combine("home", ".gemini");
        var appData = _temp.Combine("home", "AppData", "Roaming");
        var primary = Path.Combine(appData, "orca", "agy-sessions");
        var fallback = Path.Combine(gemini, "sessions");
        foreach (var name in new[] { "b", "a", "C" })
        {
            Directory.CreateDirectory(Path.Combine(primary, name, "conversations"));
        }

        Directory.CreateDirectory(Path.Combine(primary, "d-without-conversations"));
        Directory.CreateDirectory(Path.Combine(primary, "e-backup", "conversations"));
        File.WriteAllText(Path.Combine(primary, "f-file"), "not a slot");
        Directory.CreateDirectory(Path.Combine(fallback, "z-slot", "conversations"));
        Directory.CreateDirectory(Path.Combine(fallback, "y-backup", "conversations"));
        var linked = _temp.Combine("elsewhere", "linked-slot");
        Directory.CreateDirectory(Path.Combine(linked, "conversations"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(primary, "a-link"), linked);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var stores = AntigravityPaths.DefaultStores(gemini, t3Home: null, orcaDataFolder: appData, includeGeminiSessions: true);
        Assert.Equal(AntigravityPaths.StoreNames.Select(name => Path.Combine(gemini, name)), stores.Take(3));
        Assert.Equal(
            [Path.Combine(primary, "C"), Path.Combine(primary, "a"), Path.Combine(primary, "b"), Path.Combine(fallback, "z-slot")],
            stores.Skip(3));
        Assert.Equal([Path.Combine(primary, "a")], AntigravityPaths.Stores(gemini, Path.Combine(primary, "a"), null, appData, true));
    }

    [Theory]
    [InlineData(true, false, "D:\\Roaming", null, "C:\\Users\\dev", "D:\\Roaming")]
    [InlineData(true, false, "", null, "C:\\Users\\dev", "C:\\Users\\dev\\AppData\\Roaming")]
    [InlineData(true, false, null, null, "C:\\Users\\dev", "C:\\Users\\dev\\AppData\\Roaming")]
    [InlineData(false, true, null, "/ignored", "/Users/dev", "/Users/dev/Library/Application Support")]
    [InlineData(false, false, null, "/srv/cfg", "/home/dev", "/srv/cfg")]
    [InlineData(false, false, null, "", "/home/dev", "/home/dev/.config")]
    [InlineData(false, false, null, null, "/home/dev", "/home/dev/.config")]
    public void OrcaDataFolderFollowsPlatformRules(
        bool windows, bool macOS, string? appData, string? xdg, string home, string expected)
    {
        string? Env(string name) => name switch
        {
            "APPDATA" => appData,
            "XDG_CONFIG_HOME" => xdg,
            _ => null,
        };
        Assert.Equal(expected, AntigravityPaths.OrcaDataFolder(Env, windows, macOS, home));
    }

    [Fact]
    public void StoreNameOfReturnsOrcaForOrcaSlotsAndKeepsNativeNames()
    {
        Assert.Equal("antigravity-cli",
            AntigravityPaths.StoreNameOf(@"C:\Users\dev\.gemini\antigravity-cli\conversations\" + ConversationId + ".db"));
        Assert.Equal("antigravity-acp",
            AntigravityPaths.StoreNameOf(@"C:\Users\dev\.t3\userdata\providers\antigravity\hash\antigravity-acp\conversations\" + ConversationId + ".db"));
        Assert.Equal("orca",
            AntigravityPaths.StoreNameOf(@"C:\Users\dev\AppData\Roaming\orca\agy-sessions\aae2e81e915e9fb51808d26e19a3d248\conversations\" + ConversationId + ".db"));
        Assert.Equal("orca",
            AntigravityPaths.StoreNameOf(@"C:\Users\dev\.gemini\sessions\aae2e81e915e9fb51808d26e19a3d248\conversations\" + ConversationId + ".db"));

        Assert.Equal(@"C:\Users\dev\.gemini\antigravity-cli",
            AntigravityPaths.DisplayStoreOf(@"C:\Users\dev\.gemini\antigravity-cli"));
        Assert.Equal(@"C:\Users\dev\AppData\Roaming\orca\agy-sessions",
            AntigravityPaths.DisplayStoreOf(@"C:\Users\dev\AppData\Roaming\orca\agy-sessions\aae2e81e915e9fb51808d26e19a3d248"));
        Assert.Equal(@"C:\Users\dev\.gemini\sessions",
            AntigravityPaths.DisplayStoreOf(@"C:\Users\dev\.gemini\sessions\aae2e81e915e9fb51808d26e19a3d248"));
    }

    [Fact]
    public void AutomaticAntigravityRediscoveryPicksUpNewlyCreatedOrcaSlotsWhileRunning()
    {
        var gemini = _temp.Combine("home", ".gemini");
        var appData = _temp.Combine("home", "AppData", "Roaming");
        var slot1 = Store("home/AppData/Roaming/orca/agy-sessions/slot1111", "orca-1", 25);
        IReadOnlyList<string> Discover() =>
            AntigravityPaths.DefaultStores(gemini, t3Home: null, orcaDataFolder: appData, includeGeminiSessions: true);

        var locations = new SourceLocations(
            string.Empty, string.Empty, string.Empty, string.Empty, [],
            AntigravityStores: Discover(),
            AntigravityAutomatic: true);
        using var core = new MonitorCore(new MonitorConfiguration(Enabled), locations, _now - 3_600_000)
        {
            AutomaticAntigravityStores = Discover,
        };
        Assert.Equal(1, core.Seed(_now, _now - 3_600_000, CancellationToken.None).FilesDiscovered);
        Assert.Contains(Path.GetFullPath(Path.Combine(slot1, "conversations")),
            core.WatchRoots.Where(r => r.Family == RootFamily.Antigravity).Select(r => Path.GetFullPath(r.Path)));

        // Orca opens a new chat while Agent Speed is already running (without a workspace URI, so fallback project applies).
        var slot2 = _temp.Combine("home", "AppData", "Roaming", "orca", "agy-sessions", "slot2222");
        using (var writer = new AgWriter(AgWriter.ConversationPath(Path.Combine(slot2, "conversations"), "22222222-3333-4444-8555-666666666666")))
        {
            writer.Trajectory(AgBlobs.Trajectory(_now - 5_000, string.Empty))
                .Step(0, AgWriter.Planner, AgWriter.Done,
                    AgBlobs.Step(_now - 2_000, _now - 1_000, usage: AgBlobs.Usage(100, 40, responseId: "orca-2")));
        }

        Assert.True(core.Rediscover(_now, _now - 3_600_000, CancellationToken.None));
        Assert.Equal(2, core.TrackedFileCount);
        Assert.Contains(Path.GetFullPath(Path.Combine(slot2, "conversations")),
            core.WatchRoots.Where(r => r.Family == RootFamily.Antigravity).Select(r => Path.GetFullPath(r.Path)));

        var snapshot = core.BuildSnapshot(_now, _now - 3_600_000, MonitorState.Running, false).Snapshot;
        var source = snapshot.Sources.Single(s => s.Kind == SourceKind.Antigravity);
        Assert.Equal((2L, 65L), (source.Today.Requests, source.Today.Output));
        var orcaAgent = snapshot.Agents.Single(a => a.Id.Contains("22222222-3333-4444-8555-666666666666", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("orca", orcaAgent.Project);
    }
}