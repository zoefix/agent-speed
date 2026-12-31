import Foundation
import SQLite3

/// Alma stores a turn total as well as individual calls. Only the latter are responses.
/// Never select messages, tool arguments, previews, thread names or provider configuration.
enum AlmaDatabase {
    struct Call {
        var record: ResponseRecord
        var toolStart: Int64?
        var responseID: String?
    }

    struct Snapshot {
        var calls: [Call] = []
        var incomplete = Set<SourceKind>()
    }

    static func read(_ path: String, since: Int64?, sources: Set<SourceKind>) throws -> Snapshot {
        let wal = FileStat.lstat(path + "-wal")
        let mode: SQLiteConnection.Mode = wal == nil && OpencodeDatabase.headerSaysWAL(path) ? .immutable : .readOnly
        if let wal, !wal.isRegularFile || FileStat.lstat(path + "-shm")?.isRegularFile != true {
            throw SQLiteError(code: SQLITE_BUSY, message: "Alma WAL not ready")
        }
        let db = try SQLiteConnection(path: path, mode: mode, busyTimeoutMs: 20)
        defer { db.close() }
        try db.execute("PRAGMA trusted_schema = OFF")
        try db.execute("BEGIN")
        // Alma writes UTC ISO dates. Use the indexed text column, then check exact instants below.
        let lower = since.map { Date(timeIntervalSince1970: Double($0) / 1000 - 86400).ISO8601Format() } ?? ""
        var result = Snapshot()
        if sources.contains(.almaSideChat) || sources.contains(.alma) {
            do {
                let steps = try db.prepare("""
                    SELECT s.id, s.thread_id, t.model, s.created_at, s.input_tokens, s.output_tokens,
                           s.cached_input_tokens, s.cache_write_input_tokens, s.reasoning_tokens, s.duration_ms,
                           s.step_type, CASE WHEN json_valid(c.metadata) THEN json_type(c.metadata, '$.sideChat') END,
                           s.provider_response_id
                    FROM agent_op_trace_steps s
                    JOIN agent_op_traces t ON t.id = s.op_id AND t.thread_id = s.thread_id
                    JOIN chat_threads c ON c.id = s.thread_id
                    WHERE s.created_at >= ?1 AND t.surface = 'chat'
                      AND s.step_type IN ('call_llm', 'call_tool')
                      AND s.finish_reason IN ('stop', 'length', 'tool-calls')
                    ORDER BY s.created_at, s.rowid
                    """)
                steps.bind(1, lower)
                try steps.forEachRow { row in
                    let kind: SourceKind = ["object", "true"].contains(row.string(11)) ? .almaSideChat : .alma
                    if sources.contains(kind), let call = parse(row, kind: kind, since: since) { result.calls.append(call) }
                }
            } catch let error as SQLiteError where error.code == SQLITE_ERROR {
                // A schema mismatch in one ledger must not suppress the other.
                result.incomplete.formUnion([.alma, .almaSideChat])
            }
        }
        if sources.contains(.almaTool) {
            do {
                let tables = try db.prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='aux_usage_records'")
                if try tables.step() {
                    let tools = try db.prepare("""
                        SELECT id, thread_id, model, timestamp, input_tokens, output_tokens,
                               cached_input_tokens, cache_write_input_tokens, reasoning_tokens
                        FROM aux_usage_records WHERE timestamp >= ?1 AND purpose = 'tool'
                        """)
                    tools.bind(1, lower)
                    try tools.forEachRow { row in
                        if let call = parse(row, kind: .almaTool, since: since) { result.calls.append(call) }
                    }
                }
            } catch let error as SQLiteError where error.code == SQLITE_ERROR {
                // A schema mismatch in one ledger must not suppress the other.
                result.incomplete.formUnion([.almaTool])
            }
        }
        return result
    }

    private static func parse(_ row: SQLiteStatement, kind: SourceKind, since: Int64?) -> Call? {
        guard let id = row.string(0), !id.isEmpty,
              let date = row.string(3), let end = Timestamp.parse(date), end >= (since ?? 0),
              row.type(4) == SQLITE_INTEGER, row.type(5) == SQLITE_INTEGER,
              row.int64(4) >= 0, row.int64(5) >= 0 else { return nil }
        let input = TokenCount.clamp(row.int64(4))
        let output = TokenCount.clamp(row.int64(5))
        guard input + output > 0 else { return nil }
        let cached = min(input, TokenCount.clamp(row.optionalInt64(6)))
        let usage = TokenUsage(input: input, cachedInput: cached,
                               cacheWriteInput: min(input - cached, TokenCount.clamp(row.optionalInt64(7))),
                               output: output, reasoning: min(output, TokenCount.clamp(row.optionalInt64(8))))
        // Drop the private provider prefix, preserving local model tags (provider:model:tag).
        let name = row.string(2)?.split(separator: ":", maxSplits: 1, omittingEmptySubsequences: false).last
        let model = name?.trimmingCharacters(in: .whitespacesAndNewlines)
        let aux = kind == .almaTool
        let thread = row.string(1) ?? "tools"
        let response = aux ? nil : row.string(12)
        // A provider id may be filled later. It can suppress copies, but must never change a step's key.
        let key = (aux ? "alma:tool:" : "alma:step:") + id
        let duration = aux || row.type(9) != SQLITE_INTEGER ? 0 : row.int64(9)
        let start = (1...ResponseTiming.maxIntervalMs).contains(duration) ? end - duration : nil
        let waits = !aux && row.string(10) == "call_tool"
        let record = ResponseRecord(key: key, source: kind, agentId: kind.rawValue + "#" + thread,
                                    model: model?.isEmpty == false ? model : nil,
                                    startMs: waits ? nil : start, endMs: end, usage: usage)
        return Call(record: record, toolStart: waits ? start : nil, responseID: response)
    }
}
