using AgentSpeed.Core;
using AgentSpeed.Core.Intelligence;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Remote;
using AgentSpeed.Presentation.Boards;
using AgentSpeed.Presentation.Boards.Live;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings.Boards;
using AgentSpeed.Presentation.Settings.Orbs;
using AgentSpeed.Presentation.Titles;
using static AgentSpeed.Presentation.Tests.Boards.BoardGroupingTests;

namespace AgentSpeed.Presentation.Tests.Boards;

/// <summary>DESIGN 2c, Resting rows: a board without agents keeps its latest root agents of today as idle groups.</summary>
public class BoardRestingTests
{
    private const string Remote = "h1";

    private static readonly Localizer En = new(Localizer.LoadEmbeddedTable(), LanguageCodes.En);

    private static BoardTexts Texts() => new(En, TitleTheme.Vehicles);

    // A resting agent as the engine gives it: idle, no live value, its own resting score or none.
    private static AgentStatus Rest(string id, int minutesAgo, SourceKind source = SourceKind.ClaudeCode, double? score = null,
        string host = RemoteHost.LocalId) =>
        new(id, source, "p-" + id, "model", AgentPhase.Idle, false, Rate.Zero, null, Epoch.AddMinutes(-minutesAgo))
        {
            Host = host,
            Intelligence = score is { } s ? BoardLiveMetricsTests.Scored(s, PerfForm.Resting, false, id) : AgentIntelligence.None,
        };

    private static readonly AgentStatus[] Latest =
    [
        Rest("r1", 20, score: 400),
        Rest("r2", 25, score: 900),
        Rest("x1", 30, SourceKind.Codex),
        Rest("r3", 35, score: 700),
        Rest("r4", 40, score: 650),
        Rest("r5", 45, score: 1200),
    ];

    private static SpeedSnapshot Snapshot(double seconds, IReadOnlyList<AgentStatus> resting, params AgentStatus[] agents) =>
        BoardLiveFeedTests.Snapshot(seconds, agents) with { RestingAgents = resting };

    private static BoardFeed Feed(SourceSet? sources = null, IReadOnlySet<string>? hosts = null)
    {
        var feed = new BoardFeed("b");
        feed.Configure(sources, SpeedMetric.Output, 2000, 0, hosts: hosts);
        return feed;
    }

    [Fact]
    public void ABoardWithoutAgentsShowsItsFiveLatestRootsAsIdleGroups()
    {
        var data = Feed().Update(Snapshot(0, Latest), 0);

        Assert.True(data.Resting);
        Assert.Equal(["r1", "r2", "x1", "r3", "r4"], data.Groups.Select(g => g.Id));
        Assert.All(data.Groups, g =>
        {
            Assert.Empty(g.Subs);
            Assert.Equal(0, g.Live);
            Assert.Equal(AgentPhase.Idle, g.BadgePhase);
            Assert.Equal(g.Root.Intelligence.Score, g.Intelligence.Score);
        });
        Assert.Empty(data.Events);
        Assert.Equal(0, data.Value);
        Assert.Equal((0, 0), (data.Generating, data.Tools));
    }

    [Fact]
    public void OnlyTheBoardsAvailableSourcesAndHostsRest()
    {
        Assert.Equal(["x1"], Feed(SourceSet.Of(SourceKind.Codex)).Update(Snapshot(0, Latest), 0).Groups.Select(g => g.Id));

        var remote = Latest.Prepend(Rest("far", 10, host: Remote)).ToArray();
        Assert.Equal(["far", "r1", "r2", "x1", "r3"], Feed().Update(Snapshot(0, remote), 0).Groups.Select(g => g.Id));
        var local = new HashSet<string>(StringComparer.Ordinal) { RemoteHost.LocalId };
        Assert.Equal(["r1", "r2", "x1", "r3", "r4"], Feed(hosts: local).Update(Snapshot(0, remote), 0).Groups.Select(g => g.Id));

        // A disabled source's rows leave, whatever the board's set.
        var snapshot = Snapshot(0, Latest);
        var claudeOff = snapshot with { Sources = [.. snapshot.Sources.Select(x => x.Kind == SourceKind.ClaudeCode ? x with { Enabled = false } : x)] };
        Assert.Equal(["x1"], Feed().Update(claudeOff, 0).Groups.Select(g => g.Id));
        var claudeOnly = Feed(SourceSet.Of(SourceKind.ClaudeCode)).Update(claudeOff, 0);
        Assert.False(claudeOnly.Resting);
        Assert.Empty(claudeOnly.Groups);
    }

    [Fact]
    public void NothingRestsWhileTheHostsAreOfflineOrAnEffectIsPreviewed()
    {
        var offline = Snapshot(0, [Rest("far", 10, host: Remote)]) with
        {
            Hosts =
            [
                new HostStatus(RemoteHost.LocalId, "here", null, Rate.Zero, Rate.Zero, LiveCost.Zero, TokenTotals.Zero, CostTally.Zero, 0, true),
                new HostStatus(Remote, "far", null, Rate.Zero, Rate.Zero, LiveCost.Zero, TokenTotals.Zero, CostTally.Zero, 0, false),
            ],
        };
        var data = Feed(hosts: new HashSet<string>(StringComparer.Ordinal) { Remote }).Update(offline, 0);
        Assert.False(data.Resting);
        Assert.Empty(data.Groups);

        var previewing = Feed();
        previewing.Previewing = true;
        Assert.Empty(previewing.Update(Snapshot(0, Latest), 0).Groups);
    }

