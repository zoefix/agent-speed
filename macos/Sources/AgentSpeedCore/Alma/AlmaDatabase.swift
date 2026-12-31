import Foundation
import SQLite3

/// Alma's `chat_threads.db`, opened read-only (METRICS 4.25): never written, never given a `-wal` or `-shm`, every read
/// one short transaction. Only the columns named here are read: no message, title, preview or key.
final class AlmaDatabase {
    enum OpenError: Error, Equatable {
        /// The trace tables of METRICS 4.25 are absent.
        case unsupported
    }

    /// The tables whose rows are read by `rowid`.
    enum Table: String, CaseIterable {
        case ops = "agent_op_traces"
        case steps = "agent_op_trace_steps"
        case aux = "aux_usage_records"
        case usage = "usage_records"

        fileprivate var timeColumn: String {
            switch self {
            case .ops: "started_at"
            case .steps: "created_at"
            case .aux, .usage: "timestamp"
            }
        }
    }

    /// Which rows of a table a read takes.
    enum Selection {
        /// Those above a `rowid`.
        case after(Int64)
        /// Those from a UTC date (`YYYY-MM-DD`) on, compared as text.
        case since(String)
        case all
    }

    static let maxMetadataBytes = 1 << 20
    private static let countList = """
        r.input_tokens, r.output_tokens, r.cached_input_tokens, r.cache_write_input_tokens, r.reasoning_tokens
        """
    private static let countColumns: Set<String> = ["input_tokens", "output_tokens", "cached_input_tokens",
                                                    "cache_write_input_tokens", "reasoning_tokens"]
    private static let columns: [String: Set<String>] = [
        Table.ops.rawValue: countColumns.union(["id", "message_id", "thread_id", "surface", "model", "provider_id", "status",
                                                "step_count", "started_at", "ended_at", "updated_at"]),
        Table.steps.rawValue: countColumns.union(["id", "op_id", "step_type", "duration_ms", "created_at"]),
        Table.aux.rawValue: countColumns.union(["id", "purpose", "model", "thread_id", "timestamp"]),
        Table.usage.rawValue: countColumns.union(["id", "message_id", "thread_id", "model", "timestamp", "created_at"]),
        "providers": ["id", "type"],
        "chat_threads": ["id", "workspace_id", "metadata"],
        "workspaces": ["id", "path", "is_temporary"],
    ]

    let path: String
    private let connection: SQLiteConnection
    /// The tables that have the columns above.
    private let present: Set<String>
    private let marksSessionFolders: Bool

    init(path: String) throws {
        guard DevinPaths.isRegularFile(path) else { throw OpencodeDatabase.OpenError.missing }
        self.path = path
        let mode: SQLiteConnection.Mode = FileStat.stat(path + "-wal") == nil && OpencodeDatabase.headerSaysWAL(path)
            ? .immutable : .readOnly
        let connection = try SQLiteConnection(path: path, mode: mode)
        self.connection = connection
        var present: Set<String> = []
        for (table, columns) in Self.columns {
            let found = try MinimaxDatabase.columns(of: table, in: connection)
            if columns.isSubset(of: found) { present.insert(table) }
        }
        self.present = present
        marksSessionFolders = try MinimaxDatabase.columns(of: "workspaces", in: connection).contains("is_session")
        guard present.contains(Table.ops.rawValue), present.contains(Table.steps.rawValue) else { throw OpenError.unsupported }
    }

    /// Runs `body` in one read transaction, so every table comes from one snapshot.
    func snapshot<T>(_ body: () throws -> T) throws -> T {
        try connection.execute("BEGIN")
        defer { try? connection.execute("COMMIT") }
        return try body()
    }

    func has(_ table: Table) -> Bool { present.contains(table.rawValue) }

    // MARK: - Ops and steps

    private static let opSelect = """
        SELECT r.rowid, r.id, r.thread_id, r.surface, r.model, r.provider_id, r.status, r.step_count, \(countList),
               r.started_at, r.ended_at, r.updated_at
        """

    func ops(_ selection: Selection) throws -> [Op] {
        var ops: [Op] = []
        try query(Self.opSelect, .ops, selection).forEachRow { row in
            if let op = Self.op(row) { ops.append(op) }
        }
        return ops
    }

