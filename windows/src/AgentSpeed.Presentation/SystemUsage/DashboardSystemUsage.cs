using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.SystemUsage;

/// <summary>A point of a System usage chart: the read's times and its percent (null breaks the line).</summary>
public readonly record struct SystemUsagePoint(long TimeMs, DateTimeOffset Clock, int? Percent);

/// <summary>One column of the dashboard's System usage section (DESIGN 15, Dashboard).</summary>
/// <param name="Text">The percent (<c>14%</c>) or <c>–</c> while unknown.</param>
/// <param name="Critical">From 90 %: the percent in the bar's red.</param>
/// <param name="Unknown">The tertiary <c>–</c>.</param>
/// <param name="Caption"><c>system.cpu.logical</c>, or <c>system.memory.amount</c> (<c>–</c> while unknown).</param>
/// <param name="CaptionHint">The caption's tooltip: <c>system.memory.amount.hint</c> for memory; none for CPU.</param>
/// <param name="Spoken">The column as one element: <c>a11y.system.cpu</c> / <c>a11y.system.memory</c>; unknown, its label and <c>system.unknown</c>.</param>
/// <param name="ChartSummary">The chart image's label with the window's peak and average.</param>
/// <param name="Points">The last minute, oldest first.</param>
public sealed record DashboardSystemColumn(
    string Label,
    string Text,
    bool Critical,
    bool Unknown,
    string Caption,
    string? CaptionHint,
    string Spoken,
    string ChartSummary,
    IReadOnlyList<SystemUsagePoint> Points);

/// <summary>The dashboard's System usage section (DESIGN 15, Dashboard): a CPU column and a memory column.</summary>
public static class DashboardSystemUsage
{
    public static DashboardSystemColumn Cpu(SystemUsageHistory history, int logicalProcessors, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(loc);
        var cpu = history.Latest?.Cpu;
        var points = new SystemUsagePoint[history.Samples.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var sample = history.Samples[i];
            points[i] = new SystemUsagePoint(sample.TimeMs, sample.Clock, sample.Cpu);
        }

        return new DashboardSystemColumn(
            loc["system.cpu"],
            SystemUsageText.Percent(cpu),
            SystemUsageMath.Critical(cpu),
            cpu is null,
            loc.Format("system.cpu.logical", logicalProcessors),
            null,
            cpu is null ? Unknown("system.cpu", loc) : loc.Format("a11y.system.cpu", SystemUsageText.Spoken(cpu, loc), logicalProcessors),
            ChartSummary("system.a11y.cpuChart", history.Summary(memory: false), loc),
            points);
    }

    public static DashboardSystemColumn Memory(SystemUsageHistory history, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(loc);
        var memory = history.Latest?.Memory;
        var points = new SystemUsagePoint[history.Samples.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var sample = history.Samples[i];
            points[i] = new SystemUsagePoint(sample.TimeMs, sample.Clock, sample.MemoryPercent);
        }

        var spoken = memory is { } m
            ? loc.Format("a11y.system.memory", SystemUsageText.Spoken(m.Percent, loc), SystemUsageText.Gigabytes(m.UsedBytes),
                SystemUsageText.Gigabytes(m.TotalBytes))
            : Unknown("system.memory", loc);
        return new DashboardSystemColumn(
            loc["system.memory"],
            SystemUsageText.Percent(memory?.Percent),
            SystemUsageMath.Critical(memory?.Percent),
            memory is null,
            memory is { } known ? SystemUsageText.Amount(known, loc) : SystemUsageText.Dash,
            loc["system.memory.amount.hint"],
            spoken,
            ChartSummary("system.a11y.memoryChart", history.Summary(memory: true), loc),
            points);
    }

    /// <summary>A column whose value is unknown reads its label and <c>system.unknown</c> (<c>記憶體 未知</c>).</summary>
    private static string Unknown(string label, Localizer loc) => loc[label] + " " + loc["system.unknown"];

    private static string ChartSummary(string key, SystemUsageSummary summary, Localizer loc) =>
        loc.Format(key, SystemUsageText.Spoken(summary.Peak, loc), SystemUsageText.Spoken(summary.Average, loc));
}

/// <summary>
/// The hovered second of the System usage charts (DESIGN 15, Dashboard): the pointer's place across a chart (0 at the left
/// edge, 1 at now) picks the read nearest that time, which both charts mark and each column reads.
/// </summary>
public static class SystemUsageHover
{
    /// <summary>The read nearest <paramref name="fraction"/> and its own place across the chart; null without reads.</summary>
    public static (SystemUsagePoint Point, double Fraction)? At(IReadOnlyList<SystemUsagePoint> points, double fraction)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
        {
            return null;
        }

        var newest = points[^1].TimeMs;
        var time = newest - (1 - Math.Clamp(fraction, 0, 1)) * SystemUsageHistory.WindowMs;
        var nearest = points[0];
        foreach (var point in points)
        {
            if (Math.Abs(point.TimeMs - time) < Math.Abs(nearest.TimeMs - time))
            {
                nearest = point;
            }
        }

        return (nearest, Place(nearest.TimeMs, newest));
    }

    /// <summary>A read's place across the chart: 1 for the newest, 0 for one a minute older (below 0 is off the left edge).</summary>
    public static double Place(long timeMs, long newestMs) => 1 - (newestMs - timeMs) / (double)SystemUsageHistory.WindowMs;

    /// <summary>The capsule's time, <c>HH:mm:ss</c> on the 24-hour clock in every language.</summary>
    public static string Time(SystemUsagePoint point) =>
        point.Clock.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}
