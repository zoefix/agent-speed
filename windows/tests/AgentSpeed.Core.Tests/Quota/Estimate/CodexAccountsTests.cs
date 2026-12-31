using System.Text;
using System.Text.Json;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Estimate;
using AgentSpeed.Core.Quota.Network;
using AgentSpeed.Core.Remote;
using AgentSpeed.Core.Tests.Locations;
using static AgentSpeed.Core.Tests.Quota.Estimate.EstimateFixture;

namespace AgentSpeed.Core.Tests.Quota.Estimate;

/// <summary>
/// Several Codex accounts at a time (QUOTAS 3 <i>Several accounts</i>, 6, 10.1 <i>Codex history</i>): the cases of
/// codex-accounts-cases.json, and how the parser, the sign-ins, the stored shares and the hosts feed them.
/// </summary>
public sealed class CodexAccountsTests : IDisposable
{
    private const long Now = T0 + 4 * Hour;
    private const long Dollar = 1_000_000;
    private static readonly string Week = EstimateNames.WindowId(QuotaWindowKind.SevenDay, null, QuotaWindow.WeekMinutes);
    private static readonly CodexHomes SeveralHomes = new(true, new Dictionary<string, string>());

    private static readonly Lazy<JsonElement> Document = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(FixtureLocator.PathOf("codex-accounts-cases.json"))).RootElement.Clone());

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    public static TheoryData<string> ShownCases() => Names("shown");

    public static TheoryData<string> SignInCases() => Names("signIn");

    public static TheoryData<string> AccountCases() => Names("accounts");

    private static TheoryData<string> Names(string group)
    {
        var data = new TheoryData<string>();
        foreach (var c in Document.Value.GetProperty(group).EnumerateArray())
        {
            data.Add(c.GetProperty("name").GetString()!);
        }

        return data;
    }

    private static JsonElement Case(string group, string name) =>
        Document.Value.GetProperty(group).EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);

    // The reference's cases

    [Fact]
    public void TheCasesCoverOneHomeAndSeveral()
    {
        var shown = Document.Value.GetProperty("shown").EnumerateArray().ToList();
        Assert.Equal((11, 2), (shown.Count, shown.Count(c => !c.GetProperty("severalHomes").GetBoolean())));
        Assert.Equal((5, 9), (Document.Value.GetProperty("signIn").GetArrayLength(), Document.Value.GetProperty("accounts").GetArrayLength()));
    }

    /// <summary>With several homes the account of the latest turn shows, with one the newest line.</summary>
    [Theory]
    [MemberData(nameof(ShownCases))]
    public void TheShownLineChangesWithTheTurns(string name)
    {
        var c = Case("shown", name);
        var steps = c.GetProperty("steps").EnumerateArray().ToList();
        var shown = c.GetProperty("shown").EnumerateArray().ToList();
        var collector = new CodexQuotaCollector();
        collector.Follow(c.GetProperty("severalHomes").GetBoolean() ? SeveralHomes : CodexHomes.One);
        var rollouts = new Dictionary<string, CodexParser>(StringComparer.Ordinal);
        for (var i = 0; i < steps.Count; i++)
        {
            var file = steps[i].GetProperty("file").GetString()!;
            if (!rollouts.TryGetValue(file, out var rollout))
            {
                var folder = OptionalBool(steps[i], "subagent") == true ? "C:/codex/sessions/subagents/" : "C:/codex/sessions/";
                rollouts.Add(file, rollout = new CodexParser(folder + file + ".jsonl", new Deduper()) { Quota = collector });
            }

            Feed.Lines(rollout, new RecordingSink(), steps[i].GetProperty("line").GetRawText());
            long? expected = shown[i].ValueKind == JsonValueKind.Null ? null : TimeOf(steps[shown[i].GetInt32()]);
            Assert.Equal(expected, collector.Shown(TimeOf(steps[i]))?.ObservedMs);
        }

        QuotaFixtureTests.AssertSnapshot(c.GetProperty("expected"), collector.Shown(TimeOf(steps[^1])));
    }

    private static long TimeOf(JsonElement step) => Ts.Ms(step.GetProperty("line").GetProperty("timestamp").GetString()!);

    [Theory]
    [MemberData(nameof(SignInCases))]
    public void AnyHomesSignInCounts(string name)
    {
        var c = Case("signIn", name);
        var texts = c.GetProperty("homes").EnumerateArray().Prepend(c.GetProperty("default")).Select(t => t.GetString()).ToList();
        var homes = texts.Select((text, i) =>
        {
            var home = Directory.CreateDirectory(_temp.Combine("home" + i)).FullName;
            if (text is not null)
            {
                File.WriteAllText(Path.Combine(home, "auth.json"), text);
            }

            return home;
        }).ToList();

        var signIn = new QuotaSignIn(Path.Combine(homes[0], "auth.json"), _temp.Combine("none.json"), accountHomes: () => homes[1..]);
        Assert.Equal(c.GetProperty("signedIn").GetBoolean(), signIn.Codex);
        Assert.Equal(c.GetProperty("accountIds").EnumerateArray().Select(id => id.GetString()),
            texts.Select(text => text is null ? null : EstimateSignIn.CodexAccountId(Encoding.UTF8.GetBytes(text))));
    }

    [Theory]
    [MemberData(nameof(AccountCases))]
    public void EveryLineGetsItsAccount(string name)
    {
        var c = Case("accounts", name);
        var actual = QuotaEstimatePipelineTests.Run(c.GetProperty("input"));
        foreach (var output in c.GetProperty("expected").EnumerateObject())
        {
            AssertSame(output.Value, ToElement(actual[output.Name]), name + "." + output.Name);
        }
    }

    // Rollouts

    [Fact]
    public void ARolloutNamesItsCreatorByKeyAndItsFirstUsableLine()
    {
        var collector = new CodexQuotaCollector();
        var read = new List<(long Ts, CodexCreator? Creator)>();
        collector.LineRead = (line, made) => read.Add((line.Ts, made));
        var parser = new CodexParser("C:/codex/sessions/rollout-a.jsonl", new Deduper()) { Quota = collector };
        void Append(params string[] lines) => Feed.Lines(parser, new RecordingSink(), lines);

        Append(Meta(T0, "acct-1"), Count(T0 - Hour, 1), Meta(T0 + 1, "acct-2"), Count(T0 + Minute, null));
        Assert.Null(parser.Creator);
        Append(Count(T0 + 2 * Minute, 5), Count(T0 + 3 * Minute, 6));
        var creator = new CodexCreator(Key("acct-1"), T0 + 2 * Minute);
        Assert.Equal(creator, parser.Creator);
        Assert.Equal([(T0 + 2 * Minute, creator), (T0 + 3 * Minute, creator)], read);

        parser.Reset();
        Assert.Null(parser.Creator);
        Append(Meta(T0, null), Count(T0 + Minute, 5));
        Assert.Null(parser.Creator);
        foreach (var id in new[] { "\"\"", "7", "null", "\"" + new string('x', 257) + "\"" })
        {
            var line = Meta(T0, null).Replace("\"cwd\"", "\"creator_account_id\":" + id + ",\"cwd\"", StringComparison.Ordinal);
            Assert.Null(CodexLineReader.Read(Encoding.UTF8.GetBytes(line)).CreatorKey);
        }

        // Read from its middle, a rollout shows a later line first, which may be another account's.
        parser.Reset();
        Append(Count(T0, 5), Meta(T0, "acct-1"), Count(T0 + Minute, 6));
        Assert.Null(parser.Creator);
    }

    // The shown account

    /// <summary>An account no line named for 8 days leaves; the newest stays, however old it is.</summary>
    [Fact]
    public void AnAccountNotUsedForEightDaysLeavesUnlessItIsTheNewest()
    {
        static CodexTokenLine Month(string file, long ts, long resets) =>
            new(file, ts, [QuotaWindow.Of(QuotaWindowKind.Other, 20, resets, minutes: 30 * 24 * 60)], "pro");
        var collector = new CodexQuotaCollector();
        collector.Follow(SeveralHomes);
        Assert.Null(collector.Shown(T0));
        collector.Observe(Month("a", T0, T0 + 20 * Day), T0, null);
        collector.Observe(Month("b", T0 + Day, T0 + 25 * Day), null, null);
        Assert.Equal(T0, collector.Shown(T0 + 8 * Day)!.ObservedMs);
        Assert.Equal(T0 + Day, collector.Shown(T0 + 8 * Day + 1)!.ObservedMs);
        Assert.Equal(T0 + Day, collector.Shown(T0 + 90 * Day)!.ObservedMs);
    }

    /// <summary>
    /// The estimate beside the shown windows is that account's, also while another account's line is newer; with one home the newest line's,
    /// and no creator names it.
    /// </summary>
    [Fact]
    public void TheEstimateFollowsTheShownWindows()
    {
        var now = Now;
        var estimator = new QuotaEstimator(null, null, clock: () => now);
        estimator.SetEnabled([SourceKind.Codex]);
        var (a, b) = (Line("a", Now - 2 * Hour, 20, T0 + 3 * Day), Line("b", Now - Hour, 60, T0 + 5 * Day));
        foreach (var (line, cost, creator) in new[] { (a, 2, "acct-a"), (b, 9, "acct-b") })
        {
            estimator.Spent(new ParsedResponse(line.File, SourceKind.Codex, line.File, "gpt-5.5", line.Ts - 30_000, line.Ts - 1_000, new TokenCounts(100, Output: 10),
                CostMicroUsd: cost * Dollar));
            estimator.CodexLine(line, new CodexCreator(Key(creator), line.Ts));
        }

        estimator.Snapshot(Shown(a));
        Assert.True(estimator.BuildIfDue());
        Assert.Equal(AccountKeys.Key(AccountKeys.Salt, AccountKeys.CodexChainVendor, Week + "@" + (T0 + 5 * Day)), estimator.Latest!.Model.CodexAccount);
        Assert.Equal(9 * Dollar, estimator.Display(SourceKind.Codex, null, Week, now)!.UsedMicroUsd);

        estimator.CodexHomesChanged(SeveralHomes);
        now += QuotaEstimator.BuildIntervalMs;
        Assert.True(estimator.BuildIfDue());
        var model = estimator.Latest!.Model;
        Assert.Equal(Key("acct-b"), model.CodexAccount);
        Assert.Equal(2 * Dollar, estimator.Display(SourceKind.Codex, null, Week, now)!.UsedMicroUsd);
        estimator.Snapshot(Shown(b));
        Assert.Equal(9 * Dollar, estimator.Display(SourceKind.Codex, null, Week, now)!.UsedMicroUsd);

        // The newest line of an account may be read after the last build: its window tells whose it is.
        Assert.Equal(Key("acct-a"), model.CodexAccountOf(null, Shown(Line("a", now, 21, T0 + 3 * Day + Minute)), now));
        Assert.Equal(Key("acct-b"), model.CodexAccountOf(null, Shown(Line("c", now, 1, T0 + 6 * Day)), now));
    }

    /// <summary>
    /// One sign-in covers a rollout: that of its account home in Orca, nobody's elsewhere in Orca's folders (a home that is gone) or with
    /// names in several homes, else the default one.
    /// </summary>
    [Fact]
    public void ASignInNamesOnlyTheRolloutsItCovers()
    {
        const string orca = "/orca/codex-accounts";
        string[] files = ["/c/r1.jsonl", orca + "/a/home/sessions/r2.jsonl", orca + "/gone/home/sessions/r3.jsonl", "/c/r4.jsonl"];
        var input = new EstimateInput
        {
            SeveralCodexHomes = true,
            CodexHomes = new CodexHomeKeys([(orca + "/a/home", "home"), (orca, null)], sharesHistory: false).With(["/c/r4.jsonl"]),
        };
        input.CodexKeys.Add((Now - 2 * Hour, "default"));
        input.CodexLines.AddRange(files.Select((file, i) => Line(file, Now - Hour, 10, Now + (i + 1) * Day)));
        Assert.Equal(["default", "home", Own(3), Own(4)], Accounts());

        // With one home the default sign-in covers every rollout, as ever.
        input.SeveralCodexHomes = false;
        Assert.Equal(["default", "default", "default", "default"], Accounts());

        IEnumerable<string> Accounts() =>
            EstimateModel.Build(input, AccountKeys.Salt, "install", 8).Observations.OrderBy(o => o.R).Select(o => o.Account);
        static string Own(int days) => AccountKeys.Key(AccountKeys.Salt, AccountKeys.CodexChainVendor, Week + "@" + (Now + days * Day));
    }

    /// <summary>
    /// The history can hold a linked rollout under the account home's name while the live reader has it under <c>~/.codex</c>: its lines and
    /// responses count once, under the live name.
    /// </summary>
    [Fact]
    public void ALinkedRolloutHasOneNameInTheEstimate()
    {
        var estimator = new QuotaEstimator(null, null, clock: () => Now);
        estimator.SetEnabled([SourceKind.Codex]);
        var creator = new CodexCreator(Key("acct-1"), Now - 9_000);
        var spent = new EstimateResponse(SourceKind.Codex, null, null, Now - 9_500, "gpt-5.5", 5, 100);
        var share = EstimateFileShare.Of("/h/a", [spent], [Line("/h/a", Now - 9_000, 10, Now + Day)], Now, creator);
        estimator.HistoryUpdated(new EstimateHistory(new Dictionary<string, EstimateFileShare> { ["/h/a"] = share }, Now));
        estimator.CodexLine(Line("/c/a", Now - 9_000, 10, Now + Day), creator);
        estimator.CodexLine(Line("/c/a", Now - 5_000, 11, Now + Day), creator);
        Assert.Equal((false, 3), (estimator.Inputs(Now).SeveralCodexHomes, estimator.Inputs(Now).CodexLines.Count));

        using var monitor = new LiveMonitor(new SpeedHub()) { Estimator = estimator };
        monitor.CodexQuota.Follow(new CodexHomes(true, new Dictionary<string, string> { ["/h/a"] = "/c/a" }));
        var input = estimator.Inputs(Now);
        Assert.True(input.SeveralCodexHomes);
        Assert.Equal([("/c/a", Now - 9_000), ("/c/a", Now - 5_000)], input.CodexLines.Select(l => (l.File, l.Ts)));
        Assert.Equal("/c/a", Assert.Single(input.Responses).File);
        Assert.Equal(new KeyValuePair<string, CodexCreator>("/c/a", creator), Assert.Single(input.CodexCreators));
        Assert.True(input.CodexHomes.TryGet("/c/a", out var key));
        Assert.Null(key);
    }

    [Fact]
    public void TheHomesAreToldOnlyWhenTheyChange()
    {
        var told = new List<CodexHomes>();
        var collector = new CodexQuotaCollector { HomesChanged = told.Add };
        var linked = new CodexHomes(true, new Dictionary<string, string> { ["/h/a"] = "/c/a" });
        var same = new CodexHomes(true, new Dictionary<string, string>(linked.Names));
        var moved = new CodexHomes(true, new Dictionary<string, string> { ["/h/a"] = "/c/b" });
        foreach (var homes in new[] { CodexHomes.One, SeveralHomes, SeveralHomes, linked, same, moved, CodexHomes.One })
        {
            collector.Follow(homes);
        }

        Assert.Equal([SeveralHomes, linked, moved, CodexHomes.One], told);
    }

    // Hosts

    /// <summary>
    /// A relay shows one account's line at a time (REMOTE 11.1) and may go back to an earlier one; a line it cannot name an account for
    /// is that of the account with the same longest window, else the host's own.
    /// </summary>
    [Fact]
    public void AHostsLinesKeepTheirAccounts()
    {
        var estimator = new QuotaEstimator(null, null, clock: () => Now);
        void Show(string file, long ts, double percent, long resets, string? account) => estimator.HostQuota(new RemoteQuotaReport("H",
            new QuotaSnapshot(SourceKind.Codex, ts, Line(file, ts, percent, resets).Windows), true, true, QuotaRouteStatus.Ok(ts), account));
        string? Shown() => estimator.Latest!.Model.CodexAccountOf("H", null, Now);

        Show("a", Now - 3 * Hour, 20, T0 + 3 * Day, Key("acct-a"));
        Show("b", Now - 2 * Hour, 60, T0 + 5 * Day, Key("acct-b"));
        Show("a", Now - 3 * Hour, 20, T0 + 3 * Day, Key("acct-a"));
        Assert.True(estimator.BuildIfDue());
        Assert.Equal(Key("acct-b"), Shown());
        Assert.Equal(20, estimator.Display(SourceKind.Codex, "H", Week, Now)!.LivePercent);
        Assert.Equal(2, estimator.Latest!.Model.Observations.Count);

        var model = Build([(Now - 3 * Hour, T0 + 3 * Day, Key("acct-a")), (Now - 2 * Hour, T0 + 3 * Day, null), (Now - Hour, T0 + 6 * Day, null)]);
        Assert.Equal([Key("acct-a"), Key("acct-a"), model.HostPair("H", SourceKind.Codex)], model.Observations.Select(o => o.Account));
        Assert.Equal(model.HostPair("H", SourceKind.Codex), model.HostAccountOf("H", SourceKind.Codex, Now));

        // An older relay names none: every line is the host's own account's, as ever.
        model = Build([(Now - 3 * Hour, T0 + 3 * Day, null), (Now - Hour, T0 + 6 * Day, null)]);
        Assert.All(model.Observations, o => Assert.Equal(model.HostPair("H", SourceKind.Codex), o.Account));

        static EstimateModel Build((long Ts, long Resets, string? Account)[] lines)
        {
            var input = new EstimateInput();
            input.HostSnapshots.AddRange(lines.Select(l => new HostSnapshot("H", SourceKind.Codex, l.Ts, Line("x", l.Ts, 10, l.Resets).Windows, l.Account, null, null)));
            return EstimateModel.Build(input, AccountKeys.Salt, "install", 8);
        }
    }

    // Sign-ins of the homes

    [Fact]
    public void EveryAccountHomeHasASignInOfItsOwn()
    {
        using var tree = new OrcaTree();
        tree.Write($"{OrcaTree.Accounts}/one/home/auth.json", Auth("acct-1"));
        tree.Folder($"{OrcaTree.Accounts}/one/home/sessions");
        tree.Folder($"{OrcaTree.Accounts}/two/home/sessions");
        var signIn = new EstimateSignIn(AccountKeys.Salt, tree.At("home/.codex/auth.json"), tree.At("none.json"), () => tree.Homes());
        Assert.True(signIn.RefreshCodexHomes(Now));
        AssertHomes();
        Assert.False(signIn.RefreshCodexHomes(Now + 1));

        // A home belongs to one account for its whole life: the key stays when the file goes away for a while, or the home for good.
        tree.Remove($"{OrcaTree.Accounts}/one/home/auth.json");
        Assert.False(signIn.RefreshCodexHomes(Now + 2 * Minute));
        Directory.Delete(tree.At($"{OrcaTree.Accounts}/one"), recursive: true);
        Assert.False(signIn.RefreshCodexHomes(Now + 4 * Minute));
        AssertHomes();

        tree.Folder(OrcaTree.Store);
        tree.Link($"{OrcaTree.Accounts}/three/home/sessions", OrcaTree.Store);
        Assert.True(signIn.RefreshCodexHomes(Now + 6 * Minute));
        Assert.True(signIn.CodexHomes.SharesHistory);

        void AssertHomes()
        {
            var homes = signIn.CodexHomes;
            Assert.False(homes.SharesHistory);
            Assert.True(homes.TryGet(tree.At($"{OrcaTree.Accounts}/one/home/sessions/r.jsonl"), out var one));
            Assert.Equal(Key("acct-1"), one);
            Assert.True(homes.TryGet(tree.At($"{OrcaTree.Accounts}/two/home/sessions/r.jsonl"), out var two));
            Assert.Null(two);
            Assert.True(homes.TryGet(tree.At("data/orca/codex-runtime-home/home/sessions/r.jsonl"), out var shared));
            Assert.Null(shared);
            Assert.False(homes.TryGet(tree.At(OrcaTree.Store + "/r.jsonl"), out _));
        }
    }

    [FileLinkTheory]
    [InlineData("acct-9")]
    public void AnAuthFileBehindALinkNamesNobody(string account)
    {
        using var tree = new OrcaTree();
        tree.Write("elsewhere/auth.json", Auth(account));
        tree.Link($"{OrcaTree.Accounts}/one/home/auth.json", "elsewhere/auth.json");
        var homes = tree.Homes();
        Assert.Single(homes.Accounts);
        Assert.False(new QuotaSignIn(tree.At("none/auth.json"), tree.At("none.json"), accountHomes: () => homes.Accounts).Codex);
        var signIn = new EstimateSignIn(AccountKeys.Salt, tree.At("none/auth.json"), tree.At("none.json"), () => homes);
        signIn.RefreshCodexHomes(Now);
        Assert.True(signIn.CodexHomes.TryGet(tree.At($"{OrcaTree.Accounts}/one/home/sessions/r.jsonl"), out var key));
        Assert.Null(key);
    }

    // The stored form

    [Fact]
    public void TheStoredFormKeepsARolloutsCreator()
    {
        var creator = new CodexCreator(Key("acct-1"), Now - Hour);
        CodexTokenLine[] lines = [Line("f", Now - Hour, 10, Now + Day), Line("f", Now, 11, Now + Day)];
        var share = EstimateFileShare.Of("f", [], lines, Now, creator);
        var back = EstimateFileShare.Decode(share.Encode(), "f")!;
        Assert.Equal(creator, back.Creator);
        Assert.Equal(creator, back.Since(Now).Creator);
        Assert.Same(EstimateFileShare.Empty, back.Since(Now + 1));
        Assert.Null(EstimateFileShare.Of("f", [], [], Now, creator).Creator);
        Assert.Null(EstimateFileShare.Decode("""{"r":[],"l":[]}"""u8, "f")!.Creator);
        foreach (var broken in new[] { "7", "[]", "[\"acct-1\",5]", "[\"0123456789abcdef\",null]" })
        {
            Assert.Null(EstimateFileShare.Decode(Encoding.UTF8.GetBytes("{\"r\":[],\"l\":[],\"c\":" + broken + "}"), "f"));
        }
    }

    // Helpers

    private static string Key(string account) => AccountKeys.Key(AccountKeys.Salt, AccountKeys.CodexVendor, account);

    private static string Auth(string account) => "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"account_id\":\"" + account + "\"}}";

    private static QuotaSnapshot Shown(CodexTokenLine line) => new(SourceKind.Codex, line.Ts, line.Windows);

    private static CodexTokenLine Line(string file, long ts, double percent, long resets) =>
        new(file, ts, [QuotaWindow.Of(QuotaWindowKind.SevenDay, percent, resets)], "pro");

    private static string Meta(long ts, string? creator) => "{\"timestamp\":\"" + Ts.Iso(ts) + "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"t\","
        + (creator is null ? string.Empty : "\"creator_account_id\":\"" + creator + "\",") + "\"cwd\":\"/w\"}}";

    /// <summary>A token count line; without a percent its windows are null.</summary>
    private static string Count(long ts, int? percent) => "{\"timestamp\":\"" + Ts.Iso(ts)
        + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null,\"rate_limits\":{\"primary\":"
        + (percent is { } p ? "{\"used_percent\":" + p + ",\"window_minutes\":10080,\"resets_at\":" + (T0 + 3 * Day) / 1000 + "}" : "null") + "}}}";
}
