using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.OpenBitFun;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.History;

/// <summary>OpenBitFun's ledgers (METRICS 4.21 <i>History</i>): contributions are kept per ledger date.</summary>
internal sealed partial class HistoryAnalyzer
{
    private const string OpenBitFunFamily = "openbitfun";
    private const string OpenBitFunAgentFamily = "openbitfunAgent";

    private readonly OpenBitFunHistory _openBitFun = new();

    private sealed record PlannedOpenBitFunDate(OpenBitFunDate Date, PlannedDate Entry);

    /// <summary>Every ledger date of the list whose identity changed (METRICS 4.21 <i>History</i>); ledgers in list order, dates ascending.</summary>
    private void PlanOpenBitFun(Plan plan, SourceLocations locations, IReadOnlySet<SourceKind> enabled, bool zoneChanged, bool repricing)
    {
        if (!enabled.Contains(SourceKind.OpenBitFun) || locations.OpenBitFunRoots.Count == 0)
        {
            return;
        }

        var agents = DatedAgents(OpenBitFunAgentFamily);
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
            plan.OpenBitFunDates.Add(new PlannedOpenBitFunDate(date, new PlannedDate(date.Key, size, identity, previous, written)));
        }
    }

    private bool AnalyzeOpenBitFunDates(List<PlannedOpenBitFunDate> dates, KeyLedger ledger, DayLabeler labeler,
        List<(StoredFile, ulong[])> pending, Action<bool> flush, ref HistoryProgress state, ref int analyzed,
        Action<HistoryProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            return AnalyzeDates(dates.Select(d => (d.Entry, (IEnumerable<ParsedResponse>)_openBitFun.Responses(d.Date))), SourceKind.OpenBitFun,
                OpenBitFunFamily, OpenBitFunAgentFamily, ledger, labeler, pending, flush, ref state, ref analyzed, progress, cancellationToken);
        }
        finally
        {
            _openBitFun.Release();
        }
    }
}
