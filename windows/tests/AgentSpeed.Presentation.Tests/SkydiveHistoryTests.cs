using AgentSpeed.Core;
using AgentSpeed.Core.Remote;
using AgentSpeed.Presentation.Boards.Live;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Presentation.Titles;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;

namespace AgentSpeed.Presentation.Tests;

public sealed class SkydiveHistoryTests
{
    private static readonly Localizer Loc = new(Localizer.LoadEmbeddedTable());
    private static readonly DateOnly Day = new(2026, 12, 19);
    private static readonly SkydiveDay Sample = new(Day, 36, 71, 118, 60, 7);

    [Fact]
    public void DashboardHistoryAndCsvIncludeTheSameAmountWithoutInventingTokenUsage()
    {
        var pricing = AppSettings.Default.SkydivePricing;
        var cost = new CostDisplay(Loc);
        var tokens = new TokenTotals(10, 12000, Output: 8000);
        var codex = new SourceStatus(SourceKind.Codex, true, "", true, 1, default, tokens, 0) { TodayCost = new(4250000) };
        var skydive = new SkydiveActivity(36, 0, false) { Today = Sample };
        var snapshot = SpeedSnapshot.Empty with { Sources = [codex], Skydive = skydive };
        var display = SkydiveUsage.IncludeToday(snapshot, pricing);
        Assert.Equal(6250000, TodayCostSummary.From(display, cost).Total.CostMicroUsd);
        Assert.Equal(tokens, display.Sources.Single().Today);
        Assert.Equal(4250000, snapshot.Sources.Single().TodayCost.CostMicroUsd);

        var original = new DailyUsage(HistoryRanges.FormatDay(Day), SourceKind.Codex, tokens, 0, 0, 0, 1, null, []) { Cost = codex.TodayCost };
        var projected = SkydiveUsage.IncludeHistory([original], [Sample with { Day = Day.AddDays(-1) }, Sample], pricing);
        var rows = HistoryAggregator.Daily(projected, SourceKind.Codex);
        Assert.Equal(2, rows.Count);
        Assert.Equal(2000000, rows[0].Cost.MicroUsd);
        Assert.Equal(0, rows[0].Requests);
        Assert.Equal(6250000, rows[1].Cost.MicroUsd);
        var total = HistoryAggregator.Totals(rows);
        Assert.Equal(8250000, total.Cost.MicroUsd);
        Assert.Equal(tokens.Requests, total.Requests);
        Assert.Equal(tokens.Output, total.Output);
        Assert.Contains("6.250000", HistoryCsv.Build(rows, SourceKind.Codex, new HistoryMoney(cost)));
        Assert.Equal(0, HistoryAggregator.Totals(HistoryAggregator.Daily(projected, null,
            excluded: SourceSet.Of(SourceKind.Codex))).Cost.MicroUsd);
    }

    [Fact]
    public void CostOnlyActivityReachesLocalTaskbarOrbBoardAndShareWithoutRemoteOrTokenUsage()
    {
        var settings = AppSettings.Default with { BarSecondary = true, CodexEnabled = false, SkydiveEnabled = true };
        var cost = new CostDisplay(Loc);
        var codex = SourceSet.Of(SourceKind.Codex);
        var other = SourceSet.Of(SourceKind.ClaudeCode);
        var local = RemoteHost.LocalId;
        var raw = SpeedSnapshot.Empty with
        {
            Sources = [new SourceStatus(SourceKind.Codex, false, "", false, 0, default, default, 0)],
            Hosts = [new HostStatus(local, "local", null, default, default, default, default, default, 0, true),
                new HostStatus("other", "other", null, default, default, default, default, default, 0, true)],
            HostSources = [new HostSourceStatus(new HostSource(local, SourceKind.Codex), false, false, 0, default, default,
                default, default, default, default, [], ExecutionModes.Empty)],
            Skydive = new SkydiveActivity(36, 0, false) { Today = Sample },
        };
        var display = SkydiveUsage.IncludeToday(raw, settings.SkydivePricing);
        Assert.Equal(2000000, display.TodayCost.CostMicroUsd);
        Assert.Equal(2000000, display.Hosts[0].TodayCost.CostMicroUsd);
        Assert.Equal(0, display.Hosts[1].TodayCost.CostMicroUsd);
        Assert.Equal(cost.Amount(2000000).Number, BarSecondary.From(settings, display, cost)!.Today.Number);
        var here = OrbSubset.Restricted(display, new HashSet<string> { local });
        var remote = OrbSubset.Restricted(display, new HashSet<string> { "other" });
        Assert.Null(remote.Skydive);
        var amount = OrbSubset.Cost(here, codex, codex);
        Assert.Equal(0, amount.TodayRequests);
        Assert.Equal(cost.AmountText(2000000), cost.Today(amount)!.Amount);
        Assert.Null(cost.Today(OrbSubset.Cost(here, codex, other)));
        var board = new BoardTexts(Loc, TitleTheme.Vehicles, cost);
        Assert.Equal(cost.AmountText(2000000), board.TodayCost(here, codex));
        Assert.Equal(cost.AmountText(0), board.TodayCost(remote, codex));
        Assert.Equal(cost.AmountText(0), board.TodayCost(here, other));

        var latest = SkydiveUsage.WithLive([Sample with { Commands = 32 }], Sample, Day);
        Assert.Equal(Sample, Assert.Single(latest));
        Assert.Equal(Sample, Assert.Single(SkydiveUsage.WithLive(latest, Sample with { ActiveSeconds = 1 }, Day)));
        var daily = SkydiveUsage.IncludeHistory([], latest, settings.SkydivePricing);
        var period = SharePeriods.Period(ShareKind.Day, 0, Day, DayOfWeek.Sunday, null);
        var report = ShareReportBuilder.Build(daily, period, SourceKind.Codex, Day, null);
        Assert.False(report.IsEmpty);
        Assert.Equal(2000000, report.CostMicroUsd);
        Assert.Equal(0, report.Tokens);
        Assert.Equal(0, report.Requests);
        Assert.Equal("openai", Assert.Single(report.Vendors).Vendor);
    }

