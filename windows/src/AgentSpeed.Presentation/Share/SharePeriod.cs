using AgentSpeed.Presentation.History;

namespace AgentSpeed.Presentation.Share;

/// <summary>A period a card covers (SHARE 1). <c>Offset</c> 0 is the period holding today, -1 the one before it, and so on.</summary>
/// <param name="Range">The whole period; it may run past today while it is still going.</param>
public readonly record struct SharePeriod(ShareKind Kind, int Offset, DayRange Range)
{
    public bool IsCurrent => Offset == 0;

    /// <summary>The days that can hold usage: the range up to today; null for a period that starts after today.</summary>
    public DayRange? Counted(DateOnly today) =>
        Range.Start > today ? null : new DayRange(Range.Start, Range.End < today ? Range.End : today);
}

public static class SharePeriods
{
    /// <summary>
    /// The period of <paramref name="kind"/> that lies <paramref name="offset"/> periods (never after) from the one
    /// holding <paramref name="today"/>. Weeks start on <paramref name="firstDayOfWeek"/>; a career runs from the first
    /// day with usage to today.
    /// </summary>
    public static SharePeriod Period(ShareKind kind, int offset, DateOnly today, DayOfWeek firstDayOfWeek, DateOnly? firstDay)
    {
        offset = Math.Min(offset, 0);
        switch (kind)
        {
            case ShareKind.Day:
                return new SharePeriod(kind, offset, DayRange.Single(AddDays(today, offset)));
            case ShareKind.Week:
            {
                var back = ((int)today.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
                var start = AddDays(today, -back + 7L * offset);
                return new SharePeriod(kind, offset, new DayRange(start, AddDays(start, 6)));
            }

            case ShareKind.Month:
            {
                var total = today.Year * 12L + (today.Month - 1) + offset;
                var year = (int)Math.Floor(total / 12.0);
                var month = (int)(total - year * 12L) + 1;
                return IsValidYear(year)
                    ? new SharePeriod(kind, offset, new DayRange(new DateOnly(year, month, 1), new DateOnly(year, month, DateTime.DaysInMonth(year, month))))
                    : new SharePeriod(kind, offset, DayRange.Single(today));
            }

            case ShareKind.Year:
            {
                var year = today.Year + offset;
                return IsValidYear(year)
                    ? new SharePeriod(kind, offset, new DayRange(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31)))
                    : new SharePeriod(kind, offset, DayRange.Single(today));
            }

            default:
                return new SharePeriod(ShareKind.Career, 0, new DayRange(firstDay is { } first && first < today ? first : today, today));
        }
    }

    /// <summary>Whether a period before <paramref name="period"/> can still hold usage.</summary>
    public static bool HasEarlier(SharePeriod period, DateOnly? firstDay) =>
        period.Kind != ShareKind.Career && firstDay is { } first && period.Range.Start > first;

    private static bool IsValidYear(int year) => year is >= 1 and <= 9999;

    private static DateOnly AddDays(DateOnly day, long days) =>
        DateOnly.FromDayNumber((int)Math.Clamp(day.DayNumber + days, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber));
}
