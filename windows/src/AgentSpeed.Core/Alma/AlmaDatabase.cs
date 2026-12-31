using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

internal readonly record struct AlmaCursor(long Step, long Usage, long Aux, HashSet<string>? Totals = null);

internal sealed record AlmaRow(string SessionId, string? ParentId, string? Directory, string? Model,
    long TimeMs, bool Running, ParsedResponse? Response);

/// <summary>Alma desktop (METRICS 4.25). One statement gives a single snapshot across all ledgers.</summary>
internal sealed class AlmaDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly string _path;

    public static string DatabasePath(string root) => Path.GetFileName(root).Equals("chat_threads.db", StringComparison.OrdinalIgnoreCase)
        ? root : Path.Combine(root, "chat_threads.db");

    private AlmaDatabase(string path)
    {
        _path = path;
        if (File.Exists(path + "-wal") && !File.Exists(path + "-shm"))
        {
            throw new IOException("Alma WAL index not ready.");
        }

        _connection = SqliteReadOnly.Open(path, out _);
    }

    public static AlmaDatabase Open(string path) => new(path);

    public void Dispose() => _connection.Dispose();

    // Trace headers can change in place; only the three append streams have watermarks.
    public (List<AlmaRow> Rows, AlmaCursor Cursor) Read(long sinceMs = 0, AlmaCursor after = default,
        CancellationToken cancellationToken = default)
    {
        using var rows = _connection.Prepare(Events);
        rows.Bind(1, sinceMs).Bind(2, after.Step).Bind(3, after.Usage).Bind(4, after.Aux);
        var result = new List<AlmaRow>();
        var totals = new HashSet<string>(after.Totals ?? [], StringComparer.Ordinal);
        var next = after with { Totals = totals };
        while (rows.Step())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = rows.GetString(0);
            var cursor = rows.GetInt64(1);
            next = kind switch
            {
                "step" => next with { Step = Math.Max(next.Step, cursor) },
                "usage" => next with { Usage = Math.Max(next.Usage, cursor) },
                "aux" => next with { Aux = Math.Max(next.Aux, cursor) },
                _ => next,
            };
            if (rows.GetString(2) is not { Length: > 0 } id || rows.GetString(3) is not { Length: > 0 } thread
                || !Rfc3339.TryParseUnixMs(rows.GetUtf8(5), out var end))
            {
                continue;
            }

            var raw = rows.GetString(4) ?? string.Empty;
            var name = raw[(raw.LastIndexOf(':') + 1)..].Trim();
            var model = name.Length == 0 ? null : name;
            long Count(int column) => rows.ColumnType(column) is SqliteNative.ColumnInteger or SqliteNative.ColumnFloat
                ? TokenCounts.Clamp(rows.GetInt64(column)) : 0;

            var input = Count(7);
            var output = Count(8);
            var cached = Math.Min(input, Count(9));
            ParsedResponse? response = null;
            if (kind != "running" && input + output > 0 && (kind != "trace" || (!rows.IsNull(7) && totals.Add(id))))
            {
                var duration = rows.ColumnType(6) == SqliteNative.ColumnInteger ? rows.GetInt64(6) : 0;
                long? start = duration is > 0 and <= 900_000 ? end - duration : null;
                var tokens = new TokenCounts(input, cached, Math.Min(input - cached, Count(10)), output, Math.Min(output, Count(11)));
                response = new ParsedResponse("alma:" + kind + ":" + id, SourceKind.Alma, _path + "#" + thread, model, start, end, tokens);
            }

            result.Add(new AlmaRow(thread, rows.GetString(13), rows.GetString(12), model, end, kind == "running", response));
        }

        return (result, next);
    }

    private const string Events = """
        WITH cutoff AS (SELECT coalesce(strftime('%Y-%m-%dT%H:%M:%fZ', ?1/1000.0, 'unixepoch'), '') AS stamp),
        acp AS (SELECT lower(id) AS id FROM providers WHERE lower(type)='acp'
                UNION SELECT lower(name) FROM providers WHERE lower(type)='acp' AND name<>''),
        events(kind, cursor, id, thread, model, provider, stamp, duration, input, output, cached, written, reasoning) AS (
            SELECT 'step', s.rowid, s.id, t.thread_id, t.model, t.provider_id, s.created_at,
                   CASE WHEN s.step_type='call_llm' AND s.tool_call_count=0 THEN s.duration_ms END,
                   s.input_tokens, s.output_tokens, s.cached_input_tokens, s.cache_write_input_tokens, s.reasoning_tokens
            FROM agent_op_trace_steps s JOIN agent_op_traces t ON t.id=s.op_id
            WHERE s.rowid>?2 AND s.created_at >= (SELECT stamp FROM cutoff)
            UNION ALL
            SELECT CASE WHEN status='running' THEN 'running' ELSE 'trace' END, 0, id, thread_id, model, provider_id,
                   CASE WHEN status='running' THEN updated_at ELSE ended_at END, NULL,
                   CASE WHEN status<>'running' AND NOT EXISTS (SELECT 1 FROM agent_op_trace_steps WHERE op_id=t.id)
                        THEN input_tokens END, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
            FROM agent_op_traces t WHERE status='running' OR ended_at >= (SELECT stamp FROM cutoff)
            UNION ALL
            SELECT 'usage', u.rowid, id, thread_id, model, provider_id, timestamp, NULL,
                   input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
            FROM usage_records u WHERE u.rowid>?3 AND timestamp >= (SELECT stamp FROM cutoff)
              AND NOT EXISTS (SELECT 1 FROM agent_op_traces WHERE message_id=u.message_id)
            UNION ALL
            SELECT 'aux', rowid, id, thread_id, model, provider_id, timestamp, NULL,
                   input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
            FROM aux_usage_records WHERE rowid>?4 AND timestamp >= (SELECT stamp FROM cutoff)
              AND purpose NOT IN ('subagent','turn')
        ),
        candidates AS (
            SELECT *, lower(trim(coalesce(provider,''))) AS p, lower(trim(coalesce(model,''))) AS m FROM events
        )
        SELECT kind, cursor, e.id, coalesce(nullif(thread,''),'@aux'), e.model, stamp, duration, input, output, cached, written, reasoning,
               w.path, nullif(c.parent_thread_id,'')
        FROM candidates e LEFT JOIN chat_threads c ON c.id=e.thread LEFT JOIN workspaces w ON w.id=c.workspace_id
        WHERE p NOT IN (SELECT id FROM acp WHERE id IS NOT NULL)
          AND substr(m,1,instr(m||':',':')-1) NOT IN (SELECT id FROM acp WHERE id IS NOT NULL)
          AND ':'||p||':'||m||':' NOT LIKE '%-acp:%'
          AND ':'||p||':'||m||':' NOT LIKE '%:acp-%'
          AND ':'||p||':'||m||':' NOT LIKE '%:acp:%'
        ORDER BY stamp, kind='running', kind, e.id
        """;
}
