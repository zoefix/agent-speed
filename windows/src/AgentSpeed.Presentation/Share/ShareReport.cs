using AgentSpeed.Core;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Core.Reporting;
using AgentSpeed.Presentation.Characters;
using AgentSpeed.Presentation.History;

namespace AgentSpeed.Presentation.Share;

/// <summary>One agent's usage over a card's days (SHARE 2), summed over every host.</summary>
public sealed record ShareAgentUsage(SourceKind Source, long Tokens, long Output, long Requests, long CostMicroUsd, int ActiveDays);

/// <summary>One model's usage over a card's days; history keeps output and cost per model, not input.</summary>
/// <param name="Model">The trimmed model id.</param>
/// <param name="Name">The price table's name for it, else the id.</param>
public sealed record ShareModelUsage(string Model, string Name, string? Vendor, long Output, long Requests, long CostMicroUsd);

/// <summary>A model vendor's share, for picking the card's character (SHARE 4).</summary>
public sealed record ShareVendorUsage(string Vendor, long CostMicroUsd, long Output);

/// <summary>Everything a card shows, before it is put into words (SHARE 2).</summary>
public sealed record ShareReport
{
    public ShareReport(SharePeriod period, SourceKind? source)
    {
        Period = period;
        Source = source;
    }

    public SharePeriod Period { get; }

    /// <summary>The one agent a per-agent career card covers; null for every agent.</summary>
    public SourceKind? Source { get; }

    public long Tokens { get; init; }

    public long Input { get; init; }

    public long Output { get; init; }

    public long Requests { get; init; }

    public long CostMicroUsd { get; init; }

    /// <summary>Days of the counted range with any usage.</summary>
    public int ActiveDays { get; init; }

    public DateOnly? FirstDay { get; init; }

    public DateOnly? LastDay { get; init; }

    public long MeasuredOutput { get; init; }

    public long MeasuredMs { get; init; }

    /// <summary>Agents by tokens, then cost, most first.</summary>
    public IReadOnlyList<ShareAgentUsage> Agents { get; init; } = [];

    /// <summary>Models by cost then output, most first.</summary>
    public IReadOnlyList<ShareModelUsage> Models { get; init; } = [];

    /// <summary>Vendors by cost then output, most first.</summary>
    public IReadOnlyList<ShareVendorUsage> Vendors { get; init; } = [];

    public bool IsEmpty => Tokens == 0 && Requests == 0 && CostMicroUsd == 0;

    /// <summary>Σ measured output ÷ Σ measured time; null without measured time.</summary>
    public double? AverageSpeed => MeasuredMs > 0 ? MeasuredOutput / (MeasuredMs / 1000.0) : null;

    /// <summary>
    /// The agent that used the most (SHARE 3): highest API-equivalent cost, then most tokens; on a tie the first in
    /// <see cref="Agents"/> order. A per-agent card's champion is its agent.
    /// </summary>
    public SourceKind? Champion
    {
        get
        {
            if (Source is { } source)
            {
                return IsEmpty ? null : source;
            }

            ShareAgentUsage? best = null;
            foreach (var agent in Agents)
            {
                if (best is null || agent.CostMicroUsd > best.CostMicroUsd || (agent.CostMicroUsd == best.CostMicroUsd && agent.Tokens > best.Tokens))
                {
                    best = agent;
                }
            }

            return best?.Source;
        }
    }

    public bool Equals(ShareReport? other) =>
        other is not null && Period == other.Period && Source == other.Source && Tokens == other.Tokens && Input == other.Input
        && Output == other.Output && Requests == other.Requests && CostMicroUsd == other.CostMicroUsd && ActiveDays == other.ActiveDays
        && FirstDay == other.FirstDay && LastDay == other.LastDay && MeasuredOutput == other.MeasuredOutput && MeasuredMs == other.MeasuredMs
        && Agents.SequenceEqual(other.Agents) && Models.SequenceEqual(other.Models) && Vendors.SequenceEqual(other.Vendors);

    public override int GetHashCode() => HashCode.Combine(Period, Source, Tokens, Requests, CostMicroUsd, Agents.Count, Models.Count);
}

public static class ShareReportBuilder
{
    /// <summary>
    /// Sums <paramref name="usage"/> over the counted days of <paramref name="period"/> (every host), for one agent or all
    /// of them. Ties between agents fall to the stored source name (<c>claudeCode</c> before <c>codex</c>), between
    /// models and vendors to the id, in ordinal order.
    /// </summary>
    public static ShareReport Build(IEnumerable<DailyUsage> usage, SharePeriod period, SourceKind? source, DateOnly today, PriceTable? prices)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var report = new ShareReport(period, source);
        if (period.Counted(today) is not { } counted)
        {
            return report;
        }