    [Fact]
    public void AnyAgentRestoresTheRankingAtOnceWithoutEvents()
    {
        var feed = Feed();
        Assert.True(feed.Update(Snapshot(0, Latest), 0).Resting);

        // Between engine ticks too: the normal ranking is back on the snapshot that lists an agent.
        var back = feed.Update(Snapshot(0.1, Latest, Agent("new", 30), Agent("old", 0, phase: AgentPhase.Idle)), 0.1);
        Assert.False(back.Resting);
        Assert.Equal(["new", "old"], back.Groups.Select(g => g.Id));
        Assert.Empty(back.Events);

        var again = feed.Update(Snapshot(1, Latest), 1);
        Assert.True(again.Resting);
        Assert.Empty(again.Events);
        Assert.Equal(["r1", "r2", "x1", "r3", "r4"], again.Groups.Select(g => g.Id));

        var returned = feed.Update(Snapshot(2, Latest, Agent("b", 10), Agent("a", 50)), 2);
        Assert.Equal(["a", "b"], returned.Groups.Select(g => g.Id));
        Assert.Empty(returned.Events);
    }

    [Fact]
    public void TheHerosScoreIsTheHighestRestingScoreAmongTheRows()
    {
        var data = Feed().Update(Snapshot(0, Latest), 0);

        Assert.Equal(900, data.Score.Shown);
        Assert.True(data.Score.IsResting);
        Assert.Equal("r2", data.Score.Agent?.Id);
        Assert.Equal(IntelligenceSums.Zero, data.Intelligence);

        var unscored = Feed().Update(Snapshot(0, [Rest("x1", 30, SourceKind.Codex)]), 0);
        Assert.True(unscored.Resting);
        Assert.False(unscored.Score.HasScore);

        var tick = new BoardLiveFeed(new BoardDefinition("b"));
        tick.Configure(tick.Board, SpeedMetric.Output, 2000, 0);
        var gauge = tick.Update(Snapshot(0, Latest), 0, Texts()).Gauge;
        Assert.Equal("900", gauge.Score.Full);
    }

    [Fact]
    public void RestingRowsFitTheSizeWithoutTheMoreLineAndNeverExpand()
    {
        var feed = new BoardLiveFeed(new BoardDefinition("b") { Size = BoardSize.S });
        feed.Configure(feed.Board, SpeedMetric.Output, 2000, 0);

        var tick = feed.Update(Snapshot(0, Latest), 0, Texts(), expanded: "r1");

        Assert.True(tick.Resting);
        Assert.Null(tick.Expanded);
        Assert.All(tick.Entries, e => Assert.Equal(BoardEntryKind.Group, e.Kind));
        Assert.InRange(tick.Entries.Count, 1, BoardResting.Rows - 1);
        Assert.Equal(new[] { "r1", "r2", "x1", "r3", "r4" }.Take(tick.Entries.Count), tick.Entries.Select(e => e.Key));
        Assert.Equal(Enumerable.Range(1, tick.Entries.Count), tick.Entries.Select(e => e.Rank));
        Assert.Empty(tick.Events);
    }

    [Fact]
    public void TheLayoutDropsTheMoreLineForRestingRows()
    {
        var groups = BoardGrouping.Group(Latest.Take(BoardResting.Rows).ToArray(), SpeedMetric.Output);
        var metrics = BoardMetrics.For(BoardStyle.Glass, BoardSize.S);

        var ranked = BoardLayoutPlan.Arrange(groups, BoardSizes.Limits(BoardSize.S), metrics, SpeedMetric.Output);
        var resting = BoardLayoutPlan.Arrange(groups, BoardSizes.Limits(BoardSize.S), metrics, SpeedMetric.Output, resting: true);

        Assert.Contains(ranked, e => e.Kind == BoardEntryKind.MoreGroups);
        Assert.DoesNotContain(resting, e => e.Kind == BoardEntryKind.MoreGroups);
        Assert.True(resting.Count > ranked.Count(e => e.Kind == BoardEntryKind.Group));
    }

    [Fact]
    public void ARowWithoutAProjectIsNamedByItsSource()
    {
        var group = BoardGrouping.Group([Rest("x", 30, SourceKind.Codex) with { Project = string.Empty }], SpeedMetric.Output)[0];
        var row = new BoardEntry(BoardEntryKind.Group, "x", group, group.Root, 1, 0, 38);

        Assert.Equal(OrbNaming.SourceName(SourceKind.Codex, En), BoardTexts.RowName(group.Root, En));
        Assert.StartsWith(En.Format("a11y.board.row", 1, OrbNaming.SourceName(SourceKind.Codex, En), SpeedFormat.Speed(0)), BoardAccessibility.Row(row, En),
            StringComparison.Ordinal);
    }
}