    /// The ops of these ids that exist.
    func ops(ids: some Sequence<String>) throws -> [Op] {
        let query = try connection.prepare(Self.opSelect + " FROM agent_op_traces r WHERE r.id = ?1")
        var ops: [Op] = []
        for id in ids {
            query.bind(1, id)
            try query.forEachRow { row in
                if let op = Self.op(row) { ops.append(op) }
            }
        }
        return ops
    }

    private static func op(_ row: SQLiteStatement) -> Op? {
        guard let id = MinimaxDatabase.text(row, 1) else { return nil }
        let started = MinimaxDatabase.text(row, 13)
        let startedMs = started.flatMap { Timestamp.parse($0) }
        return Op(rowId: row.int64(0), id: id, thread: named(row, 2), isSubagent: MinimaxDatabase.text(row, 3) == "subagent",
                  model: MinimaxDatabase.text(row, 4), providerId: MinimaxDatabase.text(row, 5),
                  isRunning: MinimaxDatabase.text(row, 6) == "running", stepCount: MinimaxDatabase.count(row, 7),
                  counts: counts(row, from: 8), startedMs: startedMs, endedMs: time(row, 14) ?? time(row, 15),
                  date: startedMs == nil ? nil : started.map { String($0.prefix(10)) })
    }

    private static let stepSelect = "SELECT r.rowid, r.id, r.op_id, r.step_type, \(countList), r.duration_ms, r.created_at"

    func steps(_ selection: Selection) throws -> [Step] {
        try steps(query(Self.stepSelect, .steps, selection))
    }

    func steps(ofOp op: String) throws -> [Step] {
        let query = try connection.prepare(Self.stepSelect + " FROM agent_op_trace_steps r WHERE r.op_id = ?1 ORDER BY r.rowid")
        query.bind(1, op)
        return try steps(query)
    }

    private func steps(_ query: SQLiteStatement) throws -> [Step] {
        var steps: [Step] = []
        try query.forEachRow { row in
            guard let id = MinimaxDatabase.text(row, 1), let op = MinimaxDatabase.text(row, 2) else { return }
            steps.append(Step(rowId: row.int64(0), id: id, op: op, type: MinimaxDatabase.text(row, 3),
                              counts: Self.counts(row, from: 4), durationMs: MinimaxDatabase.time(row, column: 9),
                              createdMs: Self.time(row, 10)))
        }
        return steps
    }

    // MARK: - Aux and usage rows

    /// The aux rows that count (all but the totals of sub-agent runs), of these UTC dates when given.
    func auxRows(_ selection: Selection, on dates: Set<String>? = nil) throws -> [UsageRow] {
        guard has(.aux) else { return [] }
        return try usageRows(query("SELECT r.rowid, r.id, r.purpose, r.thread_id, r.model, \(Self.countList), r.timestamp", .aux,
                                   selection), isReply: false, dates: dates)
    }

    /// The usage rows whose message has no op, of these UTC dates when given.
    func usageRows(_ selection: Selection, on dates: Set<String>? = nil) throws -> [UsageRow] {
        guard has(.usage) else { return [] }
        return try usageRows(query("""
            SELECT r.rowid, r.id, NULL, r.thread_id, r.model, \(Self.countList), r.timestamp, r.created_at
            """, .usage, selection, also: Self.withoutOp), isReply: true, dates: dates)
    }

    private static let withoutOp = "NOT EXISTS (SELECT 1 FROM agent_op_traces o WHERE o.id = 'op_' || r.message_id)"

    private func usageRows(_ query: SQLiteStatement, isReply: Bool, dates: Set<String>?) throws -> [UsageRow] {
        var rows: [UsageRow] = []
        try query.forEachRow { row in
            guard let id = MinimaxDatabase.text(row, 1) else { return }
            let purpose = isReply ? "turn" : MinimaxDatabase.text(row, 2)
            let text = MinimaxDatabase.text(row, 10)
            let time = text.flatMap { Timestamp.parse($0) }
            let date = time == nil ? nil : text.map { String($0.prefix(10)) }
            if purpose == "subagent" { return }
            if let dates, date.map({ dates.contains($0) }) != true { return }
            let thread = Self.named(row, 3)
            var counts = Self.counts(row, from: 5)
            if purpose == "turn", let text {
                counts = try untraced(counts, thread: thread, timestamp: text, isReply: isReply)
            }
            rows.append(UsageRow(rowId: row.int64(0), id: id, isReply: isReply, thread: thread,
                                 model: MinimaxDatabase.text(row, 4), counts: counts, timeMs: time,
                                 writtenMs: isReply ? Self.time(row, 11) : nil, date: date))
        }
        return rows
    }

