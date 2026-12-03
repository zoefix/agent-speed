using System.Globalization;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Quota;

namespace AgentSpeed.Presentation.SystemUsage;

/// <summary>
/// METRICS 12.4: a percent is the integer and <c>%</c> (<c>14%</c>), unknown <c>–</c>; memory amounts are binary GB with one
/// decimal, an integer once the one-decimal value reaches 100, half-up, <c>.</c> in every language. Checked by the
/// <c>format</c> cases of <c>spec/fixtures/system-usage-cases.json</c>.
/// </summary>
public static class SystemUsageText
{
    public const string Dash = "–";

    private const decimal Gigabyte = 1024m * 1024m * 1024m;

    public static string Percent(int? percent) => percent is { } p ? QuotaText.Percent(p) : Dash;

    /// <summary>An amount in GB without the unit: <c>16.6</c>, <c>0.8</c>, <c>118</c>.</summary>
    public static string Gigabytes(ulong bytes)
    {
        var gigabytes = bytes / Gigabyte;
        var tenths = Math.Round(gigabytes, 1, MidpointRounding.AwayFromZero);
        return tenths >= 100
            ? Math.Round(gigabytes, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)
            : tenths.ToString("0.0", CultureInfo.InvariantCulture);
    }

    /// <summary><c>system.memory.amount</c>: <c>16.6 / 31.9 GB</c>, used then total.</summary>
    public static string Amount(SystemMemory memory, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(loc);
        return loc.Format("system.memory.amount", Gigabytes(memory.UsedBytes), Gigabytes(memory.TotalBytes));
    }

    /// <summary>A percent as words: <c>14%</c>, or <c>system.unknown</c>.</summary>
    public static string Spoken(int? percent, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(loc);
        return percent is { } p ? QuotaText.Percent(p) : loc["system.unknown"];
    }

    /// <summary><c>a11y.bar.system</c>: <c>CPU 使用率 14%，記憶體使用率 52%</c>.</summary>
    public static string Bar(int? cpu, int? memory, Localizer loc) =>
        loc.Format("a11y.bar.system", Spoken(cpu, loc), Spoken(memory, loc));
}
