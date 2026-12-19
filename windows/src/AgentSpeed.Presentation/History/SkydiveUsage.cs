using AgentSpeed.Core;
using AgentSpeed.Core.Remote;

namespace AgentSpeed.Presentation.History;

/// <summary>Local display projections. Token records, live reports and the stored token history stay unchanged.</summary>
public static class SkydiveUsage
{
    public const string ModelName = "Skydive";

    public static SpeedSnapshot IncludeToday(SpeedSnapshot snapshot, SkydivePricing pricing)
    {
        if (snapshot.Skydive is not { } activity)
        {
            return snapshot;
        }

        var cost = new CostTally(pricing.MicroUsd(activity.Today?.ActiveSeconds ?? 0));
        var sources = snapshot.Sources.ToList();
        var index = sources.FindIndex(s => s.Kind == SourceKind.Codex);
        if (index < 0)
        {
            sources.Add(new SourceStatus(SourceKind.Codex, true, string.Empty, true, 0, default, default, 0) { TodayCost = cost });
        }
        else
        {
            var codex = sources[index];
            sources[index] = codex with { TodayCost = codex.TodayCost + cost };
        }
        var projected = snapshot with { Sources = sources, TodayCost = snapshot.TodayCost + cost };
        if (snapshot.Hosts.Count == 0 || cost.CostMicroUsd == 0)
        {
            return projected;
        }

        // An orb or board filtered to this computer is recomputed from the local source cell.
        var cells = snapshot.HostSources.ToList();
        var key = new HostSource(RemoteHost.LocalId, SourceKind.Codex);
        var cellIndex = cells.FindIndex(s => s.Cell == key);
        if (cellIndex < 0)
        {
            cells.Add(new HostSourceStatus(key, true, false, 0, default, default, default, default, default, cost, [], ExecutionModes.Empty));
        }
        else
        {
            var cell = cells[cellIndex];
            cells[cellIndex] = cell with { TodayCost = cell.TodayCost + cost };
        }

        return projected with
        {
            Hosts = snapshot.Hosts.Select(h => h.IsLocal ? h with { TodayCost = h.TodayCost + cost } : h).ToArray(),
            HostSources = cells,
        };
    }

    /// <summary>Live counters overlap the saved local day. Prefer the complete reading, never sum the two.</summary>
    public static IReadOnlyList<SkydiveDay> WithLive(IReadOnlyList<SkydiveDay> days, SkydiveDay? live, DateOnly today)
    {
        if (live is not { ActiveSeconds: > 0 } || live.Day != today)
        {
            return days;
        }
        if (days.LastOrDefault(d => d.Day == today) is { } stored &&
            (stored.ActiveSeconds > live.ActiveSeconds || stored.Commands > live.Commands ||
             stored.Results > live.Results || stored.Reasoning > live.Reasoning))
        {
            return days;
        }
        return [.. days.Where(d => d.Day != today), live];
    }

    public static IReadOnlyList<DailyUsage> IncludeHistory(IReadOnlyList<DailyUsage> usage, IReadOnlyList<SkydiveDay> days,
        SkydivePricing pricing)
    {
        if (days.Count == 0)
        {
            return usage;
        }

        var result = usage.ToList();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < result.Count; i++)
        {
            if (result[i] is { Source: SourceKind.Codex, IsLocal: true } item)
            {
                index[item.Day] = i;
            }
        }

        foreach (var day in days)
        {
            var date = HistoryRanges.FormatDay(day.Day);
            var cost = new CostTally(pricing.MicroUsd(day.ActiveSeconds));
            var part = new ModelUsage(ModelName, 0, 0) { Cost = cost };
            if (index.TryGetValue(date, out var i))
            {
                var item = result[i];
                result[i] = item with
                {
                    Cost = HistoryCostMath.Merged(item.Cost, item.Totals.Requests, cost, 0),
                    Models = [.. item.Models, part],
                };
            }
            else
            {
                result.Add(new DailyUsage(date, SourceKind.Codex, default, 0, 0, 0, 0, null, [part]) { Cost = cost });
            }
        }

        return result;
    }
}
