using System.Collections.ObjectModel;
using AgentSpeed.Core.History;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Remote;
using AgentSpeed.Core.Unpriced;

namespace AgentSpeed.Core;

/// <summary>One model's share of a source's day (METRICS 8).</summary>
/// <param name="MeasuredOutput">Output of the model's measured responses.</param>
/// <param name="MeasuredMs">Widened duration of the model's measured responses (METRICS 3.3).</param>
public sealed record ModelUsage(string Model, long Requests, long Output, long MeasuredOutput = 0, long MeasuredMs = 0)
{
    /// <summary>The model's cost on that day (METRICS 9.7); null when it was stored before costs existed.</summary>
    public CostTally? Cost { get; init; }

    /// <summary>Output tok/s over the model's measured responses; null when none was measured.</summary>
    public double? AverageSpeed => MeasuredMs > 0 ? MeasuredOutput / (MeasuredMs / 1000.0) : null;
}

/// <summary>One source's aggregates for one local calendar day (METRICS 8) on one host (REMOTE 8.3).</summary>
/// <param name="Day">Local calendar date, <c>YYYY-MM-DD</c>.</param>
/// <param name="Peak">Only for days observed live.</param>
public sealed record DailyUsage(
    string Day,
    SourceKind Source,
    TokenTotals Totals,
    long MeasuredOutput,
    long MeasuredMs,
    long Unfinalized,
    int Agents,
    double? Peak,
    IReadOnlyList<ModelUsage> Models)
{
    public IReadOnlyList<ExecutionModeUsage> Modes { get; init; } = [];

    /// <summary>API-equivalent cost (METRICS 9.7); null when the day's logs were gone before costs existed.</summary>
    public CostTally? Cost { get; init; }

    /// <summary>The price table version bound to the day; null without cost data.</summary>
    public int? PriceVersion { get; init; }

    /// <summary>The day's unpriced facts after <i>Reading</i> (METRICS 9.10), in the fact order.</summary>
    public UnpricedReading Unpriced { get; init; } = UnpricedReading.None;

    /// <summary><see cref="RemoteHost.LocalId"/> or the id of the remote host whose relay reported the row (REMOTE 2.2).</summary>
    public string Host { get; init; } = RemoteHost.LocalId;

    /// <summary>Analysed on this computer.</summary>
    public bool IsLocal => Host == RemoteHost.LocalId;

    /// <summary><c>day/source</c>, with <c>/host</c> for a remote host's row: unique among the published days.</summary>
    public string Id => IsLocal ? $"{Day}/{SourceNames.Of(Source)}" : $"{Day}/{SourceNames.Of(Source)}/{Host}";

    /// <summary>Output tok/s over the day's measured responses.</summary>
    public double? AverageSpeed => MeasuredMs > 0 ? MeasuredOutput / (MeasuredMs / 1000.0) : null;
}

public enum HistoryStateKind
{
    NotLoaded,
    Analyzing,
    Ready,
    Failed,
}

public readonly record struct HistoryState(
    HistoryStateKind Kind,
    double Progress = 0,
    int FilesDone = 0,
    int FilesTotal = 0,
    DateTimeOffset? UpdatedAt = null,
    string? Error = null)
{
    public static HistoryState NotLoaded => new(HistoryStateKind.NotLoaded);

    public static HistoryState Analyzing(double progress, int filesDone, int filesTotal) =>
        new(HistoryStateKind.Analyzing, progress, filesDone, filesTotal);

    public static HistoryState Ready(DateTimeOffset updatedAt) => new(HistoryStateKind.Ready, 1, UpdatedAt: updatedAt);

    public static HistoryState Failed(string error) => new(HistoryStateKind.Failed, Error: error);
}

/// <summary>
/// Hub the history window reads from; the history service and previews publish here. Notifications are raised on the
/// synchronization context captured at construction (the UI thread).
/// </summary>
public sealed class HistoryHub
{
    private readonly SynchronizationContext? _context;

    public HistoryHub(SynchronizationContext? context = null)
    {
        _context = context ?? SynchronizationContext.Current;
    }

    public HistoryState State { get; private set; } = HistoryState.NotLoaded;

    /// <summary>Every stored day of every source and host, sorted by day, source, then host (this computer first).</summary>
    public IReadOnlyList<DailyUsage> Days { get; private set; } = [];

    public IReadOnlyList<SkydiveDay> SkydiveDays { get; private set; } = [];

