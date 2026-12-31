using System.Text.Json;
using AgentSpeed.Core.Harnesses;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

/// <summary>
/// Alma's chat database, opened read-only with OpenCode's safeguards (METRICS 4.5, 4.25): never written, never given a <c>-wal</c> or
/// <c>-shm</c>. One connection per read, closed right after it. It can reach a gigabyte and also holds messages, titles and API keys:
/// only the columns named here are read, by <c>rowid</c>, by id or by an indexed time.
/// </summary>
internal sealed class AlmaDatabase : IDisposable
{
    public const string Ops = "agent_op_traces";
    public const string Steps = "agent_op_trace_steps";
    public const string Aux = "aux_usage_records";
    public const string Usage = "usage_records";

    private const string Providers = "providers";
    private const string Threads = "chat_threads";
    private const string Workspaces = "workspaces";
    private const int MaxMetadataBytes = 1 << 20;

    private const string Counts = "r.input_tokens, r.output_tokens, r.cached_input_tokens, r.cache_write_input_tokens, r.reasoning_tokens";

    private const string OpColumns = "SELECT r.rowid, r.id, r.thread_id, r.surface, r.model, r.provider_id, r.status, r.step_count, " + Counts +
        ", r.started_at, r.ended_at, r.updated_at FROM agent_op_traces r";

    private const string StepColumns = "SELECT r.rowid, r.id, r.op_id, r.step_type, " + Counts +
        ", r.duration_ms, r.created_at FROM agent_op_trace_steps r";

    private const string AuxColumns = "SELECT r.rowid, r.id, r.thread_id, r.model, " + Counts +
        ", r.timestamp, NULL, r.purpose FROM aux_usage_records r";

    private const string UsageColumns = "SELECT r.rowid, r.id, r.thread_id, r.model, " + Counts +
        ", r.timestamp, r.created_at, 'turn' FROM usage_records r";

    /// <summary>A usage row whose message has an op repeats that op's steps.</summary>
    private const string WithoutOp = "NOT EXISTS (SELECT 1 FROM agent_op_traces o WHERE o.id = 'op_' || r.message_id)";

    private static readonly string[] CountNames =
        ["input_tokens", "output_tokens", "cached_input_tokens", "cache_write_input_tokens", "reasoning_tokens"];

    private static readonly (string Table, string[] Columns)[] Schema =
    [
        (Ops, ["id", "message_id", "thread_id", "surface", "model", "provider_id", "status", "step_count", .. CountNames, "started_at", "ended_at",
            "updated_at"]),
        (Steps, ["id", "op_id", "step_type", .. CountNames, "duration_ms", "created_at"]),
        (Aux, ["id", "purpose", "model", "thread_id", .. CountNames, "timestamp"]),
        (Usage, ["id", "message_id", "thread_id", "model", .. CountNames, "timestamp", "created_at"]),
        (Providers, ["id", "type"]),
        (Threads, ["id", "workspace_id", "metadata"]),
        (Workspaces, ["id", "path", "is_temporary"]),
    ];

    private readonly SqliteConnection _connection;

    /// <summary>The tables that have the columns above; any other is read as empty.</summary>
    private readonly HashSet<string> _present;

    private AlmaDatabase(SqliteConnection connection, HashSet<string> present)
    {
        _connection = connection;
        _present = present;
    }

    /// <summary>The tables whose rows count, read by <c>rowid</c> while running.</summary>
    public static IReadOnlyList<string> RowTables { get; } = [Ops, Steps, Aux, Usage];

    public string Path => _connection.Path;

