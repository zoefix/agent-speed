using AgentSpeed.Core;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Tests.Share.ShareData;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareReportTests
{
    private static readonly DailyUsage[] WeekDays =
    [
        Usage("2026-12-17", SourceKind.ClaudeCode, input: 9_000_000, output: 100_000, costUsd: 4),
        Usage("2026-12-17", SourceKind.Codex, input: 100_000, output: 200_000, costUsd: 6),
        Usage("2026-12-18", SourceKind.Codex, output: 50_000, costUsd: 1),
        Usage("2026-12-01", SourceKind.Gemini, output: 999_999_999, costUsd: 999), // outside the week
    ];

    private static SharePeriod Week => SharePeriods.Period(ShareKind.Week, 0, Today, DayOfWeek.Sunday, null);

    [Fact]
    public void ChampionIsTheAgentWithTheHighestCostThenTokens()
    {
        var report = ShareReportBuilder.Build(WeekDays, Week, null, Today, null);
        Assert.Equal(9_100_000 + 300_000 + 50_000, report.Tokens);
        Assert.Equal([SourceKind.ClaudeCode, SourceKind.Codex], report.Agents.Select(a => a.Source));
        Assert.Equal(SourceKind.Codex, report.Champion);
        Assert.Equal(2, report.ActiveDays);
        Assert.Equal(2, report.Agents.Single(a => a.Source == SourceKind.Codex).ActiveDays);
        Assert.Equal((D("2026-12-17"), D("2026-12-18")), (report.FirstDay, report.LastDay));
        Assert.Equal(11_000_000, report.CostMicroUsd);
        Assert.Equal(50, report.AverageSpeed!.Value, 6);

        var free = WeekDays.Select(d => d with { Cost = new CostTally() }).ToArray();
        Assert.Equal(SourceKind.ClaudeCode, ShareReportBuilder.Build(free, Week, null, Today, null).Champion);
    }

    [Fact]
    public void EqualAgentsFallToTheStoredSourceName()
    {
        var days = new[] { Usage("2026-12-18", SourceKind.Codex, output: 100, costUsd: 1), Usage("2026-12-18", SourceKind.ClaudeCode, output: 100, costUsd: 1) };
        var report = ShareReportBuilder.Build(days, Week, null, Today, null);
        Assert.Equal([SourceKind.ClaudeCode, SourceKind.Codex], report.Agents.Select(a => a.Source));
        Assert.Equal(SourceKind.ClaudeCode, report.Champion);
    }

    [Fact]
    public void VendorsRankByModelCost()
    {
        var days = new[]
        {
            Usage("2026-12-18", SourceKind.OpenCode, output: 500, costUsd: 3, models: [("kimi-k3", 400, 1), ("deepseek-v4", 100, 2)]),
            Usage("2026-12-18", SourceKind.Codex, output: 500, costUsd: 0.5, models: [(" gpt-6.1-sol ", 500, 0.5)]),
        };
        var period = SharePeriods.Period(ShareKind.Day, 0, Today, DayOfWeek.Sunday, null);
        var report = ShareReportBuilder.Build(days, period, null, Today, null);
        Assert.Equal(["deepseek-v4", "kimi-k3", "gpt-6.1-sol"], report.Models.Select(m => m.Model));
        // Without a price table a model's vendor is its source's (CHARACTERS 7).
        Assert.Equal("openai", report.Vendors.First().Vendor);
        Assert.Equal(new ShareVendorUsage("openai", 500_000, 500), report.Vendors.Single());

        var agent = ShareReportBuilder.Build(days, period, SourceKind.OpenCode, Today, null);
        Assert.Equal(SourceKind.OpenCode, agent.Champion);
        Assert.Single(agent.Agents);
        Assert.Equal(["deepseek-v4", "kimi-k3"], agent.Models.Select(m => m.Model));
    }

    [Fact]
    public void AnEmptyPeriodHasNoChampion()
    {
        var period = SharePeriods.Period(ShareKind.Month, -1, Today, DayOfWeek.Sunday, null);
        var report = ShareReportBuilder.Build([Usage("2026-12-18", SourceKind.Codex, output: 5, costUsd: 1)], period, null, Today, null);
        Assert.True(report.IsEmpty);
        Assert.Null(report.Champion);
        Assert.Null(report.AverageSpeed);

        var agent = ShareReportBuilder.Build([], SharePeriods.Period(ShareKind.Career, 0, Today, DayOfWeek.Sunday, null), SourceKind.Codex, Today, null);
        Assert.Null(agent.Champion);
    }

    [Fact]
    public void ReportsCompareByValue()
    {
        var a = ShareReportBuilder.Build(WeekDays, Week, null, Today, null);
        var b = ShareReportBuilder.Build(WeekDays.Reverse().ToArray(), Week, null, Today, null);
        Assert.Equal(a, b);
        Assert.NotEqual(a, ShareReportBuilder.Build(WeekDays.Take(2), Week, null, Today, null));
    }

    [Fact]
    public void SumsStickAtTheBounds()
    {
        var days = new[] { Usage("2026-12-17", SourceKind.Codex, output: long.MaxValue - 1), Usage("2026-12-18", SourceKind.Codex, output: 10) };
        var report = ShareReportBuilder.Build(days, Week, null, Today, null);
        Assert.Equal(long.MaxValue, report.Output);
        Assert.Equal(long.MaxValue, report.Tokens);
    }

    [Fact]
    public void TheFirstDayIsTheEarliestWithUsage()
    {
        Assert.Equal(D("2026-12-01"), ShareReportBuilder.FirstDay(WeekDays));
        Assert.Equal(D("2026-12-17"), ShareReportBuilder.FirstDay(WeekDays, SourceKind.ClaudeCode));
        Assert.Null(ShareReportBuilder.FirstDay(WeekDays, SourceKind.Kimi));
        Assert.Null(ShareReportBuilder.FirstDay([Usage("2026-01-01", SourceKind.Codex) with { Totals = default }]));
    }
}