    /// The part of a turn total that no step holds (METRICS 4.25 *Turn totals*): against the thread's op that started
    /// last, at or before the total.
    private func untraced(_ total: Counts, thread: String?, timestamp: String, isReply: Bool) throws -> Counts {
        guard let thread, let op = try lastOp(ofThread: thread, at: timestamp) else { return total }
        if isReply, let message = op.message, try hasUsageRow(message: message) { return total }
        return total.subtracting(op.counts) ?? (isReply ? total : Counts())
    }

    private func lastOp(ofThread thread: String, at timestamp: String) throws -> (message: String?, counts: Counts)? {
        let query = try connection.prepare("""
            SELECT r.message_id, \(Self.countList) FROM agent_op_traces r
            WHERE r.thread_id = ?1 AND r.surface <> 'subagent' AND r.started_at <= ?2
            ORDER BY r.started_at DESC, r.rowid DESC LIMIT 1
            """)
        query.bind(1, thread)
        query.bind(2, timestamp)
        defer { query.reset() }
        guard try query.step() else { return nil }
        return (message: MinimaxDatabase.text(query, 0), counts: Self.counts(query, from: 1))
    }

    private func hasUsageRow(message: String) throws -> Bool {
        let query = try connection.prepare("SELECT 1 FROM usage_records WHERE message_id = ?1 LIMIT 1")
        query.bind(1, message)
        defer { query.reset() }
        return try query.step()
    }

    // MARK: - Providers and threads

    func providers() throws -> AlmaProviders {
        var types: [String: String] = [:]
        guard present.contains("providers") else { return AlmaProviders(types: types) }
        try connection.prepare("SELECT id, type FROM providers").forEachRow { row in
            if let id = MinimaxDatabase.text(row, 0) { types[id] = MinimaxDatabase.text(row, 1) }
        }
        return AlmaProviders(types: types)
    }

    /// Each of these threads that still exists.
    func threads(_ ids: some Sequence<String>) throws -> [String: Thread] {
        guard present.contains("chat_threads") else { return [:] }
        let isProject = "coalesce(w.is_temporary, 0) = 0" + (marksSessionFolders ? " AND coalesce(w.is_session, 0) = 0" : "")
        let folder = present.contains("workspaces")
            ? "(SELECT w.path FROM workspaces w WHERE w.id = t.workspace_id AND \(isProject))" : "NULL"
        let query = try connection.prepare("""
            SELECT \(folder),
                   CASE WHEN typeof(t.metadata) = 'text' AND length(CAST(t.metadata AS BLOB)) <= \(Self.maxMetadataBytes)
                        THEN t.metadata END
            FROM chat_threads t WHERE t.id = ?1
            """)
        var threads: [String: Thread] = [:]
        for id in ids {
            query.bind(1, id)
            try query.forEachRow { row in
                threads[id] = Thread(folder: Self.named(row, 0),
                                     sideParent: row.type(1) == SQLITE_TEXT ? row.withText(1, Self.sideParent) : nil)
            }
        }
        return threads
    }

