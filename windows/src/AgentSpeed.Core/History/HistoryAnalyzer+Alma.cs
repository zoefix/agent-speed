using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Alma;

namespace AgentSpeed.Core.History;

internal sealed partial class HistoryAnalyzer
{
    private sealed record PlannedAlmaSession(string Id, List<ParsedResponse> Responses, long Size, long Modified, StoredFile? Previous);

    /// <summary>
    /// Alma's databases in list order (METRICS 2.1, 8): every database is read whole; a session an earlier database of the
    /// list provides is left out, and unchanged sessions keep their entries (<c>&lt;database&gt;#&lt;session&gt;</c>).
    /// </summary>
    private void PlanAlma(Plan plan, SourceLocations locations, IReadOnlySet<SourceKind> enabled, bool zoneChanged, bool repricing,
        CancellationToken cancellationToken)
    {
        if (!enabled.Contains(SourceKind.Alma))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in locations.AlmaRoots.Select(AlmaDatabase.DatabasePath).Where(p => p.Length > 0))
        {
            if (AntigravityStamp.Of(path) is not { } stamp)
            {
                continue;
            }

            try
            {
                using var database = AlmaDatabase.Open(path);
                foreach (var group in database.Read(cancellationToken: cancellationToken).Rows.GroupBy(r => r.SessionId))
                {
                    if (group.Key != "@aux" && !seen.Add(group.Key))
                    {
                        continue;
                    }

                    var id = path + "#" + group.Key;
                    plan.Discovered++;
                    var previous = _entries.GetValueOrDefault(id);
                    if (previous is not null && !zoneChanged && previous.Version == _options.Version && previous.Family == "alma"
                        && previous.Size == stamp.Length && previous.Modified == stamp.LastWriteUtc.Ticks && !(repricing && previous.HasUnpriced))
                    {
                        continue;
                    }

                    plan.AlmaSessions.Add(new PlannedAlmaSession(id,
                        [.. group.Select(row => row.Response).OfType<ParsedResponse>()], stamp.Length, stamp.LastWriteUtc.Ticks, previous));
                }
            }
            catch (SqliteException error) when ((error.Code & 255) == SqliteNative.Error)
            {
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                plan.AlmaFailures++;
            }
        }
    }

    private bool AnalyzeAlmaSessions(List<PlannedAlmaSession> sessions, KeyLedger ledger, DayLabeler labeler,
        List<(StoredFile, ulong[])> pending, Action<bool> flush, ref HistoryProgress state, ref int analyzed,
        Action<HistoryProgress>? progress, CancellationToken cancellationToken)
    {
        foreach (var session in sessions)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var responses = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
            var completions = new Perf.PerfCompletionLog();
            foreach (var response in session.Responses)
            {
                if (ledger.TryClaim(response.Key, session.Id, out var owner) || string.Equals(owner, session.Id, StringComparison.Ordinal))
                {
                    responses[response.Key] = response;
                    completions.Upsert(response);
                }
            }

            var entry = new StoredFile
            {
                Id = session.Previous?.Id ?? 0, Path = session.Id, Family = "alma", Size = session.Size, Modified = session.Modified,
                Version = _options.Version, Days = DayAggregate.Contributions(responses.Values, SourceKind.Alma, labeler, Pricing),
                PerfRecords = PerfRecordsOf(completions, responses, session.Id, SourceKind.Alma, labeler),
            };
            _entries[session.Id] = entry;
            pending.Add((entry, ledger.FinishFile()));
            analyzed++;
            state = state with { FilesDone = state.FilesDone + 1 };
            flush(false);
            progress?.Invoke(state);
        }

        return true;
    }
}
