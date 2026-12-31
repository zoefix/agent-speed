using AgentSpeed.Core;

namespace AgentSpeed.Presentation.History;

/// <summary>One source's tokens and cost on one day, for stacking the chart.</summary>
/// <param name="Cost">The source's cost as counted: an excluded subscription source adds nothing (METRICS 9.4).</param>
/// <param name="Input">Input with its cache reads and writes (METRICS 3.2).</param>
public readonly record struct SourceOutput(SourceKind Source, long Output, long Requests = 0, HistoryCost Cost = default, long Input = 0)
{
    /// <summary><c>total</c> of METRICS 3.2, as the share cards count tokens.</summary>
    public long Tokens => Input + Output;

    /// <summary>The source's part of a chart metric: tokens, or known micro-USD. Traffic is no part of the token days (0).</summary>
    public long Value(HistoryChartMetric metric) => metric switch
    {
        HistoryChartMetric.Total => Tokens,
        HistoryChartMetric.Cost => Cost.MicroUsd,
        HistoryChartMetric.Traffic => 0,
        _ => Output,
    };
}

/// <summary>
/// One calendar day of usage for the selected source, or summed over every source (METRICS 8). Speeds are always
/// Σ measured output ÷ Σ measured time, never an average of averages.
/// </summary>
/// <param name="Peak">Highest stored live peak of the day; only days observed live have one.</param>
/// <param name="Models">Every model of the day, most output first.</param>
/// <param name="Sources">Tokens and cost per source (those with tokens, requests or cost only), in source order, for stacking.</param>
public sealed record DaySummary(
    DateOnly Day,
    long Requests,
    long Input,
    long CachedInput,
    long CacheWriteInput,
    long Output,
    long Reasoning,
    long MeasuredOutput,
    long MeasuredMs,
    long Unfinalized,
    int Agents,
    double? Peak,
    IReadOnlyList<ModelUsage> Models,
    IReadOnlyList<SourceOutput> Sources)
{
    public IReadOnlyList<ExecutionModeUsage> Modes { get; init; } = [];

    /// <summary>The day's cost over the counted sources (DESIGN 9: subscriptions left out unless included).</summary>
    public HistoryCost Cost { get; init; }

    /// <summary>Every source's cost, for the CSV (subscription exclusion does not apply there); null without cost data.</summary>
    public CostTally? TotalCost { get; init; }

    /// <summary>The price table version bound to the day (METRICS 9.7); null without cost data.</summary>
    public int? PriceVersion { get; init; }

    /// <summary>Per model (by name) over the counted sources.</summary>
    public IReadOnlyDictionary<string, ModelCost> ModelCosts { get; init; } = EmptyModelCosts;

    /// <summary>The day's observed traffic (METRICS 10.9); null before measuring began.</summary>
    public DayTraffic? Traffic { get; init; }

    private static IReadOnlyDictionary<string, ModelCost> EmptyModelCosts { get; } = new Dictionary<string, ModelCost>(StringComparer.Ordinal);

    /// <summary>The day has token usage or measured spending; a day listed only for its traffic has none.</summary>
    public bool HasUsage => Requests > 0 || Output > 0 || Input > 0 || TotalCost?.CostMicroUsd > 0;

    /// <summary><c>total</c> of METRICS 3.2 over the day: input (incl. cache) and output.</summary>
    public long Tokens => Input + Output;

    /// <summary>A day with agent traffic but no token usage (DESIGN 10): listed, every token figure 0.</summary>
    public static DaySummary TrafficOnly(DateOnly day) => new(day, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, [], []);

    /// <summary>Output tok/s over the day's measured responses.</summary>
    public double? AverageSpeed => MeasuredMs > 0 ? MeasuredOutput / (MeasuredMs / 1000.0) : null;

    /// <summary>Share of input served from the cache (cachedInput ÷ input).</summary>
    public double? CacheHitRatio => Input > 0 ? Math.Clamp((double)CachedInput / Input, 0, 1) : null;

    public long OutputOf(SourceKind source) => ValueOf(source, HistoryChartMetric.Output);

    public long TokensOf(SourceKind source) => ValueOf(source, HistoryChartMetric.Total);

    /// <summary>The counted, known cost of <paramref name="source"/> (0 when excluded or unpriced).</summary>
    public long CostMicroUsdOf(SourceKind source) => ValueOf(source, HistoryChartMetric.Cost);

    /// <summary>The part <paramref name="source"/> has in the day's value of a chart metric (0 without one).</summary>
    public long ValueOf(SourceKind source, HistoryChartMetric metric)
    {
        foreach (var entry in Sources)
        {
            if (entry.Source == source)
            {
                return entry.Value(metric);
            }
        }

        return 0;
    }

    /// <summary>The day's value of a chart metric: output or total tokens, known micro-USD, or bytes.</summary>
    public double Value(HistoryChartMetric metric) => metric switch
    {
        HistoryChartMetric.Total => Tokens,
        HistoryChartMetric.Cost => Cost.MicroUsd,
        HistoryChartMetric.Traffic => Traffic?.Shown.Sum ?? 0,
        _ => Output,
    };

    /// <summary>A model's cost as counted; null for a model the day does not have.</summary>
    public ModelCost? CostOf(string model) => ModelCosts.TryGetValue(model, out var cost) ? cost : null;
}

/// <summary>Totals of a range of <see cref="DaySummary"/> rows.</summary>
public sealed record HistoryTotals(
    long Requests,
    long Input,
    long CachedInput,
    long Output,
    long MeasuredOutput,
    long MeasuredMs,
    int ActiveDays,
    DaySummary? BusiestDay)
{
    public static HistoryTotals Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, null);

    /// <summary>Σ of the days' costs (METRICS 9.8: a range total is the sum of its days).</summary>
    public HistoryCost Cost { get; init; }

    /// <summary>Days that have cost data (<c>history.summary.costPerDay</c> divides by them).</summary>
    public int CostDays { get; init; }

    /// <summary>Σ measured output ÷ Σ measured time over the whole range.</summary>
    public double? AverageSpeed => MeasuredMs > 0 ? MeasuredOutput / (MeasuredMs / 1000.0) : null;

    public bool HasData => ActiveDays > 0;
}