        long tokens = 0, input = 0, output = 0, requests = 0, cost = 0, measuredOutput = 0, measuredMs = 0;
        DateOnly? firstDay = null, lastDay = null;
        var days = new HashSet<DateOnly>();
        var agents = new Dictionary<SourceKind, AgentSum>();
        var models = new Dictionary<string, ModelSum>(StringComparer.Ordinal);
        foreach (var record in usage)
        {
            if (record is null || (source is { } only && record.Source != only) || !HistoryAggregator.HasUsage(record)
                || !HistoryRanges.TryParseDay(record.Day, out var day) || !counted.Contains(day))
            {
                continue;
            }

            var recordTokens = record.Totals.Total;
            var recordCost = record.Cost?.CostMicroUsd ?? 0;
            tokens = Plus(tokens, recordTokens);
            input = Plus(input, record.Totals.Input);
            output = Plus(output, record.Totals.Output);
            requests = Plus(requests, record.Totals.Requests);
            cost = Plus(cost, recordCost);
            measuredOutput = Plus(measuredOutput, record.MeasuredOutput);
            measuredMs = Plus(measuredMs, record.MeasuredMs);
            days.Add(day);
            firstDay = firstDay is { } f && f < day ? f : day;
            lastDay = lastDay is { } l && l > day ? l : day;

            if (!agents.TryGetValue(record.Source, out var agent))
            {
                agent = new AgentSum(record.Source);
                agents[record.Source] = agent;
            }

            agent.Tokens = Plus(agent.Tokens, recordTokens);
            agent.Output = Plus(agent.Output, record.Totals.Output);
            agent.Requests = Plus(agent.Requests, record.Totals.Requests);
            agent.Cost = Plus(agent.Cost, recordCost);
            agent.Days.Add(day);

            foreach (var model in record.Models)
            {
                if (model is null || (model.Output <= 0 && model.Requests <= 0 && !(model.Cost?.CostMicroUsd > 0)))
                {
                    continue;
                }

                var key = (model.Model ?? string.Empty).Trim();
                if (!models.TryGetValue(key, out var entry))
                {
                    var (vendor, name) = CharacterVendors.Resolve(key.Length == 0 ? null : key, record.Source, prices);
                    entry = new ModelSum(key, name ?? key, vendor);
                    models[key] = entry;
                }

                entry.Output = Plus(entry.Output, model.Output);
                entry.Requests = Plus(entry.Requests, model.Requests);
                entry.Cost = Plus(entry.Cost, model.Cost?.CostMicroUsd ?? 0);
            }
        }

        var sortedModels = models.Values
            .Select(m => new ShareModelUsage(m.Model, m.Name, m.Vendor, m.Output, m.Requests, m.Cost))
            .OrderByDescending(m => m.CostMicroUsd).ThenByDescending(m => m.Output).ThenBy(m => m.Model, StringComparer.Ordinal)
            .ToArray();
        var vendors = new Dictionary<string, (long Cost, long Output)>(StringComparer.Ordinal);
        foreach (var model in sortedModels)
        {
            if (model.Vendor is not { } vendor)
            {
                continue;
            }

            var sum = vendors.GetValueOrDefault(vendor);
            vendors[vendor] = (Plus(sum.Cost, model.CostMicroUsd), Plus(sum.Output, model.Output));
        }

        return report with
        {
            Tokens = tokens,
            Input = input,
            Output = output,
            Requests = requests,
            CostMicroUsd = cost,
            ActiveDays = days.Count,
            FirstDay = firstDay,
            LastDay = lastDay,
            MeasuredOutput = measuredOutput,
            MeasuredMs = measuredMs,
            Agents = agents.Values
                .Select(a => new ShareAgentUsage(a.Source, a.Tokens, a.Output, a.Requests, a.Cost, a.Days.Count))
                .OrderByDescending(a => a.Tokens).ThenByDescending(a => a.CostMicroUsd).ThenBy(a => ReportBody.SourceId(a.Source), StringComparer.Ordinal)
                .ToArray(),
            Models = sortedModels,
            Vendors = vendors
                .Select(v => new ShareVendorUsage(v.Key, v.Value.Cost, v.Value.Output))
                .OrderByDescending(v => v.CostMicroUsd).ThenByDescending(v => v.Output).ThenBy(v => v.Vendor, StringComparer.Ordinal)
                .ToArray(),
        };
    }

    /// <summary>The first day any agent (or <paramref name="source"/>) has usage.</summary>
    public static DateOnly? FirstDay(IEnumerable<DailyUsage> usage, SourceKind? source = null)
    {
        ArgumentNullException.ThrowIfNull(usage);
        DateOnly? first = null;
        foreach (var record in usage)
        {
            if (record is null || (source is { } only && record.Source != only) || !HistoryAggregator.HasUsage(record)
                || !HistoryRanges.TryParseDay(record.Day, out var day))
            {
                continue;
            }

            if (first is not { } f || day < f)
            {
                first = day;
            }
        }

        return first;
    }

    /// <summary>A sum that sticks at the bounds instead of wrapping.</summary>
    private static long Plus(long a, long b)
    {
        var sum = unchecked(a + b);
        return ((a ^ sum) & (b ^ sum)) < 0 ? (b > 0 ? long.MaxValue : long.MinValue) : sum;
    }

    private sealed class AgentSum(SourceKind source)
    {
        public SourceKind Source { get; } = source;

        public long Tokens { get; set; }

        public long Output { get; set; }

        public long Requests { get; set; }

        public long Cost { get; set; }

        public HashSet<DateOnly> Days { get; } = [];
    }

    private sealed class ModelSum(string model, string name, string? vendor)
    {
        public string Model { get; } = model;

        public string Name { get; } = name;

        public string? Vendor { get; } = vendor;

        public long Output { get; set; }

        public long Requests { get; set; }

        public long Cost { get; set; }
    }
}
