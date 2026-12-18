using System.Globalization;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Share;

/// <summary>
/// Card numbers (SHARE 5): a big figure read at a glance in the reader's own units (萬/億 in Chinese and Japanese,
/// K/M/B in English), with three significant digits, and the exact count with grouping beside it.
/// </summary>
public static class ShareNumbers
{
    private static readonly (double Size, string Unit)[] ZhHantSteps = [(1e12, "兆"), (1e8, "億"), (1e4, "萬")];
    private static readonly (double Size, string Unit)[] ZhHansSteps = [(1e12, "万亿"), (1e8, "亿"), (1e4, "万")];
    private static readonly (double Size, string Unit)[] JaSteps = [(1e12, "兆"), (1e8, "億"), (1e4, "万")];
    private static readonly (double Size, string Unit)[] EnSteps = [(1e12, "T"), (1e9, "B"), (1e6, "M"), (1e3, "K")];

    /// <summary><c>6.82</c> + <c>億</c>, <c>1.28</c> + <c>B</c>; below the first step the grouped integer and no unit.</summary>
    public static ShareCompact Compact(long value, string languageCode)
    {
        value = Math.Max(value, 0);
        var steps = languageCode switch
        {
            LanguageCodes.ZhHant => ZhHantSteps,
            LanguageCodes.ZhHans => ZhHansSteps,
            LanguageCodes.Ja => JaSteps,
            _ => EnSteps,
        };
        var raw = (double)value;
        for (var index = 0; index < steps.Length; index++)
        {
            var (size, unit) = steps[index];
            var shown = Significant(raw / size);
            if (shown.Value < 1)
            {
                continue;
            }

            // 9,999.5 萬 rounds into the next unit up.
            if (index > 0 && shown.Value >= steps[index - 1].Size / size)
            {
                return new ShareCompact(Significant(raw / steps[index - 1].Size).Text, steps[index - 1].Unit);
            }

            return new ShareCompact(shown.Text, unit);
        }

        return new ShareCompact(Grouped(value), string.Empty);
    }

    /// <summary><c>1,284,503,221</c></summary>
    public static string Grouped(long value) => value.ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>Three significant digits, at least the integer part (<c>12.8</c>, <c>128</c>, <c>1,284</c>).</summary>
    private static (double Value, string Text) Significant(double value)
    {
        var digits = value < 10 ? 2 : value < 100 ? 1 : 0;
        var scale = Math.Pow(10, digits);
        var rounded = Math.Round(value * scale, MidpointRounding.AwayFromZero) / scale;
        if (digits == 0)
        {
            return (rounded, Grouped((long)rounded));
        }

        // A value that rounds up to the next decade keeps three digits (9.996 → 10.0).
        if ((rounded >= 10 && digits == 2) || (rounded >= 100 && digits == 1))
        {
            return Significant(rounded);
        }

        return (rounded, rounded.ToString(digits == 2 ? "0.00" : "0.0", CultureInfo.InvariantCulture));
    }
}
