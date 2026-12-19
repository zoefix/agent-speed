using System.Globalization;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.History;

internal sealed partial class HistoryAnalyzer
{
    private const string MinimaxCodeFamily = "minimaxCode";

    /// <summary>Each MiniMax Code database's session identities and fork owners by its file stamp, kept for this analyzer's lifetime.</summary>
    private readonly Dictionary<string, (AntigravityStamp Stamp, MinimaxCodeStats Stats)> _minimaxCodeStats = new(StringComparer.Ordinal);

    private readonly record struct MinimaxCodeCompletion(ParsedResponse? Response, WorkAction Action, string? StepKey = null);

    /// <param name="Completions">The session's responses and its calls' first results, in the order they completed.</param>
    private sealed record PlannedMinimaxCodeSession(
        string Id, List<MinimaxCodeCompletion> Completions, long Size, long Modified, StoredFile? Previous);

    private sealed record MinimaxCodeStats(
        Dictionary<string, (long Messages, long MaxMessage, long Tokens, long MaxToken)> Rows, Dictionary<string, string> Owners);

    /// <summary>
    /// MiniMax Code's databases in list order (METRICS 4.24 <i>History</i>, 2.1): one entry per session
    /// (<c>&lt;database&gt;#&lt;session&gt;</c>) whose identity is the count and highest <c>id</c> of its message rows and of its token
    /// rows and its <c>updated_at_ms</c>; only sessions whose identity changed are read, with the rules of the live reader, and a
    /// session an earlier database of the list has is left out.
    /// </summary>
    private void PlanMinimaxCode(Plan plan, SourceLocations locations, IReadOnlySet<SourceKind> enabled, bool zoneChanged, bool repricing)
    {
        if (!enabled.Contains(SourceKind.MinimaxCode))
        {
            return;
        }

        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in MinimaxCodePaths.Databases(locations.MinimaxCodeRoots, MinimaxCodePaths.AutomaticFolders))
        {
            try
            {
                using var database = MinimaxCodeDatabase.Open(path);
                plan.MinimaxCodeSessions.AddRange(database.Snapshot(() => PlanMinimaxCodeDatabase(plan, database, claimed, zoneChanged, repricing)));
            }
            catch (InvalidDataException)
            {
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                plan.MinimaxCodeFailures++;
            }
        }
    }

    private List<PlannedMinimaxCodeSession> PlanMinimaxCodeDatabase(Plan plan, MinimaxCodeDatabase database, HashSet<string> claimed,
        bool zoneChanged, bool repricing)
    {
        var sessions = database.Sessions().Where(session => claimed.Add(session.Id)).ToList();
        var stats = MinimaxCodeStatsOf(database);
        var changed = new Dictionary<string, (MinimaxCodeSession Session, long Size, long Modified, StoredFile? Previous)>(StringComparer.Ordinal);
        foreach (var session in sessions)
        {
            if (!stats.Rows.TryGetValue(session.Id, out var stat))
            {
                continue;
            }

            plan.Discovered++;
            var id = database.AgentId(session.Id);
            var modified = MinimaxCodeModified(stat.MaxMessage, stat.Tokens, stat.MaxToken, session.UpdatedMs);
            var previous = _entries.GetValueOrDefault(id);
            if (previous is not null && !zoneChanged && previous.Version == _options.Version && previous.Family == MinimaxCodeFamily
                && previous.Size == stat.Messages && previous.Modified == modified && !(repricing && previous.HasUnpriced))
            {
                continue;
            }

            changed[session.Id] = (session, stat.Messages, modified, previous);
        }

        if (changed.Count == 0)
        {
            return [];
        }

        var reader = new MinimaxCodeSessions(database.Path, new OwnEveryKey(), wholeFile: true);
        foreach (var (msgId, owner) in stats.Owners)
        {
            reader.SetOwner(msgId, owner);
        }

        foreach (var (session, _, _, _) in changed.Values)
        {
            reader.AddSession(session);
        }

        var ids = changed.Keys.ToList();
        var sink = new MinimaxCodeHistorySink();
        reader.Apply(new MinimaxCodeBatch(database.MessagesOfSessions(ids), [], database.TokensOfSessions(ids), [], []), sink, seeded: false);
        return [.. changed.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new PlannedMinimaxCodeSession(
            database.AgentId(pair.Key), sink.Of(database.AgentId(pair.Key)), pair.Value.Size, pair.Value.Modified, pair.Value.Previous))];
    }

    /// <summary>Session identities and fork owners, read again only when the database or its <c>-wal</c> changed.</summary>
    private MinimaxCodeStats MinimaxCodeStatsOf(MinimaxCodeDatabase database)
    {
        var stamp = AntigravityStamp.Of(database.Path);
        if (stamp is { } current && _minimaxCodeStats.TryGetValue(database.Path, out var cached) && cached.Stamp == current)
        {
            return cached.Stats;
        }

        var stats = new MinimaxCodeStats(database.RowStats(), database.SharedMessageOwners());
        if (stamp is { } known)
        {
            _minimaxCodeStats[database.Path] = (known, stats);
        }

        return stats;
    }

    /// <summary>The rest of a session's identity in one number: the highest message <c>id</c>, the token rows and <c>updated_at_ms</c>.</summary>
    // The "advisor" salt rereads sessions analyzed before advisor calls counted (METRICS 4.24), no other source.
    internal static long MinimaxCodeModified(long maxMessage, long tokens, long maxToken, long? updatedMs) =>
        unchecked((long)KeyHash.Fnv1a(string.Create(CultureInfo.InvariantCulture, $"advisor|{maxMessage}|{tokens}|{maxToken}|{updatedMs}")));

    private bool AnalyzeMinimaxCodeSessions(List<PlannedMinimaxCodeSession> sessions, KeyLedger ledger, DayLabeler labeler,
        List<(StoredFile, ulong[])> pending, Action<bool> flush, ref HistoryProgress state, ref int analyzed,
        Action<HistoryProgress>? progress, long nowMs, CancellationToken cancellationToken)
    {
        foreach (var session in sessions)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var responses = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
            var completions = new Perf.PerfCompletionLog();
            var owned = false;
            foreach (var (response, action, stepKey) in session.Completions)
            {
                if (response is null)
                {
                    // A call of a response another database owns adds no action either (METRICS 4.24 Calls).
                    if (owned)
                    {
                        completions.Add(action);
                    }

                    continue;
                }

                // A step owned by another database contributes nothing, including consultations with new tool ids.
                if (stepKey is not null && ledger.TryGetOwner(stepKey, out var stepOwner) && stepOwner != session.Id)
                {
                    continue;
                }

                owned = ledger.TryClaim(response.Key, session.Id, out var owner) || string.Equals(owner, session.Id, StringComparison.Ordinal);
                if (owned)
                {
                    responses[response.Key] = response;
                    completions.Upsert(response);
                }
            }

            var entry = new StoredFile
            {
                Id = session.Previous?.Id ?? 0, Path = session.Id, Family = MinimaxCodeFamily, Size = session.Size, Modified = session.Modified,
                Version = _options.Version, Days = DayAggregate.Contributions(responses.Values, SourceKind.MinimaxCode, labeler, Pricing),
                PerfRecords = PerfRecordsOf(completions, responses, session.Id, SourceKind.MinimaxCode, labeler),
            };
            NoteEstimate(entry, RootFamily.MinimaxCode, responses.Values, SourceKind.MinimaxCode, labeler, nowMs);
            _entries[session.Id] = entry;
            pending.Add((entry, ledger.FinishFile()));
            analyzed++;
            state = state with { FilesDone = state.FilesDone + 1 };
            flush(false);
            progress?.Invoke(state);
        }

        return true;
    }

    /// <summary>The responses and call results of a history read, by agent, in the order they were produced.</summary>
    private sealed class MinimaxCodeHistorySink : IMinimaxCodeSink
    {
        private readonly Dictionary<string, List<MinimaxCodeCompletion>> _byAgent = new(StringComparer.Ordinal);

        public void OnResponse(ParsedResponse response, bool isCompletion, string? stepKey) =>
            Of(response.AgentId).Add(new MinimaxCodeCompletion(response, default, stepKey));

        public void OnCallResult(string agentId, WorkAction action) => Of(agentId).Add(new MinimaxCodeCompletion(null, action));

        public List<MinimaxCodeCompletion> Of(string agentId)
        {
            if (!_byAgent.TryGetValue(agentId, out var list))
            {
                _byAgent[agentId] = list = [];
            }

            return list;
        }
    }

    /// <summary>One database's keys are its own while it is read; the ledger settles keys between databases (METRICS 3.4).</summary>
    private sealed class OwnEveryKey : IDeduper
    {
        public bool TryClaim(string key, string owner, out string firstOwner)
        {
            firstOwner = owner;
            return true;
        }

        public bool TryGetOwner(string key, out string owner)
        {
            owner = string.Empty;
            return false;
        }
    }
}