    /// <summary>
    /// The stored performance records of the enabled sources (METRICS 6.11), by day, source and model; with remote rows,
    /// every host's records pooled per day, source and model (REMOTE 8.3).
    /// </summary>
    public IReadOnlyList<PerfRecord> PerfRecords { get; private set; } = [];

    /// <summary>The last name of every remote host with stored history, by id (REMOTE 8.3); hosts removed from the settings keep theirs.</summary>
    public IReadOnlyDictionary<string, string> HostNames { get; private set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Remote hosts whose last history batch exceeded the bounds and was discarded (<c>historyTooLarge</c>, REMOTE 8.3),
    /// until a sync of theirs succeeds.
    /// </summary>
    public IReadOnlySet<string> RemoteTooLarge { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public Action? RefreshHandler { get; set; }

    public Action? ClearHandler { get; set; }

    /// <param name="hostNames">The remote hosts' names when they come with the days (<see cref="HostNames"/>).</param>
    public void Publish(HistoryState state, IReadOnlyList<DailyUsage>? days = null, IReadOnlyDictionary<string, string>? hostNames = null) =>
        Post(() =>
        {
            State = state;
            if (days is not null)
            {
                Days = days;
            }

            SetHostNames(hostNames);
            Changed?.Invoke(this, EventArgs.Empty);
        });

    /// <summary>The days together with the performance records (METRICS 6.11).</summary>
    public void Publish(HistoryState state, IReadOnlyList<DailyUsage> days, IReadOnlyList<PerfRecord> perfRecords,
        IReadOnlyDictionary<string, string>? hostNames = null, IReadOnlyList<SkydiveDay>? skydiveDays = null)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(perfRecords);
        Post(() =>
        {
            State = state;
            Days = days;
            PerfRecords = perfRecords;
            SkydiveDays = skydiveDays ?? [];
            SetHostNames(hostNames);
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>The hosts that show <c>historyTooLarge</c> (REMOTE 8.3); <see cref="Changed"/> is raised only when they change.</summary>
    public void PublishRemoteTooLarge(IReadOnlySet<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        Post(() =>
        {
            if (RemoteTooLarge.SetEquals(hosts))
            {
                return;
            }

            RemoteTooLarge = hosts;
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// The 性能表現 rows of [<paramref name="first"/>, <paramref name="last"/>] (METRICS 6.11 <i>History window</i>): per
    /// source and model the pooled values and the daily trend.
    /// </summary>
    /// <param name="source">Only this source's records; every source when null.</param>
    public IReadOnlyList<PerfRangeRow> PerfRange(string first, string last, SourceKind? source = null) =>
        PerfHistory.RangeOf(PerfRecords, first, last, source);

    public void Refresh() => RefreshHandler?.Invoke();

    public void Clear() => ClearHandler?.Invoke();

    private void SetHostNames(IReadOnlyDictionary<string, string>? names)
    {
        if (names is not null && (names.Count != HostNames.Count
            || names.Any(n => !HostNames.TryGetValue(n.Key, out var known) || known != n.Value)))
        {
            HostNames = names;
        }
    }

    private void Post(Action action)
    {
        if (_context is null || SynchronizationContext.Current == _context)
        {
            action();
        }
        else
        {
            _context.Post(static state => ((Action)state!)(), action);
        }
    }
}

public static class PreviewHistory
{
    /// <summary>Plausible history for previews and UI development.</summary>
    public static IReadOnlyList<DailyUsage> Days(DateTime? end = null, int count = 120)
    {
        var last = (end ?? DateTime.Now).Date;
        var random = new Random(42);
        // Source, base output, speed, models, and how many recent days it has data for (null: every day).
        (SourceKind Source, double Base, double Speed, string[] Models, int? RecentDays)[] profiles =
        [
            (SourceKind.Codex, 180_000, 42, ["gpt-6.1-sol", "gpt-6.1-sol-mini"], null),
            (SourceKind.ClaudeCode, 140_000, 70, ["claude-opus-5-5", "claude-sonnet-5-5"], null),
            (SourceKind.ClaudeDesktop, 260_000, 88, ["claude-opus-5-5"], null),
            (SourceKind.DeepSeek, 90_000, 150, ["deepseek-flash", "deepseek-pro"], null),
            (SourceKind.OpenCode, 60_000, 75, ["claude-opus-5-5"], 20),
            (SourceKind.Gemini, 40_000, 120, ["gemini-3-pro"], 0),
            (SourceKind.Omp, 70_000, 95, ["claude-opus-5-5", "gpt-5.5"], 45),
            (SourceKind.Antigravity, 50_000, 135, ["gemini-3.1-pro", "gemini-3.1-flash"], 30),
            (SourceKind.WorkBuddy, 45_000, 85, ["glm-5.3", "deepseek-v4-pro"], 14),
            (SourceKind.WorkBuddyAi, 30_000, 110, ["gpt-5.5", "hy4-preview"], 10),
        ];
        var result = new List<DailyUsage>();
        for (var offset = count - 1; offset >= 0; offset--)
        {
            var date = last.AddDays(-offset);
            var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            foreach (var (source, baseOutput, speed, models, recentDays) in profiles)
            {
                if (recentDays is { } days && offset > days)
                {
                    continue;
                }

                if (random.NextDouble() < (weekend ? 0.45 : 0.12))
                {
                    continue;
                }

                var trend = 0.6 + 0.8 * (count - offset) / count;
                var output = (long)(baseOutput * trend * (0.4 + random.NextDouble() * 1.2));
                var requests = Math.Max(1, output / (long)(300 + random.NextDouble() * 500));
                var input = output * (long)(60 + random.NextDouble() * 90);
                var daySpeed = speed * (0.75 + random.NextDouble() * 0.5);
                var split = 0.55 + random.NextDouble() * 0.4;
                var measuredMs = (long)(output / daySpeed * 1000);
                // The first model takes a little more than its share of the time, so per-model speeds differ in previews.
                var firstOutput = (long)(output * split);
                var firstMs = (long)(measuredMs * Math.Min(0.98, split * 1.04));
                IReadOnlyList<ModelUsage> usage = models.Length == 1
                    ? [new ModelUsage(models[0], requests, output, output, measuredMs)]
                    : [
                        new ModelUsage(models[0], (long)(requests * split), firstOutput, firstOutput, firstMs),
                        new ModelUsage(models[1], requests - (long)(requests * split), output - firstOutput, output - firstOutput,
                            measuredMs - firstMs),
                    ];
                var totals = new TokenTotals(requests, input, (long)(input * 0.9), input / 40, output, output / 3);
                usage = [.. usage.Select(m => m with { Cost = PreviewCost(m, totals) })];
                var dayCost = usage.Aggregate(CostTally.Zero, (sum, m) => sum + m.Cost!.Value);
                var withoutCost = offset > count * 3 / 4 && (offset * 7 + (int)source) % 4 == 0;
                result.Add(new DailyUsage(
                    date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    source,
                    totals,
                    output,
                    measuredMs,
                    0,
                    1 + (int)(random.NextDouble() * 6),
                    offset < 30 ? daySpeed * (2 + random.NextDouble() * 3) : null,
                    usage)
                {
                    // A quarter of the oldest days predate costs, as after an upgrade whose logs are gone.
                    Cost = withoutCost ? null : dayCost,
                    PriceVersion = Pricing.PriceBook.Bundled.Version,
                    Unpriced = withoutCost
                        ? new UnpricedReading(requests, 0, [])
                        : new UnpricedReading(0, 0, UnpricedFacts.Sorted(usage
                            .Where(m => m.Cost is { UnpricedRequests: > 0 })
                            .Select(m => KeyValuePair.Create(UnpricedFact.Of(m.Model, null, false), m.Cost!.Value.UnpricedRequests)))),
                });
            }
        }

        return result;
    }

    /// <summary>A model's share of the day priced with the bundled table, one request at a time (METRICS 9.3).</summary>
    private static CostTally PreviewCost(ModelUsage model, TokenTotals totals)
    {
        var share = totals.Output > 0 ? (double)model.Output / totals.Output : 0;
        var requests = Math.Max(1, model.Requests);
        var tokens = new Parsing.TokenCounts(
            (long)(totals.Input * share) / requests,
            (long)(totals.CachedInput * share) / requests,
            (long)(totals.CacheWriteInput * share) / requests,
            model.Output / requests);
        return Pricing.PriceBook.Bundled.Cost(model.Model, null, tokens, null, fast: false) is { } each
            ? new CostTally(each * model.Requests)
            : new CostTally(UnpricedRequests: model.Requests);
    }
}
