using AgentSpeed.Core.Alma;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.History;

/// <summary>
/// Alma's databases (METRICS 4.25 <i>History</i>): contributions are kept per UTC date, read again only when its rows changed. Alma
/// deletes steps after 30 days and a thread's usage rows with the thread, so a date that has fewer rows now keeps what it had.
/// </summary>
internal sealed partial class HistoryAnalyzer
{
    private const string AlmaFamily = "alma";
    private const string AlmaAgentFamily = "almaAgent";

    /// <summary>Each Alma database's row counts by its file stamp, kept for this analyzer's lifetime.</summary>
    private readonly Dictionary<string, (AntigravityStamp Stamp, SortedDictionary<string, AlmaDateStats> Stats)> _almaStats =
        new(StringComparer.Ordinal);

    private sealed record PlannedAlmaDate(PlannedDate Entry, List<ParsedResponse> Responses);

    /// <summary>Every date of the databases whose identity changed; databases in list order, dates ascending.</summary>
    private void PlanAlma(Plan plan, SourceLocations locations, IReadOnlySet<SourceKind> enabled, bool zoneChanged, bool repricing)
    {
        if (!enabled.Contains(SourceKind.Alma) || locations.AlmaRoots.Count == 0)
        {
            return;
        }

        var agents = DatedAgents(AlmaAgentFamily);
        foreach (var path in AlmaPaths.Databases(locations.AlmaRoots))
        {
            try
            {
                using var database = AlmaDatabase.Open(path);
                plan.AlmaDates.AddRange(database.Snapshot(() => PlanAlmaDatabase(plan, database, agents, zoneChanged, repricing)));
            }
            catch (InvalidDataException)
            {
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                plan.AlmaFailures++;
            }
        }
    }

    private List<PlannedAlmaDate> PlanAlmaDatabase(Plan plan, AlmaDatabase database, Dictionary<string, List<StoredFile>> agents, bool zoneChanged,
        bool repricing)
    {
        var changed = new SortedDictionary<string, PlannedDate>(StringComparer.Ordinal);
        foreach (var (date, stats) in AlmaStatsOf(database))
        {
            plan.Discovered++;
            var key = database.Path + "#" + date;
            var written = agents.GetValueOrDefault(key) ?? [];
            var previous = _entries.GetValueOrDefault(key);
            if (previous is { Family: AlmaFamily })
            {
                // Fewer rows: whatever else changed, reading the date again would lose what Alma deleted.
                var same = previous.Size == stats.Rows && previous.Modified == stats.Identity && previous.Version == _options.Version && !zoneChanged
                    && !(repricing && written.Exists(a => a.HasUnpriced));
                if (same || stats.Rows < previous.Size)
                {
                    continue;
                }
            }

            changed[date] = new PlannedDate(key, stats.Rows, stats.Identity, previous, written);
        }

        if (changed.Count == 0)
        {
            return [];
        }

        var responses = AlmaResponses(database, changed.Keys);
        return [.. changed.Select(d => new PlannedAlmaDate(d.Value, responses[d.Key]))];
    }

    /// <summary>The row counts, read again only when the database or its <c>-wal</c> changed.</summary>
    private SortedDictionary<string, AlmaDateStats> AlmaStatsOf(AlmaDatabase database)
    {
        var stamp = AntigravityStamp.Of(database.Path);
        if (stamp is { } current && _almaStats.TryGetValue(database.Path, out var cached) && cached.Stamp == current)
        {
            return cached.Stats;
        }

        var stats = database.DateStats();
        if (stamp is { } known)
        {
            _almaStats[database.Path] = (known, stats);
        }

        return stats;
    }

    /// <summary>The calls of these dates in time order: an op with all its steps belongs to the date it started on, another row to its own.</summary>
    internal static Dictionary<string, List<ParsedResponse>> AlmaResponses(AlmaDatabase database, IReadOnlyCollection<string> dates)
    {
        var responses = dates.ToDictionary(date => date, _ => new List<ParsedResponse>(), StringComparer.Ordinal);
        List<ParsedResponse>? Of(string? date) => date is null ? null : responses.GetValueOrDefault(date);

        var providers = database.ReadProviders();
        var rows = new AlmaSelection(From: dates.Min(StringComparer.Ordinal));
        var ops = database.OpRows(rows).FindAll(op => Of(op.Date) is not null && !providers.IsOtherAgent(op.ProviderId));
        var steps = database.StepsOf(ops.Select(op => op.Id));
        foreach (var op in ops)
        {
            var calls = Of(op.Date)!;
            calls.AddRange(steps[op.Id].Select(step => AlmaCalls.Response(step, op, database.Path, providers)).OfType<ParsedResponse>());
            if (AlmaCalls.DeletedSteps(op, steps[op.Id], database.Path, providers) is { } deleted)
            {
                calls.Add(deleted);
            }
        }

        foreach (var row in database.AuxRows(rows).Concat(database.UsageRows(rows)))
        {
            if (Of(row.Date) is { } calls && !providers.IsOtherAgent(AlmaCalls.Split(row.Model).ProviderId)
                && AlmaCalls.Response(row, database.Path, providers) is { } call)
            {
                calls.Add(call);
            }
        }

        foreach (var calls in responses.Values)
        {
            calls.Sort(AlmaCalls.InTimeOrder);
        }

        return responses;
    }
}
