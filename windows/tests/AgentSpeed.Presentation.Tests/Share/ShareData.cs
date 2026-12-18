using AgentSpeed.Core;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Tests.Share;

/// <summary>Usage rows shaped like the macOS share card tests'.</summary>
internal static class ShareData
{
    /// <summary>A Friday.</summary>
    public static readonly DateOnly Today = new(2026, 12, 18);

    private static readonly StringTable Table = Localizer.LoadEmbeddedTable();

    public static Localizer For(string language) => new(Table, language);

    public static DateOnly D(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>10 requests; every response measured at 50 tok/s; models with 5 requests each.</summary>
    public static DailyUsage Usage(string day, SourceKind source, long input = 0, long output = 0, double costUsd = 0,
        params (string Model, long Output, double CostUsd)[] models) =>
        new(day, source, new TokenTotals(10, input, 0, 0, output, 0), output, output / 50 * 1000, 0, 1, null,
            models.Select(m => new ModelUsage(m.Model, 5, m.Output) { Cost = new CostTally((long)(m.CostUsd * 1e6)) }).ToArray())
        {
            Cost = new CostTally((long)(costUsd * 1_000_000)),
        };
}
