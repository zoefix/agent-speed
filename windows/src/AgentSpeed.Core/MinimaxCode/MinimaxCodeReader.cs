using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.MinimaxCode;

/// <summary>What one read of a database changed.</summary>
internal sealed class MinimaxCodeUpdate : IMinimaxCodeSink
{
    /// <summary>Responses and live tool results in the order they were read (METRICS 11.10 counts them in this order).</summary>
    public List<(ParsedResponse? Response, bool IsCompletion, string? AgentId, WorkAction Call)> Completions { get; } = [];

    /// <summary>Agent id → state, for agents whose state may have changed.</summary>
    public Dictionary<string, MinimaxCodeAgent> Agents { get; } = new(StringComparer.Ordinal);

    public List<string> Removed { get; } = [];

    /// <summary>A startup read (the database is new, replaced or read again): it counts but raises no live event.</summary>
    public bool Seeded { get; set; }

    public int ResponseCount => Completions.Count(c => c.Response is not null);

    public bool Changed => Completions.Count > 0 || Agents.Count > 0 || Removed.Count > 0;

    public void OnResponse(ParsedResponse response, bool isCompletion, string? stepKey) => Completions.Add((response, isCompletion, null, default));

    public void OnCallResult(string agentId, WorkAction action) => Completions.Add((null, false, agentId, action));
}

internal enum MinimaxCodeStatus : byte
{
    Missing,
    Ready,
    Unsupported,
    Unreadable,
}

/// <summary>
/// The live state of one MiniMax Code runtime database (METRICS 4.24 <i>Reading</i>): at startup the sessions updated since
/// <c>todayStartMs − 15 min</c> with all their rows; then the message and token rows above the highest ids seen, the pending
/// rows again, the sessions not known yet and the ingress rows of the sessions that are not idle or first found. Not
/// thread-safe: owned by the monitor thread.
/// </summary>
/// <param name="claims">Shared with the source's other databases: a session an earlier one lists is skipped here (METRICS 2.1).</param>
/// <param name="position">This database's position in the list, its claim owner.</param>
internal sealed class MinimaxCodeReader(string path, SessionClaims claims, int position, IDeduper deduper)
{
    private MinimaxCodeSessions _sessions = new(path, deduper);
    private AntigravityStamp? _stamp;
    private FileIdentity? _identity;
    private long _maxMessage;
    private long _maxToken;
    private bool _needsSeed = true;

    public string Path { get; } = path;

    public MinimaxCodeStatus Status { get; private set; } = MinimaxCodeStatus.Missing;

    public bool Exists => Status != MinimaxCodeStatus.Missing;

    public string WatchDirectory => Exists ? System.IO.Path.GetDirectoryName(Path) ?? string.Empty : string.Empty;

    public long DatabaseBytes => _stamp?.Length ?? 0;

    public int MalformedRows => _sessions.MalformedRows;

    public IEnumerable<string> AgentIds => _sessions.AgentSessions.Select(_sessions.AgentId);

    public IEnumerable<MinimaxCodeAgent> Agents => _sessions.Agents;

    public bool IsWatchedPath(string changed) =>
        string.Equals(changed, Path, LocationPaths.Comparison)
        || string.Equals(changed, Path + MinimaxCodePaths.WalSuffix, LocationPaths.Comparison);

    public int ActiveSessionCount(long todayStartMs) => _sessions.ActiveSessionCount(todayStartMs);

    /// <summary>The snapshot rows read again at every read until their step finishes or their turn ends.</summary>
    internal int PendingRows => _sessions.PendingIds.Count;

    public void Release() => claims.ReleaseAll(position);

    /// <summary>
    /// Reads what changed: the startup read when the database is new or was replaced (<see cref="MinimaxCodeUpdate.Seeded"/>),
    /// else the rows that changed. Null when nothing changed.
    /// </summary>
    public MinimaxCodeUpdate? Refresh(long todayStartMs)
    {
        if (!MinimaxCodePaths.IsRegularFile(Path))
        {
            if (!Exists)
            {
                return null;
            }

            var gone = new MinimaxCodeUpdate();
            gone.Removed.AddRange(AgentIds);
            Reset();
            Status = MinimaxCodeStatus.Missing;
            return gone;
        }

        var stamp = AntigravityStamp.Of(Path);
        // The identity too: a file swapped in with the same size and time is still another database.
        var identity = ReadIdentity(Path);
        if (!_needsSeed && stamp == _stamp && identity == _identity && Status is MinimaxCodeStatus.Ready or MinimaxCodeStatus.Unsupported)
        {
            return null;
        }

        // Another file at the path (a new identity) or a database that shrank is read again like at startup.
        var replaced = _stamp is { } known && stamp is { } current
            && ((_identity is { } before && identity is { } after && before != after) || current.DatabaseLength < known.DatabaseLength);

        var update = new MinimaxCodeUpdate();
        if (replaced)
        {
            update.Removed.AddRange(AgentIds);
            Reset();
        }

        try
        {
            using var database = MinimaxCodeDatabase.Open(Path);
            var seeding = _needsSeed;
            var batch = database.Snapshot(() => seeding
                ? Startup(database, todayStartMs - Monitoring.MonitorCore.BacklogWindowMs)
                : Changes(database));
            Status = MinimaxCodeStatus.Ready;
            _needsSeed = false;
            update.Seeded = seeding;
            foreach (var session in _sessions.Apply(batch, update, seeding))
            {
                if (_sessions.Agent(session) is { } agent)
                {
                    update.Agents[agent.Id] = agent;
                }
            }

            _stamp = stamp;
            _identity = identity;
        }
        catch (InvalidDataException)
        {
            Status = MinimaxCodeStatus.Unsupported;
            _stamp = stamp;
            _identity = identity;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Status = MinimaxCodeStatus.Unreadable;
        }

        // Removed agents read again in the same pass stay.
        update.Removed.RemoveAll(update.Agents.ContainsKey);
        return update;
    }

