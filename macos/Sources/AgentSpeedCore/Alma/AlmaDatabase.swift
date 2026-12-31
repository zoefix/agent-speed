import Foundation
import SQLite3

/// METRICS 4.25. One statement reads the trace, ledger and provider rows in the same WAL snapshot.
final class AlmaDatabase {
    struct Cursor {
        var step: Int64 = 0
        var usage: Int64 = 0
        var aux: Int64 = 0
        var totals: Set<String> = []
    }

    struct Row {
        let sessionId: String
        let parent: String?
        let workspace: String?
        let model: String?
        let time: Int64
        let running: Bool
        let record: ResponseRecord?
    }

    static func databasePath(forRoot root: String) -> String {
        let path = root as NSString
        return path.lastPathComponent == "chat_threads.db" ? root : path.appendingPathComponent("chat_threads.db")
    }

    let path: String
    private let query: SQLiteStatement

    init(path: String) throws {
        self.path = path
        guard FileStat.stat(path)?.isRegularFile == true else { throw OpencodeDatabase.OpenError.missing }
        let wal = FileStat.stat(path + "-wal") != nil
        guard !wal || FileStat.stat(path + "-shm") != nil else { throw SQLiteError(code: SQLITE_BUSY, message: "WAL index not ready") }
        query = try SQLiteConnection(path: path, mode: wal ? .readOnly : .immutable).prepare(Self.events)
    }

    func read(sinceMs: Int64? = nil, after cursor: Cursor = Cursor()) throws -> (rows: [Row], cursor: Cursor) {
        query.bind(1, sinceMs)
        query.bind(2, cursor.step)
        query.bind(3, cursor.usage)
        query.bind(4, cursor.aux)
        var next = cursor
        var rows: [Row] = []
        try query.forEachRow { row in
            guard let kind = row.string(0) else { return }
            switch kind {
            case "step": next.step = max(next.step, row.int64(1))
            case "usage": next.usage = max(next.usage, row.int64(1))
            case "aux": next.aux = max(next.aux, row.int64(1))
            default: break // Headers change in place.
            }
            guard let id = row.string(2), !id.isEmpty, let thread = row.string(3), !thread.isEmpty,
                  let end = row.string(5).flatMap(Timestamp.parse) else { return }
            let name = row.string(4)?.components(separatedBy: ":").last?.trimmingCharacters(in: .whitespacesAndNewlines)
            let model = name?.isEmpty == false ? name : nil
            func count(_ column: Int32) -> Int {
                switch row.type(column) {
                case SQLITE_INTEGER, SQLITE_FLOAT: TokenCount.clamp(row.int64(column))
                default: 0
                }
            }
            let input = count(7), output = count(8), cached = min(input, count(9))
            var record: ResponseRecord?
            // A header with NULL input is phase only, even when its aggregate output is nonzero.
            if kind != "running", input + output > 0,
               kind != "trace" || (row.type(7) != SQLITE_NULL && next.totals.insert(id).inserted) {
                let start = row.optionalInt64(6).flatMap { $0 > 0 && $0 <= ResponseTiming.maxIntervalMs ? end - $0 : nil }
                let usage = TokenUsage(input: input, cachedInput: cached, cacheWriteInput: min(input - cached, count(10)),
                                       output: output, reasoning: min(output, count(11)))
                record = ResponseRecord(key: "alma:" + kind + ":" + id, source: .alma, agentId: self.path + "#" + thread,
                                        model: model, startMs: start, endMs: end, usage: usage)
            }
            rows.append(Row(sessionId: thread, parent: row.string(13), workspace: row.string(12), model: model,
                            time: end, running: kind == "running", record: record))
        }
        return (rows, next)
    }

    private static let events = """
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
        """
}
