using System.Text.Json;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.MinimaxCode;

/// <param name="ParentId"><c>parent_session_id</c> trimmed when it is not blank: the session is a sub-agent.</param>
/// <param name="Workspace"><c>workspace_dir</c> when it is a non-empty string.</param>
/// <param name="Model"><c>extra_data_json.effectiveModel</c> when it is a string (untrimmed; METRICS 4.24 <i>Model</i>).</param>
internal sealed record MinimaxCodeSession(string Id, string? ParentId, string? Workspace, string? Model, long? UpdatedMs);

/// <summary>One <c>local_runtime_message_rows</c> row as METRICS 4.24 reads it; never its content.</summary>
/// <param name="TimeMs"><c>created_at_ms</c>; null when it is no finite number.</param>
/// <param name="Data">Null when <c>data_json</c> is not a text of at most 32 MiB holding one JSON object.</param>
internal readonly record struct MinimaxCodeMessage(
    long Id, string? SessionId, string MsgId, string? TurnId, long? TimeMs, MinimaxCodeData? Data);

/// <summary>One <c>local_runtime_token_usage</c> row with a time.</summary>
internal sealed record MinimaxCodeToken(long Id, string SessionId, string? TurnId, string? Model, long Ts, MinimaxCodeCounts Counts);

/// <summary>One <c>local_runtime_turn_ingress</c> row.</summary>
internal readonly record struct MinimaxCodeIngress(string? TurnId, string? SessionId, string? Status, long? CompletedMs);

/// <summary>
/// A MiniMax Code runtime database, opened read-only with OpenCode's safeguards (METRICS 4.5, 4.24): never written, never given
/// a <c>-wal</c> or <c>-shm</c>. One connection per read, closed right after it.
/// </summary>
internal sealed class MinimaxCodeDatabase : IDisposable
{
    public const int MaxDataBytes = 32 << 20;

    private const double TwoTo63 = 9_223_372_036_854_775_808d;

    private const string MessageColumns =
        "SELECT id, session_id, msg_id, role, turn_id, created_at_ms, CASE WHEN typeof(data_json) = 'text' " +
        "AND length(CAST(data_json AS BLOB)) <= 33554432 THEN data_json END FROM local_runtime_message_rows";

    private const string TokenColumns =
        "SELECT id, session_id, turn_id, model, ts, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens " +
        "FROM local_runtime_token_usage";

    private const string IngressColumns = "SELECT turn_id, session_id, status, completed_at_ms FROM local_runtime_turn_ingress";

    private static readonly string[] SessionRequired = ["session_id", "parent_session_id", "workspace_dir", "extra_data_json", "updated_at_ms"];
    private static readonly string[] MessageRequired = ["id", "session_id", "msg_id", "role", "turn_id", "created_at_ms", "data_json"];
    private static readonly string[] TokenRequired =
        ["id", "session_id", "turn_id", "model", "ts", "input_tokens", "output_tokens", "cache_read_tokens", "cache_write_tokens"];
    private static readonly string[] IngressRequired = ["turn_id", "session_id", "status", "completed_at_ms"];

    private readonly SqliteConnection _connection;

    private MinimaxCodeDatabase(SqliteConnection connection, bool ingress)
    {
        _connection = connection;
        HasIngress = ingress;
    }

    public string Path => _connection.Path;

    /// <summary><c>local_runtime_turn_ingress</c> has the columns read; without it no turn ends by its ingress row.</summary>
    public bool HasIngress { get; }

