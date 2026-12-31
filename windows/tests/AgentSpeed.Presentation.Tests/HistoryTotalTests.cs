using AgentSpeed.Core;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;
using static AgentSpeed.Presentation.Tests.TestSupport.HistoryData;

namespace AgentSpeed.Presentation.Tests;

/// <summary>
/// The daily total tokens of the Usage History window (DESIGN 4b, item 3): input with its cache reads and writes plus output.
/// </summary>
public class HistoryTotalTests
{
    private static readonly DateOnly Yesterday = D(2026, 10, 20);

    /// <summary>Codex writes the most, Claude Code reads the most, Gemini only reads.</summary>
    private static readonly DailyUsage[] Records =
    [
        Usage("2026-10-20", SourceKind.Codex, output: 9_000, input: 100_000, requests: 2,
            models: [new ModelUsage("gpt-a", 1, 6_000), new ModelUsage("gpt-b", 1, 3_000)]),
        Usage("2026-10-20", SourceKind.ClaudeCode, output: 4_000, input: 896_000, requests: 2),
        Usage("2026-10-20", SourceKind.Gemini, output: 0, input: 50_000, requests: 2),
        Usage("2026-10-21", SourceKind.Codex, output: 2_000, input: 30_000, requests: 2),
        Usage("2026-10-21", SourceKind.ClaudeCode, output: 500, input: 10_000, requests: 2),
    ];

    private static DaySummary Day => DayOf(HistoryAggregator.Daily(Records, null), Yesterday);

    // The metric.

    [Fact]
    public void TheChoicesComeInTheOrderOfTheSpec()
    {
        Assert.Equal([HistoryChartMetric.Output, HistoryChartMetric.Total, HistoryChartMetric.Cost, HistoryChartMetric.Traffic],
            Enum.GetValues<HistoryChartMetric>());
        Assert.Equal("history.chart.total", HistoryChartMetrics.TitleKey(HistoryChartMetric.Total));
        Assert.Equal("history.chart.total.hint", HistoryChartMetrics.NameKey(HistoryChartMetric.Total));
        Assert.Equal("history.chart.output", HistoryChartMetrics.NameKey(HistoryChartMetric.Output));
        Assert.Equal("每日總量", For(LanguageCodes.ZhHant)["history.chart.total"]);
        Assert.Equal("每日總 token（輸入含快取 + 輸出）", For(LanguageCodes.ZhHant)["history.chart.total.hint"]);
    }

    [Theory]
    [InlineData("Output", HistoryChartMetric.Output)]
    [InlineData("Total", HistoryChartMetric.Total)]
    [InlineData("Cost", HistoryChartMetric.Cost)]
    [InlineData("Traffic", HistoryChartMetric.Traffic)]
    [InlineData("Tokens", HistoryChartMetric.Output)]
    [InlineData("42", HistoryChartMetric.Output)]
    [InlineData("", HistoryChartMetric.Output)]
    [InlineData(null, HistoryChartMetric.Output)]
    public void AnUnknownNameIsTheOutput(string? name, HistoryChartMetric expected)
    {
        Assert.Equal(expected, HistoryChartMetrics.Parse(name));
    }

    // Days and bars.

    [Fact]
    public void ADaysTotalIsItsInputWithCacheAndItsOutput()
    {
        Assert.Equal((1_046_000L, 13_000L), (Day.Input, Day.Output));
        Assert.Equal(1_059_000, Day.Tokens);
        Assert.Equal(1_059_000, Day.Value(HistoryChartMetric.Total));
        Assert.Equal(900_000, Day.TokensOf(SourceKind.ClaudeCode));
        Assert.Equal(50_000, Day.TokensOf(SourceKind.Gemini));
        Assert.Equal(0, Day.TokensOf(SourceKind.Omp));
        Assert.Equal(Day.Tokens, Day.Sources.Sum(s => s.Tokens));
        // SHARE 2 counts the same tokens.
        Assert.Equal(Day.Tokens, Records.Where(r => r.Day == "2026-10-20").Sum(r => r.Totals.Total));
    }

    [Fact]
    public void BarsStackByTotalLargestAtTheBottomWithoutTheSpeedLine()
    {
        var days = HistoryAggregator.Daily(Records, null);
        Assert.Equal([SourceKind.Codex, SourceKind.ClaudeCode], HistoryChartMath.StackOrder(days));
        Assert.Equal([SourceKind.ClaudeCode, SourceKind.Codex, SourceKind.Gemini], HistoryChartMath.StackOrder(days, HistoryChartMetric.Total));

        var range = new DayRange(Yesterday, Today);
        var bars = HistoryBars.From(days, range, null, HistoryChartMetric.Total);
        Assert.Equal(HistoryChartMetric.Total, bars.Metric);
        Assert.Equal([900_000.0, 109_000, 50_000], bars.Values(0));
        Assert.Equal([10_500.0, 32_000, 0], bars.Values(1));
        Assert.Equal(1_059_000, bars.Max);
        Assert.False(bars.HasSpeed);
        Assert.All(bars.Speeds, s => Assert.Null(s));
        Assert.True(HistoryBars.From(days, range, null).HasSpeed);
    }

    [Fact]
    public void OneSourceIsOneBarOfItsTotal()
    {
        var range = new DayRange(Yesterday, Today);
        var bars = HistoryBars.From(HistoryAggregator.Daily(Records, SourceKind.Codex), range, SourceKind.Codex, HistoryChartMetric.Total);
        Assert.Equal([SourceKind.Codex], bars.Order);
        Assert.Equal([109_000.0], bars.Values(0));
        Assert.Equal([32_000.0], bars.Values(1));
    }

