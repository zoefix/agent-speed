using AgentSpeed.Core;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Tests.Share.ShareData;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareCardTextTests
{
    private static readonly Localizer En = For(LanguageCodes.En);
    private static readonly Localizer ZhHant = For(LanguageCodes.ZhHant);
    private static readonly Rgba Others = Rgba.FromHex("#8A8F9E");

    private static readonly SourceKind[] Six =
        [SourceKind.Codex, SourceKind.ClaudeCode, SourceKind.Gemini, SourceKind.Kimi, SourceKind.DeepSeek, SourceKind.OpenCode];

    private static SharePeriod Period(ShareKind kind, int offset = 0, DateOnly? first = null) =>
        SharePeriods.Period(kind, offset, Today, DayOfWeek.Sunday, first);

    private static ShareCardContent Card(ShareReport report, Localizer loc, bool showsCost = true, ShareTitle? title = null) =>
        ShareCardText.Content(report, title, loc, new CostDisplay(loc), showsCost, Today);

    /// <summary>Six agents on today, the first with the most tokens; 1 USD each.</summary>
    private static ShareReport SixAgents(ShareKind kind = ShareKind.Week) => ShareReportBuilder.Build(
        Six.Select((s, i) => Usage("2026-12-18", s, input: 0, output: (6 - i) * 10_000, costUsd: 1)), Period(kind), null, Today, null);

    [Fact]
    public void RowsStopAtFourWithTheRestAsOthers()
    {
        var report = SixAgents();
        var card = Card(report, En);
        Assert.Equal(3, card.RowSets.Count);
        Assert.Same(card.RowSets[0], card.Rows);
        Assert.Equal([4, 3, 2], card.RowSets.Select(r => r.Count));
        Assert.Equal(
            [En["source.codex"], En["source.claudeCode"], En["source.gemini"], En.Format("share.card.others", 3)],
            card.RowSets[0].Select(r => r.Name));
        Assert.Equal([En["source.codex"], En["source.claudeCode"], En.Format("share.card.others", 4)], card.RowSets[1].Select(r => r.Name));
        Assert.Equal([En["source.codex"], En.Format("share.card.others", 5)], card.RowSets[2].Select(r => r.Name));

        var others = card.RowSets[0][^1];
        Assert.Equal(Others, others.Tint);
        Assert.Equal("60.0K", others.Value);
        Assert.Equal(60.0 / 210, others.Fraction, 9);
        Assert.Equal(new CostDisplay(En).AmountText(3_000_000), others.Detail);
        Assert.Equal(HeatPalette.SourceColor(SourceKind.Codex), card.Rows[0].Tint);
        Assert.Equal("60.0K", card.Rows[0].Value);
        Assert.Equal(new CostDisplay(En).AmountText(1_000_000), card.Rows[0].Detail);
    }

    [Fact]
    public void FewAgentsShowEveryRowInEverySet()
    {
        var report = ShareReportBuilder.Build(
            [Usage("2026-12-18", SourceKind.Codex, output: 1_000_000), Usage("2026-12-18", SourceKind.Gemini, output: 10)], Period(ShareKind.Day), null,
            Today, null);
        var card = Card(report, En);
        Assert.All(card.RowSets, rows => Assert.Equal(2, rows.Count));
        Assert.Equal(0.015, card.Rows[1].Fraction);
        Assert.Equal(1, card.Rows[0].Fraction, 4);
        Assert.Null(card.Rows[0].Detail);
        Assert.Null(card.Cost);
    }

    [Fact]
    public void AnAgentCardListsItsModelsByOutputInFadingTints()
    {
        var models = Enumerable.Range(1, 6).Select(i => ($"m{i}", (long)(i * 100), 0.1 * i)).ToArray();
        var report = ShareReportBuilder.Build([Usage("2026-12-18", SourceKind.Codex, output: 2100, costUsd: 2.1, models: models), Usage("2026-12-18", SourceKind.Gemini, output: 5)],
            Period(ShareKind.Career, 0, D("2026-12-01")), SourceKind.Codex, Today, null);
        var card = Card(report, En, title: new ShareTitle("T", "M"));
        Assert.Equal(["m6", "m5", "m4", En.Format("share.card.others", 3)], card.Rows.Select(r => r.Name));
        var tint = HeatPalette.SourceColor(SourceKind.Codex);
        Assert.Equal([1, 0.82, 0.64], card.Rows.Take(3).Select(r => Math.Round(r.Tint.A, 6)));
        Assert.All(card.Rows.Take(3), r => Assert.Equal(tint with { A = 1 }, r.Tint with { A = 1 }));
        Assert.Equal(Others, card.Rows[3].Tint);
        Assert.Equal([3, 2], card.RowSets.Skip(1).Select(r => r.Count));
        Assert.Equal(En["share.card.models"], card.RowsTitle);
        Assert.Equal(new ShareCardContent.ChampionBlock(En["share.card.champion.agent"], En["source.codex"], tint, new ShareTitle("T", "M")), card.Champion);

        var unnamed = ShareReportBuilder.Build([Usage("2026-12-18", SourceKind.Codex, output: 10, models: [("  ", 10, 0)])],
            Period(ShareKind.Career, 0, Today), SourceKind.Codex, Today, null);
        Assert.Equal(En["share.card.unknownModel"], Card(unnamed, En).Rows.Single().Name);
    }

    [Fact]
    public void HiddenCostRemovesEveryAmount()
    {
        var report = SixAgents();
        var shown = Card(report, En);
        Assert.Equal(En.Format("share.card.cost", new CostDisplay(En).AmountText(6_000_000)), shown.Cost);
        Assert.All(shown.RowSets.SelectMany(r => r), r => Assert.NotNull(r.Detail));

        var hidden = Card(report, En, showsCost: false);
        Assert.Null(hidden.Cost);
        Assert.All(hidden.RowSets.SelectMany(r => r), r => Assert.Null(r.Detail));
        Assert.NotEqual(shown, hidden);
        Assert.Equal(hidden, Card(report, En, showsCost: false));
    }

    [Fact]
    public void TheCardNamesTheChampionAndTheFigure()
    {
        var card = Card(SixAgents(), ZhHant);
        Assert.Equal(ZhHant["share.kind.week"], card.Kind);
        Assert.Equal(new ShareCompact("21.0", "萬"), card.Hero);
        Assert.Equal(ZhHant.Format("share.card.exact", "210,000"), card.Exact);
        Assert.Equal(ZhHant["share.card.champion.week"], card.Champion?.Eyebrow);
        Assert.Equal(ZhHant["source.codex"], card.Champion?.Name);
        Assert.Equal(HeatPalette.SourceColor(SourceKind.Codex), card.Tint);
        Assert.Equal(ZhHant["share.card.agents"], card.RowsTitle);
        Assert.Equal(ShareCardText.Address, card.Address);
        Assert.Equal(ZhHant["share.card.footer"], card.Footer);
        Assert.False(card.IsEmpty);

        var empty = Card(new ShareReport(Period(ShareKind.Month), null), En);
        Assert.True(empty.IsEmpty);
        Assert.Null(empty.Champion);
        Assert.Empty(empty.Rows);
        Assert.Equal(Rgba.FromHex("#8B93FF"), empty.Tint);
        Assert.Equal(En["share.empty"], empty.EmptyText);
    }

    [Fact]
    public void StatsFollowTheKind()
    {
        Assert.Equal(
            [(En["share.stat.requests"], "60"), (En["share.stat.output"], "210K"), (En["share.stat.speed"], "50 " + En["unit.tokS"])],
            Card(SixAgents(ShareKind.Day), En).Stats.Select(s => (s.Label, s.Value)));
        Assert.Equal(
            [(En["share.stat.requests"], "60"), (En["share.stat.activeDays"], "1/6"), (En["share.stat.speed"], "50 " + En["unit.tokS"])],
            Card(SixAgents(ShareKind.Week), En).Stats.Select(s => (s.Label, s.Value)));
        Assert.Equal("1/18", Card(SixAgents(ShareKind.Month), En).Stats[1].Value);
        Assert.Equal("1/352", Card(SixAgents(ShareKind.Year), En).Stats[1].Value);

        var career = ShareReportBuilder.Build([Usage("2026-12-18", SourceKind.Codex, output: 100) with { MeasuredMs = 0 }],
            Period(ShareKind.Career, 0, Today), null, Today, null);
        Assert.Equal([(En["share.stat.activeDays"], "1"), (En["share.stat.requests"], "10")], Card(career, En).Stats.Select(s => (s.Label, s.Value)));
    }

    [Fact]
    public void SpeedRoundsHalfAwayFromZero()
    {
        var report = new ShareReport(Period(ShareKind.Day), null) { Tokens = 1, Requests = 1, MeasuredOutput = 125, MeasuredMs = 10_000 };
        Assert.Equal("13 " + En["unit.tokS"], Card(report, En).Stats[^1].Value);
    }

    [Fact]
    public void RangesUseTheHistoryWindowsFormats()
    {
        var day = new ShareReport(Period(ShareKind.Day), null);
        var week = new ShareReport(Period(ShareKind.Week), null);
        var acrossYears = new ShareReport(SharePeriods.Period(ShareKind.Week, 0, D("2026-01-01"), DayOfWeek.Sunday, null), null);
        var month = new ShareReport(Period(ShareKind.Month), null);
        var year = new ShareReport(Period(ShareKind.Year, -1), null);
        var career = new ShareReport(Period(ShareKind.Career, 0, D("2025-06-01")), null) { FirstDay = D("2025-06-01") };

        Assert.Equal("2026/12/18 " + ZhHant.Culture.DateTimeFormat.GetAbbreviatedDayName(DayOfWeek.Friday), ShareCardText.RangeText(day, ZhHant, Today));
        Assert.Equal("Dec 18, 2026 Fri", ShareCardText.RangeText(day, En, Today));
        Assert.Equal("2026/12/13 – 12/19", ShareCardText.RangeText(week, ZhHant, Today));
        Assert.Equal("Dec 13, 2026 – Dec 19", ShareCardText.RangeText(week, En, Today));
        Assert.Equal("2025/12/28 – 2026/1/3", ShareCardText.RangeText(acrossYears, ZhHant, Today));
        Assert.Equal("2026年12月", ShareCardText.RangeText(month, ZhHant, Today));
        Assert.Equal("Dec 2026", ShareCardText.RangeText(month, En, Today));
        Assert.Equal("2025", ShareCardText.RangeText(year, ZhHant, Today));
        Assert.Equal(ZhHant.Format("share.card.since", "2025/6/1", "566"), ShareCardText.RangeText(career, ZhHant, Today));
        Assert.Equal(En.Format("share.card.since", "Jun 1, 2025", "566"), ShareCardText.RangeText(career, En, Today));
    }

    [Fact]
    public void ThePeriodLabelNamesTheLatestTwoPeriods()
    {
        foreach (var kind in new[] { ShareKind.Day, ShareKind.Week, ShareKind.Month, ShareKind.Year })
        {
            var key = ShareKinds.Key(kind);
            Assert.Equal(ZhHant[$"share.period.{key}.0"], ShareCardText.PeriodLabel(kind, 0, new ShareReport(Period(kind), null), ZhHant, Today));
            Assert.Equal(ZhHant[$"share.period.{key}.1"], ShareCardText.PeriodLabel(kind, -1, new ShareReport(Period(kind, -1), null), ZhHant, Today));
            var older = new ShareReport(Period(kind, -2), null);
            Assert.Equal(ShareCardText.RangeText(older, ZhHant, Today), ShareCardText.PeriodLabel(kind, -2, older, ZhHant, Today));
        }

        var career = new ShareReport(Period(ShareKind.Career, 0, D("2025-06-01")), null);
        Assert.Equal(ShareCardText.RangeText(career, En, Today), ShareCardText.PeriodLabel(ShareKind.Career, 0, career, En, Today));
        Assert.Equal(En["share.card.career"], ShareCardText.KindText(career, En));
    }
}
