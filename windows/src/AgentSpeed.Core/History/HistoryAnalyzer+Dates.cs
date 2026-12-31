using System.Text.RegularExpressions;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.History;

/// <summary>
/// Contributions kept per UTC date of a ledger (OpenBitFun, METRICS 4.21 <i>History</i>) or a database (Alma, 4.25 <i>History</i>): each
/// date is a marker entry <c>&lt;path&gt;#&lt;D&gt;</c> with the date's identity that owns its keys, plus one entry per agent of the date
/// (<c>…|&lt;agent id&gt;</c>) with its contributions, so a day's agents count distinct ones across dates (a local day spans two UTC dates).
/// </summary>
internal sealed partial class HistoryAnalyzer
{
    /// <param name="Key">The marker entry's path.</param>
    /// <param name="Agents">The agent entries stored for the date.</param>
    private sealed record PlannedDate(string Key, long Size, long Identity, StoredFile? Previous, List<StoredFile> Agents)
    {
        public IEnumerable<long> ReplacedIds => Agents.Select(a => a.Id).Append(Previous?.Id ?? 0);
    }

    /// <summary>The agent id of an agent entry.</summary>
    private static string DatedAgentOf(string entryPath) =>
        DatePart().Match(entryPath) is { Success: true } match ? entryPath[(match.Index + match.Length)..] : entryPath;

    private static string MarkerOf(string entryPath) =>
        DatePart().Match(entryPath) is { Success: true } match ? entryPath[..(match.Index + match.Length - 1)] : entryPath;

    /// <summary>The stored agent entries of a family, by their date's marker entry.</summary>
    private Dictionary<string, List<StoredFile>> DatedAgents(string agentFamily) => _entries.Values.Where(e => e.Family == agentFamily)
        .GroupBy(e => MarkerOf(e.Path), StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

    private bool AnalyzeDates(IEnumerable<(PlannedDate Entry, IEnumerable<ParsedResponse> Responses)> dates, SourceKind source, string family,
        string agentFamily, KeyLedger ledger, DayLabeler labeler, List<(StoredFile, ulong[])> pending, Action<bool> flush, ref HistoryProgress state,
        ref int analyzed, Action<HistoryProgress>? progress, CancellationToken cancellationToken)
    {
        foreach (var (entry, responses) in dates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            StoreDate(entry, responses, source, family, agentFamily, ledger, labeler, pending);
            analyzed++;
            state = state with { FilesDone = state.FilesDone + 1 };
            flush(false);
            progress?.Invoke(state);
        }

        return true;
    }

    /// <summary>Stores a date's responses: those whose key no other date or database owns, by agent.</summary>
    private void StoreDate(PlannedDate planned, IEnumerable<ParsedResponse> responses, SourceKind source, string family, string agentFamily,
        KeyLedger ledger, DayLabeler labeler, List<(StoredFile, ulong[])> pending)
    {
        var owned = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
        var completions = new Perf.PerfCompletionLog();
        foreach (var response in responses)
        {
            if (ledger.TryClaim(response.Key, planned.Key, out var owner) || string.Equals(owner, planned.Key, StringComparison.Ordinal))
            {
                owned[response.Key] = response;
                completions.Upsert(response);
            }
        }

        Store(planned.Key, family, planned.Previous?.Id ?? 0, [], [], ledger.FinishFile());
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in owned.Values.GroupBy(r => r.AgentId, StringComparer.Ordinal))
        {
            var path = planned.Key + "|" + group.Key;
            written.Add(path);
            StoreAgent(path, DayAggregate.Contributions(group, source, labeler, Pricing),
                PerfRecordsOf(completions, owned, group.Key, source, labeler, group.Key));
        }

        // Agents this date no longer has keep nothing of it.
        foreach (var stale in planned.Agents.Where(a => !written.Contains(a.Path)))
        {
            StoreAgent(stale.Path, [], []);
        }

        void StoreAgent(string path, Dictionary<DayKey, DayAggregate> days, IReadOnlyList<Perf.PerfRecord> perf) =>
            Store(path, agentFamily, planned.Agents.Find(a => a.Path == path)?.Id ?? 0, days, perf, []);

        void Store(string path, string kind, long id, Dictionary<DayKey, DayAggregate> days, IReadOnlyList<Perf.PerfRecord> perf, ulong[] keys)
        {
            var entry = new StoredFile
            {
                Id = id, Path = path, Family = kind, Size = planned.Size, Modified = planned.Identity, Version = _options.Version, Days = days,
                PerfRecords = perf,
            };
            _entries[path] = entry;
            pending.Add((entry, keys));
        }
    }

    [GeneratedRegex(@"#[0-9]{4}-[0-9]{2}-[0-9]{2}\|", RegexOptions.CultureInvariant)]
    private static partial Regex DatePart();
}