    [Theory]
    [InlineData(900_000_000L, new[] { "0", "250M", "500M", "750M", "1.00B" })]
    [InlineData(3_600_000_000L, new[] { "0", "1.00B", "2.00B", "3.00B", "4.00B" })]
    [InlineData(128_000_000_000L, new[] { "0", "50.0B", "100B", "150B" })]
    public void TheAxisReachesBillions(long total, string[] labels)
    {
        var ticks = HistoryChartMath.Ticks(total);
        Assert.Equal(labels, Enumerable.Range(0, ticks.Intervals + 1).Select(i => SpeedFormat.Tokens((long)Math.Round(ticks.Value(i)))));
    }

    // One day.

    [Fact]
    public void ADayBySourceIsSortedAndSizedByTheTotal()
    {
        var breakdown = DayBreakdown.For(Records, DayRange.Single(Yesterday), null, HistoryChartMetric.Total)!;
        Assert.Equal(HistoryChartMetric.Total, breakdown.Measure);
        Assert.Equal([SourceKind.ClaudeCode, SourceKind.Codex, SourceKind.Gemini], breakdown.Rows.Select(r => r.Source));
        Assert.Equal([900_000L, 109_000, 50_000], breakdown.Rows.Select(r => r.Tokens!.Value));
        Assert.Equal([4_000L, 9_000, 0], breakdown.Rows.Select(r => r.Output));
        Assert.Equal([1, 109 / 900.0, 50 / 900.0], breakdown.Rows.Select(r => r.Fraction));
        Assert.Equal([900 / 1_059.0, 109 / 1_059.0, 50 / 1_059.0], breakdown.Rows.Select(r => r.Share));
        Assert.Equal(13_000, breakdown.Output);

        Assert.Equal([SourceKind.Codex, SourceKind.ClaudeCode, SourceKind.Gemini], DayBreakdown.BySource(Records, Yesterday).Rows.Select(r => r.Source));
    }

    [Fact]
    public void EqualTotalsFallBackToTheOutput()
    {
        DailyUsage[] tied =
        [
            Usage("2026-10-20", SourceKind.Codex, output: 10, input: 990),
            Usage("2026-10-20", SourceKind.ClaudeCode, output: 100, input: 900),
        ];
        var rows = DayBreakdown.BySource(tied, Yesterday, HistoryChartMetric.Total).Rows;
        Assert.Equal([SourceKind.ClaudeCode, SourceKind.Codex], rows.Select(r => r.Source));
        Assert.Equal([0.5, 0.5], rows.Select(r => r.Share));
    }

    /// <summary>The history keeps no input per model (METRICS 8): their total is unknown, never made up.</summary>
    [Fact]
    public void ADayByModelKeepsTheOutput()
    {
        var day = DayRange.Single(Yesterday);
        var total = DayBreakdown.For(Records, day, SourceKind.Codex, HistoryChartMetric.Total)!;
        Assert.Equal((HistoryChartMetric.Total, HistoryChartMetric.Output), (total.Metric, total.Measure));
        Assert.Equal(DayBreakdown.For(Records, day, SourceKind.Codex)!.Rows, total.Rows);
        Assert.All(total.Rows, r => Assert.Null(r.Tokens));
    }

    [Fact]
    public void OnlySourcesMeasureTotalsAndTraffic()
    {
        var day = DayRange.Single(Yesterday);
        foreach (var metric in Enum.GetValues<HistoryChartMetric>())
        {
            Assert.Equal(metric, DayBreakdown.For(Records, day, null, metric)!.Measure);
            var models = metric == HistoryChartMetric.Cost ? HistoryChartMetric.Cost : HistoryChartMetric.Output;
            Assert.Equal(models, DayBreakdown.For(Records, day, SourceKind.Codex, metric)!.Measure);
        }
    }

    // Texts.

    [Fact]
    public void TheTooltipLeadsWithTheTotalThenItsTwoParts()
    {
        var loc = For(LanguageCodes.En);
        var order = HistoryChartMath.StackOrder([Day], HistoryChartMetric.Total);
        var content = HistoryTooltipText.Build(Day, order, allSources: true, HistoryChartMetric.Total, Today, Money(loc), loc);

        Assert.Equal(
            [
                ("Total", "1.06M", true),
                ("Claude Code", "900k", false),
                ("Codex", "109k", false),
                ("Gemini CLI", "50.0k", false),
                ("Input (incl. cache)", "1.05M", false),
                ("Output", "13.0k", false),
                ("Requests", "6", false),
            ],
            content.Rows.Take(7).Select(r => (r.Label, r.Value, r.Strong)));
        Assert.Contains(content.Rows, r => r.Label == "Cost");
        Assert.All(content.Models, m => Assert.Equal(string.Empty, m.Speed));
    }

    [Fact]
    public void ScreenReadersHearTheTotalFirst()
    {
        var loc = For(LanguageCodes.En);
        Assert.Contains(": Total: 1.06M, Input (incl. cache): 1.05M, Output: 13.0k, ", HistoryText.Accessible(Day, Today, loc, total: true),
            StringComparison.Ordinal);
        Assert.DoesNotContain("Total", HistoryText.Accessible(Day, Today, loc), StringComparison.Ordinal);

        var source = DayBreakdown.BySource(Records, Yesterday, HistoryChartMetric.Total).Rows[0];
        Assert.StartsWith("Claude Code: Total: 900,000, Input (incl. cache): 896,000, Output: 4,000, ",
            HistoryText.Accessible(source, loc, total: true), StringComparison.Ordinal);
        var model = DayBreakdown.ByModel(Records, Yesterday, SourceKind.Codex, HistoryChartMetric.Total).Rows[0];
        Assert.StartsWith("gpt-a: Output: 6,000, ", HistoryText.Accessible(model, loc, total: true), StringComparison.Ordinal);
    }
}