    /// <summary>
    /// The startup read (METRICS 4.24 <i>Reading</i>): the sessions updated at <paramref name="sinceMs"/> or later with all their
    /// message, token and ingress rows; null reads every session (the history rule). Every listed session is known, so a session
    /// left out is tracked once its new rows are read.
    /// </summary>
    internal MinimaxCodeBatch Startup(MinimaxCodeDatabase database, long? sinceMs)
    {
        ReadSessions(database);
        foreach (var (msgId, session) in database.SharedMessageOwners())
        {
            _sessions.SetOwner(msgId, session);
        }

        var chosen = _sessions.Sessions.Values
            .Where(s => sinceMs is not { } since || (s.UpdatedMs is { } updated && updated >= since))
            .Select(s => s.Id).ToList();
        var batch = new MinimaxCodeBatch(database.MessagesOfSessions(chosen), [], database.TokensOfSessions(chosen),
            database.IngressOfSessions(chosen.ToHashSet(StringComparer.Ordinal)), []);
        _maxMessage = database.MaxMessageId();
        _maxToken = database.MaxTokenId();
        return batch;
    }

    private MinimaxCodeBatch Changes(MinimaxCodeDatabase database)
    {
        var messages = database.MessagesAfter(_maxMessage);
        var tokens = database.TokensAfter(_maxToken);
        var named = messages.Select(row => row.SessionId).Concat(tokens.Select(token => token.SessionId)).OfType<string>().ToList();
        if (named.Exists(id => !_sessions.Sessions.ContainsKey(id)))
        {
            ReadSessions(database);
        }

        // Check new sessions and consultations, including a fork whose session was already seen.
        var fresh = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var row in messages)
        {
            if (row.SessionId is not { } id || _sessions.KnowsOwner(row.MsgId)
                || (_sessions.HasAgent(id) && row.Data is not { Advisors.Count: > 0 }))
            {
                continue;
            }

            if (!fresh.TryAdd(row.MsgId, id))
            {
                // Both sessions arrived in this batch. Keep the database owner even if it was the first one seen.
                fresh[row.MsgId] = null;
            }
        }

        if (fresh.Count > 0)
        {
            foreach (var (msgId, session) in database.MessageOwners(fresh.Keys))
            {
                if (!string.Equals(fresh[msgId], session, StringComparison.Ordinal))
                {
                    _sessions.SetOwner(msgId, session);
                }
            }
        }

        var again = _sessions.PendingIds.Count > 0 ? database.MessagesWithIds([.. _sessions.PendingIds]) : [];
        var busy = _sessions.AgentSessions.Where(_sessions.IsBusy).Concat(named.Where(id => !_sessions.HasAgent(id)))
            .ToHashSet(StringComparer.Ordinal);
        var ingress = database.IngressOfSessions(busy);
        var status = _sessions.PendingIds.Count > 0 ? database.IngressStatus(_sessions.PendingTurns) : [];
        if (messages.Count > 0)
        {
            _maxMessage = Math.Max(_maxMessage, messages[^1].Id);
        }

        if (tokens.Count > 0)
        {
            _maxToken = Math.Max(_maxToken, tokens[^1].Id);
        }

        return new MinimaxCodeBatch(messages, again, tokens, ingress, status);
    }

    /// <summary>The listed sessions this database reads: claimed in list order; a known session keeps what was read first.</summary>
    private void ReadSessions(MinimaxCodeDatabase database)
    {
        foreach (var session in database.Sessions())
        {
            if (claims.Claim(session.Id, position))
            {
                _sessions.AddSession(session);
            }
        }
    }

    private void Reset()
    {
        Release();
        _sessions = new MinimaxCodeSessions(Path, deduper);
        _maxMessage = 0;
        _maxToken = 0;
        _stamp = null;
        _identity = null;
        _needsSeed = true;
    }

    private static FileIdentity? ReadIdentity(string file)
    {
        try
        {
            using var handle = TranscriptTailer.Open(file);
            return FileIdentity.From(handle);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