    /// `side.parent` of a thread's metadata, when it is a string that is not blank.
    static func sideParent(_ bytes: UnsafeRawBufferPointer) -> String? {
        var scanner = JSONScanner(bytes)
        var parent: String?
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                guard scanner.key(key, is: "side") else {
                    try scanner.skipValue()
                    continue
                }
                parent = nil
                guard scanner.nextIsObject else {
                    try scanner.skipValue()
                    continue
                }
                try scanner.beginObject()
                while let member = try scanner.nextMember() {
                    if scanner.key(member, is: "parent") {
                        parent = try MinimaxMessage.fullString(&scanner)
                    } else {
                        try scanner.skipValue()
                    }
                }
            }
            try scanner.finish()
        } catch {
            return nil
        }
        return MinimaxPaths.trimmed(parent) == nil ? nil : parent
    }

    // MARK: - Positions and history

    func newest(_ table: Table) throws -> Position {
        guard has(table) else { return Position() }
        let query = try connection.prepare("SELECT rowid, id FROM \(table.rawValue) ORDER BY rowid DESC LIMIT 1")
        defer { query.reset() }
        return try query.step() ? Position(rowId: query.int64(0), id: MinimaxDatabase.text(query, 1)) : Position()
    }

    /// Whether the row at a position is still the one seen there: a `VACUUM` can renumber the rows, and the newest one
    /// can be deleted.
    func holds(_ position: Position, in table: Table) throws -> Bool {
        if position.rowId == 0 { return true }
        guard has(table) else { return false }
        let query = try connection.prepare("SELECT id FROM \(table.rawValue) WHERE rowid = ?1")
        query.bind(1, position.rowId)
        defer { query.reset() }
        return try query.step() && MinimaxDatabase.text(query, 0) == position.id
    }

    /// The row counts of every UTC date.
    func dateStats() throws -> [String: DateStats] {
        var stats: [String: DateStats] = [:]
        func note(_ sql: String, _ body: (inout DateStats, SQLiteStatement) -> Void) throws {
            try connection.prepare(sql).forEachRow { row in
                guard let date = MinimaxDatabase.text(row, 0), Self.isDate(date) else { return }
                body(&stats[date, default: DateStats()], row)
            }
        }
        try note("SELECT substr(started_at, 1, 10), count(*), sum(step_count) FROM agent_op_traces GROUP BY 1") {
            $0.ops = $1.int64(1)
            $0.stepCount = $1.int64(2)
        }
        try note("""
            SELECT substr(o.started_at, 1, 10), count(*) FROM agent_op_trace_steps s
            JOIN agent_op_traces o ON o.id = s.op_id GROUP BY 1
            """) { $0.steps = $1.int64(1) }
        if has(.aux) {
            try note("SELECT substr(timestamp, 1, 10), count(*) FROM aux_usage_records GROUP BY 1") { $0.aux = $1.int64(1) }
        }
        if has(.usage) {
            try note("SELECT substr(r.timestamp, 1, 10), count(*) FROM usage_records r WHERE \(Self.withoutOp) GROUP BY 1") {
                $0.usage = $1.int64(1)
            }
        }
        return stats
    }

    // MARK: - Values

    private func query(_ select: String, _ table: Table, _ selection: Selection, also condition: String? = nil) throws
        -> SQLiteStatement {
        var conditions = condition.map { [$0] } ?? []
        switch selection {
        case .after: conditions.append("r.rowid > ?1")
        case .since: conditions.append("r.\(table.timeColumn) >= ?1")
        case .all: break
        }
        let filter = conditions.isEmpty ? "" : " WHERE " + conditions.joined(separator: " AND ")
        let query = try connection.prepare("\(select) FROM \(table.rawValue) r\(filter) ORDER BY r.rowid")
        switch selection {
        case .after(let rowId): query.bind(1, rowId)
        case .since(let date): query.bind(1, date)
        case .all: break
        }
        return query
    }

    private static func counts(_ row: SQLiteStatement, from first: Int32) -> Counts {
        Counts(input: MinimaxDatabase.count(row, first), output: MinimaxDatabase.count(row, first + 1),
               cached: MinimaxDatabase.count(row, first + 2), cacheWrite: MinimaxDatabase.count(row, first + 3),
               reasoning: MinimaxDatabase.count(row, first + 4))
    }

    /// Text that is not blank, as written.
    private static func named(_ row: SQLiteStatement, _ column: Int32) -> String? {
        MinimaxDatabase.text(row, column).flatMap { MinimaxPaths.trimmed($0) == nil ? nil : $0 }
    }

    private static func time(_ row: SQLiteStatement, _ column: Int32) -> Int64? {
        MinimaxDatabase.text(row, column).flatMap { Timestamp.parse($0) }
    }

    /// `YYYY-MM-DD`, digits only.
    private static func isDate(_ text: String) -> Bool {
        let bytes = Array(text.utf8)
        return bytes.count == 10 && bytes.enumerated().allSatisfy { index, byte in
            index == 4 || index == 7 ? byte == UInt8(ascii: "-") : (UInt8(ascii: "0")...UInt8(ascii: "9")).contains(byte)
        }
    }
}
