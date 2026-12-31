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

    [Theory]
    [MemberData(nameof(ShownCases))]
    public void TheAccountOfTheLatestTurnIsShown(string name)
    {
        var c = Case("shown", name);
        var steps = c.GetProperty("steps").EnumerateArray().ToList();
        var shown = c.GetProperty("shown").EnumerateArray().ToList();
        var collector = new CodexQuotaCollector();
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
    }

    [Fact]
    public void AGroupNotObservedForEightDaysIsDropped()
    {
        var collector = new CodexQuotaCollector();
        collector.Observe(Line("a", T0, 20, T0 + 30 * Day), T0, null);
        Assert.NotNull(collector.Shown(T0 + 8 * Day));
        Assert.Null(collector.Shown(T0 + 8 * Day + 1));
        Assert.Null(collector.Shown(T0));
    }

    // The shown account

    /// <summary>The estimate beside the shown windows is that account's, also while another account's line is newer.</summary>
    [Fact]
    public void TheEstimateFollowsTheShownWindows()
    {
        var estimator = new QuotaEstimator(null, null, clock: () => Now);
        estimator.SetEnabled([SourceKind.Codex]);
        var (a, b) = (Line("a", Now - 2 * Hour, 20, T0 + 3 * Day), Line("b", Now - Hour, 60, T0 + 5 * Day));
        foreach (var (line, cost, creator) in new[] { (a, 2, "acct-a"), (b, 9, "acct-b") })
        {
            estimator.Spent(new ParsedResponse(line.File, SourceKind.Codex, line.File, "gpt-5.5", line.Ts - 30_000, line.Ts - 1_000, new TokenCounts(100, Output: 10),
                CostMicroUsd: cost * Dollar));
            estimator.CodexLine(line, new CodexCreator(Key(creator), line.Ts));
        }

        Assert.True(estimator.BuildIfDue());
        var model = estimator.Latest!.Model;
        Assert.Equal(Key("acct-b"), model.CodexAccount);
        Assert.Equal(9 * Dollar, estimator.Display(SourceKind.Codex, null, Week, Now)!.UsedMicroUsd);

        estimator.Snapshot(new QuotaSnapshot(SourceKind.Codex, a.Ts, a.Windows));
        Assert.Equal(2 * Dollar, estimator.Display(SourceKind.Codex, null, Week, Now)!.UsedMicroUsd);

        // The newest line of an account may be read after the last build: its window tells whose it is.
        Assert.Equal(Key("acct-a"), model.CodexAccountOf(null, Line("a", Now, 21, T0 + 3 * Day + Minute).Windows, Now));
        Assert.Equal(Key("acct-b"), model.CodexAccountOf(null, Line("c", Now, 1, T0 + 6 * Day).Windows, Now));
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

    private static CodexTokenLine Line(string file, long ts, double percent, long resets) =>
        new(file, ts, [QuotaWindow.Of(QuotaWindowKind.SevenDay, percent, resets)], "pro");

    private static string Meta(long ts, string? creator) => "{\"timestamp\":\"" + Ts.Iso(ts) + "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"t\","
        + (creator is null ? string.Empty : "\"creator_account_id\":\"" + creator + "\",") + "\"cwd\":\"/w\"}}";

    /// <summary>A token count line; without a percent its windows are null.</summary>
    private static string Count(long ts, int? percent) => "{\"timestamp\":\"" + Ts.Iso(ts)
        + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null,\"rate_limits\":{\"primary\":"
        + (percent is { } p ? "{\"used_percent\":" + p + ",\"window_minutes\":10080,\"resets_at\":" + (T0 + 3 * Day) / 1000 + "}" : "null") + "}}}";
}
