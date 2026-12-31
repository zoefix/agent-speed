using System.Globalization;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

/// <summary>What one read of a database changed.</summary>
internal sealed class AlmaUpdate
{
    /// <summary>Upserts in time order; a key again replaces the stored response (METRICS 4.4). Completion: the key's first emission.</summary>
    public List<(ParsedResponse Response, bool Completion)> Responses { get; } = [];

    /// <summary>Agent id → state, for agents whose state may have changed.</summary>
    public Dictionary<string, AlmaAgent> Agents { get; } = new(StringComparer.Ordinal);

    public List<string> Removed { get; } = [];

    /// <summary>A startup read (the database is new, replaced or its rows moved): it counts but raises no live event.</summary>
    public bool Seeded { get; set; }

    public bool Changed => Responses.Count > 0 || Agents.Count > 0 || Removed.Count > 0;
}

internal enum AlmaStatus : byte
{
    Missing,
    Ready,
    Unsupported,
    Unreadable,
}

/// <summary>
/// The live state of one Alma database (METRICS 4.25 <i>Reading</i>): at startup the rows since <c>todayStartMs − 15 min</c>; then the rows
/// above the ones seen, the ops of new steps and the ops of agents that are not idle. When a <c>rowid</c> no longer names the row seen
/// there, the startup read again. Not thread-safe: owned by the monitor thread.
/// </summary>
/// <param name="claims">Shared with the source's other databases: a thread or run an earlier one reads is skipped here (METRICS 2.1).</param>
/// <param name="position">This database's position in the list, its claim owner.</param>
internal sealed class AlmaReader(string path, SessionClaims claims, int position, IDeduper deduper)
{
    private readonly Dictionary<string, AlmaPosition> _newest = new(StringComparer.Ordinal);
    private AlmaAgents _agents = new(path);
    private AntigravityStamp? _stamp;
    private FileIdentity? _identity;

    public string Path { get; } = path;

    public AlmaStatus Status { get; private set; } = AlmaStatus.Missing;

    public bool Exists => Status != AlmaStatus.Missing;

    public long DatabaseBytes => _stamp?.Length ?? 0;

    public int MalformedRows => _agents.MalformedRows;

    public IEnumerable<string> AgentIds => _agents.AgentIds;

    public IEnumerable<AlmaAgent> Agents => _agents.Agents;

    public int ActiveSessionCount(long todayStartMs) => _agents.ActiveSessionCount(todayStartMs);

    public void Release() => claims.ReleaseAll(position);

    /// <summary>
    /// Reads what changed; null when nothing did. Another file at the path is read again like at startup, one that only shrank is the
    /// same database: Alma returns free pages to the disk whenever it is idle.
    /// </summary>
    public AlmaUpdate? Refresh(long todayStartMs)
    {
        if (!LocationPaths.IsRegularFile(Path))
        {
            if (!Exists)
            {
                return null;
            }

            var gone = new AlmaUpdate();
            gone.Removed.AddRange(AgentIds);
            Reset();
            Status = AlmaStatus.Missing;
            return gone;
        }

        var stamp = AntigravityStamp.Of(Path);
        var identity = ReadIdentity(Path);
        if (stamp == _stamp && identity == _identity && Status is AlmaStatus.Ready or AlmaStatus.Unsupported)
        {
            return null;
        }

        var update = new AlmaUpdate();
        if (_identity is { } before && identity is { } after && before != after)
        {
            update.Removed.AddRange(AgentIds);
            Reset();
        }

        try
        {
            using var database = AlmaDatabase.Open(Path);
            var (read, newest, seeded) = database.Snapshot(() => Fetch(database, todayStartMs - Monitoring.MonitorCore.BacklogWindowMs));
            foreach (var (table, row) in newest)
            {
                _newest[table] = row;
            }

            update.Seeded = seeded;
            Apply(read, update);
            (Status, _stamp, _identity) = (AlmaStatus.Ready, stamp, identity);
        }
        catch (InvalidDataException)
        {
            (Status, _stamp, _identity) = (AlmaStatus.Unsupported, stamp, identity);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Nothing changed; the next check tries again.
            Status = AlmaStatus.Unreadable;
        }

        // Removed agents read again in the same pass stay.
        update.Removed.RemoveAll(update.Agents.ContainsKey);
        return update;
    }

    private (AlmaRead Read, List<(string Table, AlmaPosition Row)> Newest, bool Seeded) Fetch(AlmaDatabase database, long sinceMs)
    {
        var seeding = _newest.Count == 0 || _newest.Any(seen => !database.Holds(seen.Key, seen.Value));
        var date = DateTime.UnixEpoch.AddMilliseconds(sinceMs).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        AlmaSelection Rows(string table) => seeding ? new AlmaSelection(From: date) : new AlmaSelection(After: _newest[table].RowId);

        // The date is below every time of its day; a row without a valid time is read too, it counts as malformed.
        bool IsWanted(long? ms) => !seeding || ms is not { } time || time >= sinceMs;

        var steps = database.StepRows(Rows(AlmaDatabase.Steps)).FindAll(s => IsWanted(s.CreatedMs));
        var ops = database.OpRows(Rows(AlmaDatabase.Ops)).FindAll(o => IsWanted(o.StartedMs));
        var rows = database.AuxRows(Rows(AlmaDatabase.Aux)).Concat(database.UsageRows(Rows(AlmaDatabase.Usage))).Where(r => IsWanted(r.TimeMs)).ToList();
        ops.AddRange(database.OpsWithIds(steps.Select(s => s.Op).Concat(seeding ? [] : _agents.BusyOps)
            .Except(ops.Select(o => o.Id), StringComparer.Ordinal).ToList()));
        var threads = database.ReadThreads(ops.Select(o => o.Thread).OfType<string>().Distinct(StringComparer.Ordinal));
        return (new AlmaRead(ops, steps, rows, threads, database.ReadProviders()),
            [.. AlmaDatabase.RowTables.Select(table => (table, database.Newest(table)))], seeding);
    }

    private void Apply(AlmaRead read, AlmaUpdate update)
    {
        var (calls, touched) = _agents.Apply(read, name => claims.Claim(name, position));
        foreach (var call in calls)
        {
            var completion = deduper.TryClaim(call.Key, Path, out var owner);
            if (completion || string.Equals(owner, Path, StringComparison.Ordinal))
            {
                update.Responses.Add((call, completion));
            }
        }

        foreach (var agent in touched.Select(_agents.Agent))
        {
            update.Agents[agent.Id] = agent;
        }
    }

    private void Reset()
    {
        Release();
        _agents = new AlmaAgents(Path);
        _newest.Clear();
        _stamp = null;
        _identity = null;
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