    /// <exception cref="InvalidDataException">The columns METRICS 4.24 requires are missing (unsupported).</exception>
    /// <exception cref="SqliteException">The file cannot be opened or read as a database.</exception>
    public static MinimaxCodeDatabase Open(string path)
    {
        if (!MinimaxCodePaths.IsRegularFile(path))
        {
            throw new FileNotFoundException("No MiniMax Code database.", path);
        }

        var connection = SqliteReadOnly.Open(path, out _);
        try
        {
            if (!SessionRequired.All(Columns(connection, "local_runtime_sessions").Contains)
                || !MessageRequired.All(Columns(connection, "local_runtime_message_rows").Contains)
                || !TokenRequired.All(Columns(connection, "local_runtime_token_usage").Contains))
            {
                throw new InvalidDataException("Unsupported MiniMax Code database schema.");
            }

            return new MinimaxCodeDatabase(connection, IngressRequired.All(Columns(connection, "local_runtime_turn_ingress").Contains));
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

    public string AgentId(string session) => Path + "#" + session;

    /// <summary>Every session whose id is text, in table order.</summary>
    public List<MinimaxCodeSession> Sessions()
    {
        var sessions = new List<MinimaxCodeSession>();
        using var query = _connection.Prepare(
            "SELECT session_id, parent_session_id, workspace_dir, CASE WHEN typeof(extra_data_json) = 'text' " +
            "AND length(CAST(extra_data_json AS BLOB)) <= 33554432 THEN extra_data_json END, updated_at_ms FROM local_runtime_sessions");
        while (query.Step())
        {
            if (Text(query, 0) is not { } id)
            {
                continue;
            }

            var workspace = Text(query, 2);
            sessions.Add(new MinimaxCodeSession(id, MinimaxCodePaths.Trimmed(Text(query, 1)), workspace is { Length: > 0 } ? workspace : null,
                query.ColumnType(3) == SqliteNative.ColumnText ? EffectiveModel(query.GetUtf8(3)) : null, Ms(query, 4)));
        }

        return sessions;
    }

    public long MaxMessageId() => _connection.ScalarInt64("SELECT max(id) FROM local_runtime_message_rows") ?? 0;

    public long MaxTokenId() => _connection.ScalarInt64("SELECT max(id) FROM local_runtime_token_usage") ?? 0;

    /// <summary>The message rows above <paramref name="id"/>, in <c>id</c> order.</summary>
    public List<MinimaxCodeMessage> MessagesAfter(long id) => Messages(MessageColumns + " WHERE id > ? ORDER BY id", id);

    /// <summary>The token rows above <paramref name="id"/> that have a time, in <c>id</c> order.</summary>
    public List<MinimaxCodeToken> TokensAfter(long id)
    {
        using var query = _connection.Prepare(TokenColumns + " WHERE id > ? ORDER BY id");
        query.Bind(1, id);
        var tokens = new List<MinimaxCodeToken>();
        while (query.Step())
        {
            if (Token(query) is { } token)
            {
                tokens.Add(token);
            }
        }

        return tokens;
    }

    /// <summary>The message rows with these ids (the pending rows read again), in <c>id</c> order.</summary>
    public List<MinimaxCodeMessage> MessagesWithIds(IEnumerable<long> ids)
    {
        var rows = new List<MinimaxCodeMessage>();
        using var query = _connection.Prepare(MessageColumns + " WHERE id = ?");
        foreach (var id in ids.Order())
        {
            query.Bind(1, id);
            while (query.Step())
            {
                rows.Add(Row(query));
            }

            query.Reset();
        }

        return rows;
    }

    /// <summary>Every message row of the given sessions in <c>id</c> order, one indexed query per session.</summary>
    public List<MinimaxCodeMessage> MessagesOfSessions(IEnumerable<string> sessions)
    {
        var rows = new List<MinimaxCodeMessage>();
        using var query = _connection.Prepare(MessageColumns + " WHERE session_id = ? ORDER BY id");
        foreach (var session in sessions)
        {
            query.Bind(1, session);
            while (query.Step())
            {
                rows.Add(Row(query));
            }

            query.Reset();
        }

        rows.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        return rows;
    }

    /// <summary>Every token row with a time of the given sessions, in <c>id</c> order.</summary>
    public List<MinimaxCodeToken> TokensOfSessions(IEnumerable<string> sessions)
    {
        var tokens = new List<MinimaxCodeToken>();
        using var query = _connection.Prepare(TokenColumns + " WHERE session_id = ?");
        foreach (var session in sessions)
        {
            query.Bind(1, session);
            while (query.Step())
            {
                if (Token(query) is { } token)
                {
                    tokens.Add(token);
                }
            }

            query.Reset();
        }

        tokens.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        return tokens;
    }

    /// <summary>The ingress rows of the given sessions: one scan of the table, whose rows are few (one per turn).</summary>
    public List<MinimaxCodeIngress> IngressOfSessions(IReadOnlySet<string> sessions)
    {
        var rows = new List<MinimaxCodeIngress>();
        if (!HasIngress || sessions.Count == 0)
        {
            return rows;
        }

        using var query = _connection.Prepare(IngressColumns);
        while (query.Step())
        {
            if (Text(query, 1) is { } session && sessions.Contains(session))
            {
                rows.Add(new MinimaxCodeIngress(Text(query, 0), session, Text(query, 2), Ms(query, 3)));
            }
        }

        return rows;
    }

    /// <summary>The <c>status</c> of each of these turns that has an ingress row.</summary>
    public Dictionary<string, string?> IngressStatus(IEnumerable<string> turns)
    {
        var status = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!HasIngress)
        {
            return status;
        }

        using var query = _connection.Prepare("SELECT status FROM local_runtime_turn_ingress WHERE turn_id = ?");
        foreach (var turn in turns.Distinct(StringComparer.Ordinal))
        {
            query.Bind(1, turn);
            if (query.Step())
            {
                status[turn] = Text(query, 0);
            }

            query.Reset();
        }

        return status;
    }

    /// <summary>
    /// The session of the lowest <c>id</c> of every <c>msg_id</c> that more than one row holds (a fork's copies, METRICS 4.24): the
    /// session that owns it. Reads the table's index, not its rows.
    /// </summary>
    public Dictionary<string, string> SharedMessageOwners()
    {
        var owners = new Dictionary<string, (long Id, string Session)>(StringComparer.Ordinal);
        using var query = _connection.Prepare(
            "SELECT id, msg_id, session_id FROM local_runtime_message_rows WHERE msg_id IN " +
            "(SELECT msg_id FROM local_runtime_message_rows GROUP BY msg_id HAVING count(*) > 1)");
        while (query.Step())
        {
            Collect(query, owners);
        }

        return owners.ToDictionary(pair => pair.Key, pair => pair.Value.Session, StringComparer.Ordinal);
    }

    /// <summary>The session of the lowest <c>id</c> holding each of these message ids.</summary>
    public Dictionary<string, string> MessageOwners(IReadOnlyCollection<string> msgIds)
    {
        var owners = new Dictionary<string, (long Id, string Session)>(StringComparer.Ordinal);
        foreach (var chunk in msgIds.Distinct(StringComparer.Ordinal).Chunk(200))
        {
            var marks = string.Join(", ", Enumerable.Repeat("?", chunk.Length));
            using var query = _connection.Prepare("SELECT id, msg_id, session_id FROM local_runtime_message_rows WHERE msg_id IN (" + marks + ")");
            for (var i = 0; i < chunk.Length; i++)
            {
                query.Bind(i + 1, chunk[i]);
            }

            while (query.Step())
            {
                Collect(query, owners);
            }
        }

        return owners.ToDictionary(pair => pair.Key, pair => pair.Value.Session, StringComparer.Ordinal);
    }

    /// <summary>
    /// Each session's history identity (METRICS 4.24 <i>History</i>): the count and highest <c>id</c> of its message rows and of its
    /// token rows. Reads no row content.
    /// </summary>
    public Dictionary<string, (long Messages, long MaxMessage, long Tokens, long MaxToken)> RowStats()
    {
        var stats = new Dictionary<string, (long, long, long, long)>(StringComparer.Ordinal);
        using (var messages = _connection.Prepare("SELECT session_id, count(*), max(id) FROM local_runtime_message_rows GROUP BY session_id"))
        {
            while (messages.Step())
            {
                if (Text(messages, 0) is { } id)
                {
                    stats[id] = (messages.GetInt64(1), messages.GetInt64(2), 0, 0);
                }
            }
        }

        using var tokens = _connection.Prepare("SELECT session_id, count(*), max(id) FROM local_runtime_token_usage GROUP BY session_id");
        while (tokens.Step())
        {
            if (Text(tokens, 0) is { } id)
            {
                var (count, max, _, _) = stats.GetValueOrDefault(id);
                stats[id] = (count, max, tokens.GetInt64(1), tokens.GetInt64(2));
            }
        }

        return stats;
    }

    public void Dispose() => _connection.Dispose();

    private List<MinimaxCodeMessage> Messages(string sql, long after)
    {
        using var query = _connection.Prepare(sql);
        query.Bind(1, after);
        var rows = new List<MinimaxCodeMessage>();
        while (query.Step())
        {
            rows.Add(Row(query));
        }

        return rows;
    }

    private static void Collect(SqliteStatement query, Dictionary<string, (long Id, string Session)> owners)
    {
        if (query.GetString(1) is not { } msgId || Text(query, 2) is not { } session)
        {
            return;
        }

        var id = query.GetInt64(0);
        if (!owners.TryGetValue(msgId, out var known) || id < known.Id)
        {
            owners[msgId] = (id, session);
        }
    }

    private static MinimaxCodeMessage Row(SqliteStatement query)
    {
        var role = Text(query, 3);
        var data = query.ColumnType(6) == SqliteNative.ColumnText ? MinimaxCodeData.Parse(query.GetUtf8(6), role) : null;
        return new MinimaxCodeMessage(query.GetInt64(0), Text(query, 1), query.GetString(2) ?? string.Empty,
            query.IsNull(4) ? null : query.GetString(4), Ms(query, 5), data);
    }

    private static MinimaxCodeToken? Token(SqliteStatement query)
    {
        if (Text(query, 1) is not { } session || Ms(query, 4) is not { } ts)
        {
            return null;
        }

        return new MinimaxCodeToken(query.GetInt64(0), session, query.IsNull(2) ? null : query.GetString(2), Text(query, 3), ts,
            new MinimaxCodeCounts(Count(query, 5), Count(query, 6), Count(query, 7), Count(query, 8)));
    }

    /// <summary>A text value as written; null for any other type.</summary>
    internal static string? Text(SqliteStatement query, int column) =>
        query.ColumnType(column) == SqliteNative.ColumnText ? query.GetString(column) : null;

    /// <summary>Unix milliseconds: an integer, or a finite real truncated and saturated (METRICS 3.6); null otherwise.</summary>
    internal static long? Ms(SqliteStatement query, int column)
    {
        switch (query.ColumnType(column))
        {
            case SqliteNative.ColumnInteger:
                return query.GetInt64(column);
            case SqliteNative.ColumnFloat:
            {
                var value = query.GetDouble(column);
                return !double.IsFinite(value) ? null : value >= TwoTo63 ? long.MaxValue : value <= -TwoTo63 ? long.MinValue : (long)Math.Truncate(value);
            }

            default:
                return null;
        }
    }

    /// <summary>A token value (METRICS 3.2): an integer or a real truncated and clamped; anything else 0.</summary>
    internal static long Count(SqliteStatement query, int column)
    {
        switch (query.ColumnType(column))
        {
            case SqliteNative.ColumnInteger:
                return TokenCounts.Clamp(query.GetInt64(column));
            case SqliteNative.ColumnFloat:
            {
                var value = query.GetDouble(column);
                return double.IsNaN(value) || value <= 0 ? 0 : value >= TokenCounts.MaxValue ? TokenCounts.MaxValue : (long)value;
            }

            default:
                return 0;
        }
    }

    /// <summary><c>effectiveModel</c> of the session's extra data when it is one JSON object and the member a string.</summary>
    private static string? EffectiveModel(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, JsonScan.Options);
        string? model = null;
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var wanted = reader.ValueTextEquals("effectiveModel"u8);
                reader.Read();
                if (wanted)
                {
                    model = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                }

                JsonScan.SkipValue(ref reader);
            }

            return reader.Read() ? null : model;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static HashSet<string> Columns(SqliteConnection connection, string table)
    {
        using var query = connection.Prepare("SELECT name FROM pragma_table_info(?)");
        query.Bind(1, table);
        var columns = new HashSet<string>(StringComparer.Ordinal);
        while (query.Step())
        {
            if (query.GetString(0) is { } name)
            {
                columns.Add(name);
            }
        }

        return columns;
    }
}
