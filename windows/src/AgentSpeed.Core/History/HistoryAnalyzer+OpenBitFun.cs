using System.Text.RegularExpressions;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.OpenBitFun;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.History;

/// <summary>
/// OpenBitFun's ledgers (METRICS 4.21 <i>History</i>): contributions are kept per ledger date. Each date is a marker entry
/// <c>&lt;ledger&gt;#&lt;D&gt;</c> with the date's identity that owns its keys, plus one entry per agent of the date
/// (<c>…|&lt;agent id&gt;</c>) with its contributions, so a day's agents count distinct sessions across dates (a local day spans two
/// UTC ledger dates).
/// </summary>
internal sealed partial class HistoryAnalyzer
{
    private const string OpenBitFunFamily = "openbitfun";
    private const string OpenBitFunAgentFamily = "openbitfunAgent";

    private readonly OpenBitFunHistory _openBitFun = new();

    private sealed record PlannedOpenBitFunDate(OpenBitFunDate Date, long Size, long Identity, StoredFile? Previous, List<StoredFile> Agents);

    /// <summary>The agent id of an OpenBitFun agent entry <c>&lt;ledger&gt;#&lt;D&gt;|&lt;agent id&gt;</c>.</summary>
    private static string OpenBitFunAgentOf(string entryPath) =>
        OpenBitFunDatePart().Match(entryPath) is { Success: true } match ? entryPath[(match.Index + match.Length)..] : entryPath;

    private static string OpenBitFunMarkerOf(string entryPath) =>
        OpenBitFunDatePart().Match(entryPath) is { Success: true } match ? entryPath[..(match.Index + match.Length - 1)] : entryPath;

    /// <summary>Every ledger date of the list whose identity changed (METRICS 4.21 <i>History</i>); ledgers in list order, dates ascending.</summary>
    private void PlanOpenBitFun(Plan plan, SourceLocations locations, IReadOnlySet<SourceKind> enabled, bool zoneChanged, bool repricing)
    {
        if (!enabled.Contains(SourceKind.OpenBitFun) || locations.OpenBitFunRoots.Count == 0)
        {
            return;
        }

        var agents = _entries.Values.Where(e => e.Family == OpenBitFunAgentFamily)
            .GroupBy(e => OpenBitFunMarkerOf(e.Path), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var date in _openBitFun.Discover(locations.OpenBitFunRoots))
        {
            plan.Discovered++;
            var (size, identity) = _openBitFun.Identity(date);
            var previous = _entries.GetValueOrDefault(date.Key);
            var written = agents.GetValueOrDefault(date.Key) ?? [];
            if (previous is not null && !zoneChanged && previous.Version == _options.Version && previous.Family == OpenBitFunFamily
                && previous.Size == size && previous.Modified == identity && !(repricing && written.Exists(a => a.HasUnpriced)))
            {
                continue;
            }

            plan.OpenBitFunFailures += _openBitFun.UnreadableFiles(date);
            plan.OpenBitFunDates.Add(new PlannedOpenBitFunDate(date, size, identity, previous, written));
        }
    }

    private static IEnumerable<long> OpenBitFunReplacedIds(Plan plan) =>
        plan.OpenBitFunDates.SelectMany(d => d.Agents.Select(a => a.Id).Append(d.Previous?.Id ?? 0));

    private bool AnalyzeOpenBitFunDates(List<PlannedOpenBitFunDate> dates, KeyLedger ledger, DayLabeler labeler,
        List<(StoredFile, ulong[])> pending, Action<bool> flush, ref HistoryProgress state, ref int analyzed,
        Action<HistoryProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            return AnalyzeOpenBitFun(dates, ledger, labeler, pending, flush, ref state, ref analyzed, progress, cancellationToken);
        }
        finally
        {
            _openBitFun.Release();
        }
    }

    private bool AnalyzeOpenBitFun(List<PlannedOpenBitFunDate> dates, KeyLedger ledger, DayLabeler labeler,
        List<(StoredFile, ulong[])> pending, Action<bool> flush, ref HistoryProgress state, ref int analyzed,
        Action<HistoryProgress>? progress, CancellationToken cancellationToken)
    {
        foreach (var planned in dates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var marker = planned.Date.Key;
            var owned = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
            var completions = new Perf.PerfCompletionLog();
            foreach (var response in _openBitFun.Responses(planned.Date))
            {
                if (ledger.TryClaim(response.Key, marker, out var owner) || string.Equals(owner, marker, StringComparison.Ordinal))
                {
                    owned[response.Key] = response;
                    completions.Upsert(response);
                }
            }

            var entry = new StoredFile
            {
                Id = planned.Previous?.Id ?? 0, Path = marker, Family = OpenBitFunFamily, Size = planned.Size, Modified = planned.Identity,
                Version = _options.Version, Days = [],
            };
            _entries[marker] = entry;
            pending.Add((entry, ledger.FinishFile()));
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in owned.Values.GroupBy(r => r.AgentId, StringComparer.Ordinal))
            {
                var path = marker + "|" + group.Key;
                written.Add(path);
                AddOpenBitFunAgent(pending, planned, path, DayAggregate.Contributions(group, SourceKind.OpenBitFun, labeler, Pricing),
                    PerfRecordsOf(completions, owned, group.Key, SourceKind.OpenBitFun, labeler, group.Key));
            }

            // Agents this date no longer has keep nothing of it.
            foreach (var stale in planned.Agents.Where(a => !written.Contains(a.Path)))
            {
                AddOpenBitFunAgent(pending, planned, stale.Path, [], []);
            }

            analyzed++;
            state = state with { FilesDone = state.FilesDone + 1 };
            flush(false);
            progress?.Invoke(state);
        }

        return true;
    }

    private void AddOpenBitFunAgent(List<(StoredFile, ulong[])> pending, PlannedOpenBitFunDate planned, string path,
        Dictionary<DayKey, DayAggregate> days, IReadOnlyList<Perf.PerfRecord> perf)
    {
        var entry = new StoredFile
        {
            Id = planned.Agents.Find(a => a.Path == path)?.Id ?? 0, Path = path, Family = OpenBitFunAgentFamily, Size = planned.Size,
            Modified = planned.Identity, Version = _options.Version, Days = days, PerfRecords = perf,
        };
        _entries[path] = entry;
        pending.Add((entry, []));
    }

    [GeneratedRegex(@"#[0-9]{4}-[0-9]{2}-[0-9]{2}\|", RegexOptions.CultureInvariant)]
    private static partial Regex OpenBitFunDatePart();
}