    /// <exception cref="InvalidDataException">The trace tables METRICS 4.25 requires are missing (unsupported).</exception>
    /// <exception cref="SqliteException">The file cannot be opened or read as a database.</exception>
    public static AlmaDatabase Open(string path)
    {
        if (!Locations.LocationPaths.IsRegularFile(path))
        {
            throw new FileNotFoundException("No Alma database.", path);
        }

        var connection = SqliteReadOnly.Open(path, out _);
        try
        {
            var present = Schema.Where(t => t.Columns.All(MinimaxCodeDatabase.Columns(connection, t.Table).Contains)).Select(t => t.Table)
                .ToHashSet(StringComparer.Ordinal);
            return present.Contains(Ops) && present.Contains(Steps)
                ? new AlmaDatabase(connection, present)
                : throw new InvalidDataException("Unsupported Alma database schema.");
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Runs <paramref name="body"/> in one read transaction, so every table comes from one snapshot.</summary>
    public T Snapshot<T>(Func<T> body)
    {
        _connection.Execute("BEGIN");
        try
        {
            return body();
        }
        finally
        {
            try
            {
                _connection.Execute("COMMIT");
            }
            catch (SqliteException)
            {
            }
        }
    }

    public void Dispose() => _connection.Dispose();

    // Ops and steps

    public List<AlmaOp> OpRows(AlmaSelection rows)
    {
        using var query = Select(OpColumns, "started_at", rows);
        return All(query, Op);
    }

    /// <summary>The ops with these ids that exist.</summary>
    public List<AlmaOp> OpsWithIds(IEnumerable<string> ids)
    {
        using var query = _connection.Prepare(OpColumns + " WHERE r.id = ?1");
        return [.. ids.SelectMany(id =>
        {
            query.Bind(1, id);
            var found = All(query, Op);
            query.Reset();
            return found;
        })];
    }

    public List<AlmaStep> StepRows(AlmaSelection rows)
    {
        using var query = Select(StepColumns, "created_at", rows);
        return All(query, Step);
    }

    /// <summary>Every step of each of these ops, by op.</summary>
    public Dictionary<string, List<AlmaStep>> StepsOf(IEnumerable<string> ops)
    {
        using var query = _connection.Prepare(StepColumns + " WHERE r.op_id = ?1 ORDER BY r.rowid");
        var steps = new Dictionary<string, List<AlmaStep>>(StringComparer.Ordinal);
        foreach (var op in ops)
        {
            query.Bind(1, op);
            steps[op] = All(query, Step);
            query.Reset();
        }

        return steps;
    }

    private static AlmaOp? Op(SqliteStatement row)
    {
        if (MinimaxCodeDatabase.Text(row, 1) is not { } id)
        {
            return null;
        }

        var (started, date) = Time(row, 13);
        return new AlmaOp(row.GetInt64(0), id, Named(row, 2), MinimaxCodeDatabase.Text(row, 3) == "subagent", MinimaxCodeDatabase.Text(row, 4),
            MinimaxCodeDatabase.Text(row, 5), MinimaxCodeDatabase.Text(row, 6) == "running", MinimaxCodeDatabase.Count(row, 7), CountsAt(row, 8),
            started, Time(row, 14).Ms ?? Time(row, 15).Ms, date);
    }

    private static AlmaStep? Step(SqliteStatement row) =>
        MinimaxCodeDatabase.Text(row, 1) is { } id && MinimaxCodeDatabase.Text(row, 2) is { } op
            ? new AlmaStep(row.GetInt64(0), id, op, MinimaxCodeDatabase.Text(row, 3), CountsAt(row, 4), MinimaxCodeDatabase.Ms(row, 9), Time(row, 10).Ms)
            : null;

    // Aux and usage rows

    /// <summary>The aux rows that count: every one but the total of a sub-agent's run, whose requests are steps.</summary>
    public List<AlmaUsageRow> AuxRows(AlmaSelection rows)
    {
        if (!_present.Contains(Aux))
        {
            return [];
        }

        using var query = Select(AuxColumns, "timestamp", rows);
        return UsageOf(query, isReply: false);
    }

    /// <summary>The usage rows whose message has no op.</summary>
    public List<AlmaUsageRow> UsageRows(AlmaSelection rows)
    {
        if (!_present.Contains(Usage))
        {
            return [];
        }

        using var query = Select(UsageColumns, "timestamp", rows, WithoutOp);
        return UsageOf(query, isReply: true);
    }

    private List<AlmaUsageRow> UsageOf(SqliteStatement query, bool isReply)
    {
        var rows = All(query, row =>
        {
            var (time, date) = Time(row, 9);
            return MinimaxCodeDatabase.Text(row, 1) is { } id && MinimaxCodeDatabase.Text(row, 11) is var purpose && purpose != "subagent"
                ? new TimedRow(new AlmaUsageRow(row.GetInt64(0), id, Named(row, 2), MinimaxCodeDatabase.Text(row, 3), CountsAt(row, 4), time,
                    Time(row, 10).Ms, date), purpose == "turn" ? MinimaxCodeDatabase.Text(row, 9) : null)
                : null;
        });
        return [.. rows.Select(r => r.TurnAt is { } at ? r.Row with { Counts = Untraced(r.Row, at, isReply) } : r.Row)];
    }

    /// <param name="TurnAt">A turn total's <c>timestamp</c> as written; null for the call of a row of its own.</param>
    private sealed record TimedRow(AlmaUsageRow Row, string? TurnAt);

    /// <summary>
    /// The part of a turn total that no step holds (METRICS 4.25 <i>Turn totals</i>), against the thread's op that started last, at or
    /// before the total. A usage row counts whole when that op's message has one of its own (another turn), and when it is below the
    /// op's totals (before version 0.4.3005 it held one request); an aux row then adds nothing.
    /// </summary>
    private AlmaCounts Untraced(AlmaUsageRow row, string timestamp, bool isReply)
    {
        if (row.Thread is null)
        {
            return row.Counts;
        }

        using var last = _connection.Prepare("SELECT r.message_id, " + Counts + " FROM agent_op_traces r WHERE r.thread_id = ?1 " +
            "AND r.surface <> 'subagent' AND r.started_at <= ?2 ORDER BY r.started_at DESC, r.rowid DESC LIMIT 1");
        last.Bind(1, row.Thread);
        last.Bind(2, timestamp);
        if (!last.Step() || (isReply && MinimaxCodeDatabase.Text(last, 0) is { } message && HasReply(message)))
        {
            return row.Counts;
        }

        return row.Counts.Minus(CountsAt(last, 1)) ?? (isReply ? row.Counts : default);
    }

    private bool HasReply(string message)
    {
        using var query = _connection.Prepare("SELECT 1 FROM usage_records WHERE message_id = ?1 LIMIT 1");
        query.Bind(1, message);
        return query.Step();
    }

    // Providers and threads

    /// <summary>The providers' ids and types. The table also holds their API keys, which are never selected.</summary>
    public AlmaProviders ReadProviders()
    {
        if (!_present.Contains(Providers))
        {
            return AlmaProviders.None;
        }

        var types = new Dictionary<string, string?>(StringComparer.Ordinal);
        using var query = _connection.Prepare("SELECT id, type FROM providers");
        while (query.Step())
        {
            if (MinimaxCodeDatabase.Text(query, 0) is { } id)
            {
                types[id] = MinimaxCodeDatabase.Text(query, 1);
            }
        }

        return new AlmaProviders(types);
    }

    /// <summary>Each of these threads that still exists: its project's folder (not one Alma made for a chat) and its side chat's parent.</summary>
    public Dictionary<string, AlmaThread> ReadThreads(IEnumerable<string> ids)
    {
        var threads = new Dictionary<string, AlmaThread>(StringComparer.Ordinal);
        if (!_present.Contains(Threads))
        {
            return threads;
        }

        var session = MinimaxCodeDatabase.Columns(_connection, Workspaces).Contains("is_session") ? " AND coalesce(w.is_session, 0) = 0" : string.Empty;
        var folder = _present.Contains(Workspaces)
            ? "(SELECT w.path FROM workspaces w WHERE w.id = t.workspace_id AND coalesce(w.is_temporary, 0) = 0" + session + ")"
            : "NULL";
        using var query = _connection.Prepare("SELECT " + folder + ", CASE WHEN typeof(t.metadata) = 'text' AND length(CAST(t.metadata AS BLOB)) <= " +
            MaxMetadataBytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " THEN t.metadata END FROM chat_threads t WHERE t.id = ?1");
        foreach (var id in ids)
        {
            query.Bind(1, id);
            if (query.Step())
            {
                threads[id] = new AlmaThread(Named(query, 0), query.IsNull(1) ? null : SideParent(query.GetUtf8(1).ToArray()));
            }

            query.Reset();
        }

        return threads;
    }

    /// <summary><c>side.parent</c> of a thread's metadata when it is a string that is not blank; nothing else of it is kept.</summary>
    internal static string? SideParent(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
            var parent = HarnessJson.String(HarnessJson.Get(document.RootElement, "side"), "parent");
            return MinimaxCodePaths.Trimmed(parent) is null ? null : parent;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // Positions and history

    public AlmaPosition Newest(string table)
    {
        if (!_present.Contains(table))
        {
            return default;
        }

        using var query = _connection.Prepare("SELECT rowid, id FROM " + table + " ORDER BY rowid DESC LIMIT 1");
        return query.Step() ? new AlmaPosition(query.GetInt64(0), MinimaxCodeDatabase.Text(query, 1)) : default;
    }

    /// <summary>
    /// The row at a position is still the one seen there: a <c>VACUUM</c> can renumber the rows, and the newest one can be deleted.
    /// </summary>
    public bool Holds(string table, AlmaPosition position)
    {
        if (position.RowId == 0)
        {
            return true;
        }

        if (!_present.Contains(table))
        {
            return false;
        }

        using var query = _connection.Prepare("SELECT id FROM " + table + " WHERE rowid = ?1");
        query.Bind(1, position.RowId);
        return query.Step() && MinimaxCodeDatabase.Text(query, 0) == position.Id;
    }

    /// <summary>The row counts of every UTC date that has a row with a valid time; a step belongs to the date its op started on.</summary>
    public SortedDictionary<string, AlmaDateStats> DateStats()
    {
        var stats = new SortedDictionary<string, AlmaDateStats>(StringComparer.Ordinal);
        var dates = new Dictionary<string, string>(StringComparer.Ordinal);
        void Note(string date, Func<AlmaDateStats, AlmaDateStats> count) => stats[date] = count(stats.GetValueOrDefault(date));

        using (var ops = _connection.Prepare("SELECT id, started_at, step_count FROM agent_op_traces"))
        {
            while (ops.Step())
            {
                if (MinimaxCodeDatabase.Text(ops, 0) is { } id && Time(ops, 1).Date is { } date)
                {
                    dates[id] = date;
                    var steps = MinimaxCodeDatabase.Count(ops, 2);
                    Note(date, s => s with { Ops = s.Ops + 1, StepCount = s.StepCount + steps });
                }
            }
        }

        using (var steps = _connection.Prepare("SELECT op_id, count(*) FROM agent_op_trace_steps GROUP BY op_id"))
        {
            while (steps.Step())
            {
                if (MinimaxCodeDatabase.Text(steps, 0) is { } op && dates.TryGetValue(op, out var date))
                {
                    var rows = steps.GetInt64(1);
                    Note(date, s => s with { Steps = s.Steps + rows });
                }
            }
        }

        foreach (var date in Dates(Aux, "SELECT r.timestamp FROM aux_usage_records r"))
        {
            Note(date, s => s with { Aux = s.Aux + 1 });
        }

        foreach (var date in Dates(Usage, "SELECT r.timestamp FROM usage_records r WHERE " + WithoutOp))
        {
            Note(date, s => s with { Usage = s.Usage + 1 });
        }

        return stats;
    }

    private List<string> Dates(string table, string sql)
    {
        if (!_present.Contains(table))
        {
            return [];
        }

        using var query = _connection.Prepare(sql);
        return All(query, row => Time(row, 0).Date);
    }

    // Values

    private SqliteStatement Select(string columns, string timeColumn, AlmaSelection rows, string? condition = null)
    {
        var range = rows.After is not null ? "r.rowid > ?1" : rows.From is not null ? "r." + timeColumn + " >= ?1" : null;
        var where = string.Join(" AND ", new[] { condition, range }.OfType<string>());
        var query = _connection.Prepare(columns + (where.Length > 0 ? " WHERE " + where : string.Empty) + " ORDER BY r.rowid");
        if (rows.After is { } after)
        {
            query.Bind(1, after);
        }
        else if (rows.From is { } from)
        {
            query.Bind(1, from);
        }

        return query;
    }

    private static List<T> All<T>(SqliteStatement query, Func<SqliteStatement, T?> read)
        where T : class
    {
        var rows = new List<T>();
        while (query.Step())
        {
            if (read(query) is { } row)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private static AlmaCounts CountsAt(SqliteStatement row, int column) => new(
        MinimaxCodeDatabase.Count(row, column), MinimaxCodeDatabase.Count(row, column + 1), MinimaxCodeDatabase.Count(row, column + 2),
        MinimaxCodeDatabase.Count(row, column + 3), MinimaxCodeDatabase.Count(row, column + 4));

    /// <summary>Text that is not blank, as written.</summary>
    private static string? Named(SqliteStatement row, int column) =>
        MinimaxCodeDatabase.Text(row, column) is { } text && MinimaxCodePaths.Trimmed(text) is not null ? text : null;

    /// <summary>A time and its UTC date, the text's first ten characters; both null for anything but a valid timestamp.</summary>
    private static (long? Ms, string? Date) Time(SqliteStatement row, int column) =>
        row.ColumnType(column) == SqliteNative.ColumnText && Rfc3339.TryParseUnixMs(row.GetUtf8(column), out var ms)
            ? (ms, row.GetString(column)![..10])
            : (null, null);
}
