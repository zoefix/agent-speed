using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Tests.Share.ShareData;

namespace AgentSpeed.Presentation.Tests.Share;

public class SharePeriodTests
{
    [Fact]
    public void WeeksStartOnTheRegionsFirstWeekday()
    {
        var sunday = SharePeriods.Period(ShareKind.Week, 0, Today, DayOfWeek.Sunday, null);
        Assert.Equal((D("2026-12-13"), D("2026-12-19")), (sunday.Range.Start, sunday.Range.End));
        var monday = SharePeriods.Period(ShareKind.Week, -1, Today, DayOfWeek.Monday, null);
        Assert.Equal((D("2026-12-07"), D("2026-12-13")), (monday.Range.Start, monday.Range.End));
        Assert.Equal(6, sunday.Counted(Today)?.DayCount);
        Assert.True(sunday.IsCurrent);
        Assert.False(monday.IsCurrent);
    }

    [Fact]
    public void MonthsAndYearsStepAcrossYearEnds()
    {
        var month = SharePeriods.Period(ShareKind.Month, -12, Today, DayOfWeek.Sunday, null);
        Assert.Equal((D("2025-12-01"), D("2025-12-31")), (month.Range.Start, month.Range.End));
        var february = SharePeriods.Period(ShareKind.Month, -10, Today, DayOfWeek.Sunday, null);
        Assert.Equal(D("2026-02-28"), february.Range.End);
        var longAgo = SharePeriods.Period(ShareKind.Month, -24, Today, DayOfWeek.Sunday, null);
        Assert.Equal((D("2024-12-01"), D("2024-12-31")), (longAgo.Range.Start, longAgo.Range.End));
        var year = SharePeriods.Period(ShareKind.Year, -1, Today, DayOfWeek.Sunday, null);
        Assert.Equal((D("2025-01-01"), D("2025-12-31")), (year.Range.Start, year.Range.End));
        Assert.Equal(Today, SharePeriods.Period(ShareKind.Day, 3, Today, DayOfWeek.Sunday, null).Range.Start);
        Assert.Equal(0, SharePeriods.Period(ShareKind.Day, 3, Today, DayOfWeek.Sunday, null).Offset);
    }

    [Fact]
    public void APeriodCountsOnlyTheDaysUpToToday()
    {
        var month = SharePeriods.Period(ShareKind.Month, 0, Today, DayOfWeek.Sunday, null);
        Assert.Equal(new DayRange(D("2026-12-01"), Today), month.Counted(Today));
        Assert.Null(month.Counted(D("2026-11-30")));
        var last = SharePeriods.Period(ShareKind.Month, -1, Today, DayOfWeek.Sunday, null);
        Assert.Equal(30, last.Counted(Today)?.DayCount);
    }

    [Fact]
    public void CareerRunsFromTheFirstDayWithUsage()
    {
        var first = D("2025-06-01");
        var career = SharePeriods.Period(ShareKind.Career, -4, Today, DayOfWeek.Sunday, first);
        Assert.Equal((first, Today, 0), (career.Range.Start, career.Range.End, career.Offset));
        Assert.Equal(DayRange.Single(Today), SharePeriods.Period(ShareKind.Career, 0, Today, DayOfWeek.Sunday, null).Range);
        Assert.False(SharePeriods.HasEarlier(career, D("2020-01-01")));

        var week = SharePeriods.Period(ShareKind.Week, 0, Today, DayOfWeek.Sunday, D("2026-12-15"));
        Assert.False(SharePeriods.HasEarlier(week, D("2026-12-15")));
        Assert.True(SharePeriods.HasEarlier(week, D("2026-12-01")));
        Assert.False(SharePeriods.HasEarlier(week, null));
    }
}