    [Fact]
    public void SwitchingTimeScalePreservesCountsGapsAndExactChargesAcrossSortingAndExport()
    {
        var cost = new CostDisplay(Loc);
        var settings = AppSettings.Default;
        var first = new SkydiveDay(Day, 3, 2, 4, 1, 3);
        var last = first with { Commands = 1, PeakCommands = 1 };
        var day = new SkydiveDay(Day, 4, 4, 8, 2, 3)
        {
            Hours = new Dictionary<int, SkydiveDay> { [16] = new(Day, 4, 4, 8, 2, 3) },
            MinuteActivity = new Dictionary<int, SkydiveDay> { [961] = first, [963] = last },
        };
        var range = DayRange.Single(Day);
        var minutes = new SkydiveHistory([day], range, settings, Loc, cost, sort: SkydiveColumn.Commands);
        Assert.True(minutes.IsMinutes);
        Assert.Equal(5, minutes.Bars.Count);
        Assert.Equal(6, minutes.Cards.Count);
        Assert.Equal("16:01", minutes.Rows[0].Date);
        Assert.Contains("16:03", minutes.SlotTitle(3));
        Assert.Equal(3, minutes.Bars.Speed(1));
        Assert.Null(minutes.Bars.Speed(2));
        Assert.Equal(4, minutes.Bars.ValueOf(Day, SourceKind.Codex));
        Assert.Equal(3, minutes.Bars.CurrentIndex(Day, new TimeOnly(16, 3)));
        Assert.Equal(-1, minutes.Bars.CurrentIndex(Day, new TimeOnly(17, 3)));
        var hours = new SkydiveHistory([day], range, settings, Loc, cost, showMinutes: false);
        Assert.Equal(24, hours.Bars.Count);
        Assert.Equal(4, hours.Bars.Total(16));
        Assert.Equal(2, HistoryBars.Blend(minutes.Bars, hours.Bars, 0.5).Total(16));
        var price = new SkydiveHistory([day], range, settings, Loc, cost, SkydiveMetric.Cost);
        Assert.False(price.Bars.HasSpeed);
        Assert.Equal(0.066667, price.Bars.ValueOf(Day, SourceKind.Codex), 6);
        var csv = System.Text.Encoding.UTF8.GetString(price.Export().Bytes);
        Assert.Contains("date,local_minute,source", csv);
        var exported = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Sum(r => decimal.Parse(r.Split(',')[^1], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0.066667m, exported);
        var duration = new SkydiveHistory([day], range, settings, Loc, cost, SkydiveMetric.Activity);
        Assert.Equal(2, duration.Bars.ValueOf(Day, SourceKind.Codex));
        var noDetail = new SkydiveHistory([Sample], range, settings, Loc, cost);
        Assert.False(noDetail.CanChangeScale);
        Assert.Null(noDetail.Bars.TimeAxis);
        Assert.NotEmpty(noDetail.HourNote);
    }

    [Fact]
    public void SelectedDaysKeepTheirOwnUnitsAndFollowThePricingControls()
    {
        var days = new[] { Sample with { Day = Day.AddDays(-1) }, Sample };
        var page = new SkydiveHistory(days, DayRange.Single(Day), AppSettings.Default, Loc, new CostDisplay(Loc));
        Assert.Single(page.Rows);
        Assert.Equal("00:01:00", page.Rows[0].Duration);
        Assert.Equal("0.60", page.Rows[0].Average);
        Assert.Equal("1.40", page.Rows[0].Peak);
        Assert.Contains("50.0 credits", page.Rows[0].Estimate);
        var csv = System.Text.Encoding.UTF8.GetString(page.Export().Bytes);
        Assert.EndsWith(",50,50,2\r\n", csv);
        Assert.DoesNotContain("tokens", csv);
        var priced = AppSettings.Default with { SkydiveUsdPerThousand = 10, SkydiveFastest = true, CodexEnabled = false };
        var saved = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(priced));
        Assert.True(saved.ToMonitorConfiguration().SkydiveEnabled);
        var all = new SkydiveHistory(days, new DayRange(Day.AddDays(-2), Day), saved, Loc, new CostDisplay(Loc));
        Assert.Equal(3, all.Bars.Count);
        Assert.Equal(2, all.Rows.Count);
        Assert.Contains("1,000.0 credits", all.Summary);
        Assert.EndsWith(",500,500,5\r\n", System.Text.Encoding.UTF8.GetString(all.Export().Bytes));
    }
}
