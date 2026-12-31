using System.Globalization;
using System.Text.Json;
using AgentSpeed.Core.History;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests.Locations;

/// <summary>
/// The Codex homes Orca keeps (METRICS 4.2 <i>Orca's Codex homes</i>): the trees of codex-homes-expected.json as the reference reads
/// them, in the running monitor and in the daily history.
/// </summary>
public sealed class OrcaCodexHomesTests : IDisposable
{
    private const string Day = "2026/12/01";
    private static readonly long Today = Ts.Ms("2026-12-01T00:00:00Z");
    private static readonly long Now = Ts.Ms("2026-12-01T09:00:00Z");
    private static readonly HashSet<SourceKind> Enabled = [SourceKind.Codex];

    private static readonly Lazy<JsonElement> Document = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(FixtureLocator.PathOf("codex-homes-expected.json"))).RootElement.Clone());

    private readonly OrcaTree _tree = new();
    private readonly Owners _owners = new();

    public void Dispose() => _tree.Dispose();

    // The reference's cases

    public static TheoryData<string> Cases() => CasesOf(linkedFiles: false);

    public static TheoryData<string> CasesWithLinkedFiles() => CasesOf(linkedFiles: true);

    private static TheoryData<string> CasesOf(bool linkedFiles)
    {
        var data = new TheoryData<string>();
        foreach (var c in Document.Value.GetProperty("cases").EnumerateArray())
        {
            var links = c.GetProperty("tree").EnumerateArray()
                .Any(s => s[0].GetString() == "link" && s[1].GetString()!.EndsWith(".jsonl", StringComparison.Ordinal));
            if (links == linkedFiles)
            {
                data.Add(c.GetProperty("why").GetString()!);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ATreeIsReadAsTheReferenceReadsIt(string why) => Check(why);

    [FileLinkTheory]
    [MemberData(nameof(CasesWithLinkedFiles))]
    public void ATreeWithALinkedRolloutIsToo(string why) => Check(why);

    private void Check(string why)
    {
        var c = Document.Value.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("why").GetString() == why);
        var codexHome = c.TryGetProperty("codexHome", out var elsewhere) ? elsewhere.GetString() : null;
        var expected = c.GetProperty("expected");
        _tree.Build(c.GetProperty("tree"));
        var locations = _tree.Locations(codexHome);
        Assert.Equal(Paths(expected, "roots"), locations.CodexRoots().Select(_tree.Relative));
        Assert.Equal(Paths(expected, "accounts"), locations.OrcaHomes!.Accounts.Select(_tree.Relative));
        Assert.Equal(expected.GetProperty("sharedHistory").GetBoolean(), locations.OrcaHomes.SharesHistory);

        var names = new CodexFileNames(_tree.Identity);
        var found = locations.CodexRoots().Select(root => TranscriptDiscovery.Enumerate(root, TranscriptNaming.CodexRollout)).ToList();
        names.Update(found);
        Assert.Equal(Paths(expected, "read"),
            found.SelectMany(files => names.Read(files).Select(f => f.Path).Order(StringComparer.Ordinal)).Select(_tree.Relative));
        AssertSkipped(expected, names);

        using var core = Core(codexHome);
        core.Seed(Now, Today, CancellationToken.None);
        Assert.Equal(Paths(expected, "read").Order(StringComparer.Ordinal), Read(core));
        AssertSkipped(expected, core.CodexNames);
        foreach (var file in expected.GetProperty("owners").EnumerateObject())
        {
            Assert.Equal(
                file.Value.EnumerateObject().Select(r => (r.Name, r.Value.GetInt64())).Order(),
                _owners.Of(_tree.At(file.Name)).Order());
        }
    }

    /// <summary>The document's <c>live</c> steps: the name in use stays, a new account appears, a file moves.</summary>
    [Fact]
    public void EveryRediscoveryFollowsTheHomes()
    {
        using var core = Core();
        core.Seed(Now, Today, CancellationToken.None);
        foreach (var step in Document.Value.GetProperty("live").EnumerateArray())
        {
            _tree.Build(step.GetProperty("do"));
            core.Rediscover(Now, Today, CancellationToken.None);
            Assert.Equal(Paths(step, "read"), Read(core));
            AssertSkipped(step, core.CodexNames);
        }

        Assert.Equal(110, TodayOutput(core));
        Assert.Equal(110, _owners.Total);
    }

    // Folders

    [Fact]
    public void TheAccountFoldersPerPlatform()
    {
        static IReadOnlyList<string> Of(string? variable, string value, bool windows, bool macOS, string home) =>
            OrcaCodexHomes.AccountFoldersOf(name => name == variable ? value : null, windows, macOS, home);
        Assert.Equal([@"D:\Roaming\orca\codex-accounts"], Of("APPDATA", @"D:\Roaming", windows: true, macOS: false, @"C:\Users\dev"));
        Assert.Equal([@"C:\Users\dev\AppData\Roaming\orca\codex-accounts"], Of("APPDATA", " ", windows: true, macOS: false, @"C:\Users\dev"));
        Assert.Equal(["/Users/dev/Library/Application Support/orca/codex-accounts", "/Users/dev/.local/share/orca/codex-accounts"],
            Of(null, string.Empty, windows: false, macOS: true, "/Users/dev"));
        Assert.Equal(["/home/dev/.config/orca/codex-accounts", "/home/dev/.local/share/orca/codex-accounts"],
            Of(null, string.Empty, windows: false, macOS: false, "/home/dev"));
    }

    [Fact]
    public void TheFirst256AccountsCount()
    {
        for (var i = 0; i < OrcaCodexHomes.MaxAccounts + 2; i++)
        {
            _tree.Folder(string.Create(CultureInfo.InvariantCulture, $"{OrcaTree.Accounts}/a{i:D3}/home/sessions"));
        }

        var homes = _tree.Homes();
        Assert.Equal(OrcaCodexHomes.MaxAccounts, homes.Accounts.Count);
        Assert.Equal(_tree.At($"{OrcaTree.Accounts}/a255/home"), homes.Accounts[^1]);
    }

    [Fact]
    public void WithoutOrcaNothingChanges()
    {
        var homes = _tree.Homes();
        Assert.Empty(homes.AccountFolders);
        Assert.Empty(homes.Accounts);
        Assert.Empty(homes.Roots);
        Assert.False(homes.SharesHistory);
        Assert.Empty(_tree.Homes("work/codex").Roots);
        Assert.Equal([_tree.At(OrcaTree.Store)], _tree.Locations().CodexRoots());
    }

    // While running

    /// <summary>The homes come after the default root and before the user locations; one watch per accounts folder serves them all.</summary>
    [Fact]
    public void HomesJoinBeforeTheUserLocationsUnderOneWatch()
    {
        var user = _tree.Folder("work/sessions");
        _tree.Folder(OrcaTree.Store);
        using var core = Core(more: [user]);
        core.Seed(Now, Today, CancellationToken.None);
        Assert.Equal([_tree.At(OrcaTree.Store), user], Codex(core.WatchRoots));

        var one = _tree.Folder($"{OrcaTree.Accounts}/one/home/sessions");
        var two = _tree.Folder($"{OrcaTree.Accounts}/two/home/sessions");
        core.Rediscover(Now, Today, CancellationToken.None);
        Assert.Equal([_tree.At(OrcaTree.Store), one, two, user], Codex(core.Roots));
        Assert.Equal([_tree.At(OrcaTree.Store), user, _tree.At(OrcaTree.Accounts)], Codex(core.WatchRoots));
        var watched = core.WatchRoots.Single(r => r.Path == _tree.At(OrcaTree.Accounts));
        Assert.True(watched is { Enabled: true, Available: true, Naming: TranscriptNaming.CodexRollout });

        core.Rediscover(Now, Today, CancellationToken.None);
        Assert.Same(watched, core.WatchRoots.Single(r => r.Path == _tree.At(OrcaTree.Accounts)));
        Assert.Equal(4, Codex(core.Roots).Count());
    }

    /// <summary>A home that is gone, or whose sessions Orca moved into <c>~/.codex</c> behind a link, leaves; nothing counts twice.</summary>
    [Fact]
    public void AHomeThatIsGoneOrBecameALinkLeaves()
    {
        var moved = Rollout("s-one", ("resp-1", 1, 50));
        _tree.Write(Account("one", "aaaa"), moved);
        _tree.Write(Account("two", "bbbb"), Rollout("s-two", ("resp-2", 2, 60)));
        using var core = Core(more: [_tree.At($"{OrcaTree.Accounts}/two/home/sessions")]);
        core.Seed(Now, Today, CancellationToken.None);
        Assert.Equal(110, TodayOutput(core));

        Directory.Delete(_tree.At($"{OrcaTree.Accounts}/one/home/sessions"), recursive: true);
        _tree.Write($"{OrcaTree.Store}/{Day}/{Name("aaaa")}", moved);
        _tree.Link($"{OrcaTree.Accounts}/one/home/sessions", OrcaTree.Store);
        Assert.True(core.Rediscover(Now, Today, CancellationToken.None));
        Assert.Equal([$"{OrcaTree.Accounts}/two/home/sessions/{Day}/{Name("bbbb")}", $"{OrcaTree.Store}/{Day}/{Name("aaaa")}"], Read(core));
        Assert.Equal(110, TodayOutput(core));

        // The account a user also listed by hand stays listed when Orca drops it. The link goes first: .NET fails on a junction
        // inside a folder it deletes.
        Directory.Delete(_tree.At($"{OrcaTree.Accounts}/one/home/sessions"));
        Directory.Delete(_tree.At(OrcaTree.Accounts), recursive: true);
        core.Rediscover(Now, Today, CancellationToken.None);
        Assert.Equal([_tree.At(OrcaTree.Store), _tree.At($"{OrcaTree.Accounts}/two/home/sessions")], Codex(core.Roots));
        Assert.Equal(110, TodayOutput(core));
    }

    /// <summary>What a watcher reports: a further name of a file that is read, a change through that name, a new rollout.</summary>
    [Fact]
    public void AReportedNameOfAFileThatIsReadMeansThatFile()
    {
        var own = Account("one", "aaaa");
        var linked = $"{OrcaTree.Store}/{Day}/{Name("aaaa")}";
        _tree.Write(own, Rollout("s-one", ("resp-1", 1, 50)));
        _tree.Folder(OrcaTree.Store);
        using var core = Core();
        core.Seed(Now, Today, CancellationToken.None);

        _tree.HardLink(linked, own);
        core.ProcessPaths([_tree.At(linked)], Now, Today);
        Assert.Equal([own], Read(core));
        Assert.Equal(_tree.At(own), core.CodexNames.InUse(_tree.At(linked)));

        File.AppendAllLines(_tree.At(linked), Turn("resp-2", 2, 60));
        Assert.True(core.ProcessPaths([_tree.At(linked)], Now, Today));
        Assert.Equal(110, TodayOutput(core));

        // The name in use goes away: the other one is a new file from then on, whose responses are owned already.
        _tree.Remove(own);
        core.ProcessPaths([_tree.At(own), _tree.At(linked)], Now, Today);
        Assert.Equal([linked], Read(core));
        File.AppendAllLines(_tree.At(linked), Turn("resp-3", 3, 7));
        Assert.True(core.ProcessPaths([_tree.At(linked)], Now, Today));
        Assert.Equal(117, TodayOutput(core));

        var two = _tree.Write(Account("one", "bbbb"), Rollout("s-two", ("resp-4", 4, 3)));
        Assert.True(core.ProcessPaths([two], Now, Today));
        Assert.Equal(120, TodayOutput(core));
    }

    /// <summary>Equal names alone never make one file: a copy resumed in another account goes on by itself.</summary>
    [Fact]
    public void AnIdentityThatIsMissingOrZeroEqualsNothing()
    {
        DiscoveredFile[] files = [new("/a/r.jsonl", 1, DateTime.UnixEpoch), new("/b/r.jsonl", 2, DateTime.UnixEpoch)];
        foreach (var identity in new FileIdentity?[] { null, new FileIdentity(5, 5, 0) })
        {
            var names = new CodexFileNames(_ => identity);
            names.Update([[files[0]], [files[1]]]);
            Assert.Equal([files[0]], names.Read([files[0]]));
            Assert.Equal([files[1]], names.Read([files[1]]));
            Assert.Null(names.Join("/c/r.jsonl", ["/a/r.jsonl"]));
        }
    }

    /// <summary>
    /// The folders of a file's names may disagree on its size and time (NTFS); the newest is right. Identities are read once per change,
    /// and only for names found twice.
    /// </summary>
    [Fact]
    public void TheNewestStampOfAFilesNamesCounts()
    {
        var early = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var asked = new List<string>();
        var names = new CodexFileNames(path =>
        {
            asked.Add(path);
            return new FileIdentity(0, 1, 9);
        });
        DiscoveredFile stale = new("/a/r.jsonl", 10, early), written = new("/b/r.jsonl", 90, early.AddMinutes(5)), alone = new("/b/s.jsonl", 1, early);
        names.Update([[stale], [written, alone]]);
        Assert.Equal([written with { Path = stale.Path }], names.Read([stale]));
        Assert.Equal([alone], names.Read([written, alone]));
        Assert.Equal(["/a/r.jsonl", "/b/r.jsonl"], asked);

        names.Update([[stale], [written, alone]], (path, _) => path == written.Path);
        Assert.Equal([written, alone], names.Read([written, alone]));
        Assert.Equal(written.Path, names.InUse(stale.Path));
        Assert.Equal(2, asked.Count);
        names.Update([[stale], [written with { Length = 95 }]]);
        Assert.Equal(["/a/r.jsonl", "/b/r.jsonl", "/b/r.jsonl"], asked);
    }

    // History

    /// <summary>A rollout stored under an account's name and then linked into <c>~/.codex</c> keeps its contributions and counts once.</summary>
    [Fact]
    public void TheHistoryCountsARolloutWithTwoNamesOnce()
    {
        var own = Account("one", "aaaa");
        var linked = $"{OrcaTree.Store}/{Day}/{Name("aaaa")}";
        _tree.Write(own, Rollout("s-one", ("resp-1", 1, 50)));
        using var store = HistoryStore.Open(_tree.At("store/history.sqlite"));
        Assert.Equal((1L, 50L), Analyze(store));

        _tree.HardLink(linked, own);
        Assert.Equal((1L, 50L), Analyze(store));
        File.AppendAllLines(_tree.At(own), Turn("resp-2", 2, 60));
        Assert.Equal((2L, 110L), Analyze(store));
        Assert.Equal((2L, 110L), Analyze(store));
    }

    [Fact]
    public void TheHistoryReadsARealArchiveAndNeverALinkedOne()
    {
        _tree.Write($"home/.codex/archived_sessions/{Name("cccc")}", Rollout("s-three", ("resp-3", 3, 70)));
        _tree.Write(Account("one", "aaaa"), Rollout("s-one", ("resp-1", 1, 50)));
        _tree.Write($"{OrcaTree.Accounts}/one/home/archived_sessions/{Name("bbbb")}", Rollout("s-two", ("resp-2", 2, 60)));
        _tree.Folder($"{OrcaTree.Accounts}/two/home/sessions");
        _tree.Link($"{OrcaTree.Accounts}/two/home/archived_sessions", "home/.codex/archived_sessions");

        var roots = HistoryAnalyzer.Roots(_tree.Locations(), Enabled).Select(r => _tree.Relative(r.Path));
        Assert.Equal([OrcaTree.Store, "home/.codex/archived_sessions", $"{OrcaTree.Accounts}/one/home/sessions",
            $"{OrcaTree.Accounts}/one/home/archived_sessions", $"{OrcaTree.Accounts}/two/home/sessions"], roots);
        using var store = HistoryStore.Open(_tree.At("store/history.sqlite"));
        Assert.Equal((3L, 180L), Analyze(store));
    }

    // Helpers

    private (long Requests, long Output) Analyze(HistoryStore store)
    {
        var analyzer = new HistoryAnalyzer(store, new HistoryOptions { CodexIdentity = _tree.Identity });
        analyzer.Run(_tree.Locations(), Enabled, TimeZoneInfo.Utc, CancellationToken.None);
        var totals = analyzer.Days().Select(d => d.Totals).ToList();
        return (totals.Sum(t => t.Requests), totals.Sum(t => t.Output));
    }

    private MonitorCore Core(string? codexHome = null, params string[] more) =>
        new(new MonitorConfiguration(Enabled), _tree.Locations(codexHome) with { MoreCodexRoots = more }, Today, _owners)
        {
            CurrentOrcaHomes = () => _tree.Homes(codexHome),
            CodexNames = new CodexFileNames(_tree.Identity),
        };

    private IEnumerable<string> Read(MonitorCore core) => core.TrackedPaths.Select(_tree.Relative).Order(StringComparer.Ordinal);

    private static IEnumerable<string> Codex(IEnumerable<SourceRoot> roots) => roots.Where(r => r.Family == RootFamily.Codex).Select(r => r.Path);

    private static long TodayOutput(MonitorCore core) =>
        core.BuildSnapshot(Now, Today, MonitorState.Running, observeLive: false).Snapshot.Today.Output;

    private static IEnumerable<string> Paths(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().Select(p => p.GetString()!);

    private void AssertSkipped(JsonElement expected, CodexFileNames names) => Assert.All(expected.GetProperty("skipped").EnumerateObject(),
        skipped => Assert.Equal(_tree.At(skipped.Value.GetString()!), names.InUse(_tree.At(skipped.Name))));

    private static string Name(string id) => $"rollout-2026-12-01T08-00-00-{id}.jsonl";

    private static string Account(string account, string id) => $"{OrcaTree.Accounts}/{account}/home/sessions/{Day}/{Name(id)}";

    private static string[] Rollout(string session, params (string Id, int Minute, int Output)[] responses) =>
    [
        "{\"timestamp\":\"2026-12-01T08:00:00.000Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + session + "\",\"cwd\":\"/work/atlas\"}}",
        .. responses.SelectMany(r => Turn(r.Id, r.Minute, r.Output)),
    ];

    private static string[] Turn(string id, int minute, int output)
    {
        var at = string.Create(CultureInfo.InvariantCulture, $"2026-12-01T08:{minute:D2}:");
        return
        [
            "{\"timestamp\":\"" + at + "01.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}",
            "{\"timestamp\":\"" + at + "05.000Z\",\"type\":\"token_usage_record\",\"payload\":{\"response_id\":\"" + id
                + "\",\"usage\":{\"input_tokens\":100,\"cached_input_tokens\":0,\"output_tokens\":" + output.ToString(CultureInfo.InvariantCulture)
                + ",\"reasoning_output_tokens\":0}}}",
        ];
    }

    /// <summary>Which file each response was counted for.</summary>
    private sealed class Owners : IResponseObserver
    {
        private readonly List<ParsedResponse> _counted = [];

        public long Total => _counted.Sum(r => r.Tokens.Output);

        public IEnumerable<(string Key, long Output)> Of(string path) =>
            _counted.Where(r => LocationPaths.Comparer.Equals(r.AgentId, path)).Select(r => (r.Key, r.Tokens.Output));

        public void OnResponse(ParsedResponse response, bool isCompletion, bool seeded)
        {
            if (isCompletion)
            {
                _counted.Add(response);
            }
        }
    }
}
