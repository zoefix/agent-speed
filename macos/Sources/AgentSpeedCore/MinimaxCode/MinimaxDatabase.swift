import Foundation
import SQLite3

/// MiniMax Code's `runtime-state.sqlite`, opened read-only (METRICS 4.24): never written, never given a `-wal` or
/// `-shm`, every read one short transaction.
final class MinimaxDatabase {
    enum OpenError: Error, Equatable {
        /// The tables or columns of METRICS 4.24 are absent.
        case unsupported
    }

    struct Session: Equatable, Sendable {
        var id: String
        /// `parent_session_id` when it is not blank: the session is a sub-agent.
        var parentId: String?
        /// `workspace_dir` when it is non-empty text.
        var workspace: String?
        /// `extra_data_json.effectiveModel` when it is a string, as written.
        var model: String?
        var updatedMs: Int64?
    }

    struct MessageRow: Sendable {
        var id: Int64
        /// Nil when `session_id` is not text.
        var session: String?
        var msgId: String
        var role: String?
        var turn: String?
        /// `created_at_ms`, truncated; nil when it is not a finite number.
        var timeMs: Int64?
        /// Nil for a malformed `data_json`.
        var message: MinimaxMessage?
    }

    struct TokenRow: Sendable {
        var id: Int64
        var session: String?
        var turn: String?
        var model: String?
        /// The step's request start; nil when it is not a finite number.
        var ts: Int64?
        var counts: MinimaxMessage.Counts
    }

    struct IngressRow: Sendable {
        var turn: String
        var session: String
        var status: String?
        var completedMs: Int64?
    }

    /// Per-session statistics of the history identity (METRICS 4.24 *History*).
    struct SessionStats: Equatable, Sendable {
        var messages: Int64 = 0
        var maxMessageId: Int64 = 0
        var tokens: Int64 = 0
        var maxTokenId: Int64 = 0
    }

    static let maxMessageBytes = 32 << 20
    static let sessionColumns: Set<String> = ["session_id", "parent_session_id", "workspace_dir", "extra_data_json",
                                              "updated_at_ms"]
    static let messageColumns: Set<String> = ["id", "session_id", "msg_id", "role", "turn_id", "created_at_ms",
                                              "data_json"]
    static let tokenColumns: Set<String> = ["id", "session_id", "turn_id", "model", "ts", "input_tokens",
                                            "output_tokens", "cache_read_tokens", "cache_write_tokens"]
    static let ingressColumns: Set<String> = ["turn_id", "session_id", "status", "completed_at_ms"]

    let path: String
    let hasIngress: Bool
    private let connection: SQLiteConnection

    init(path: String) throws {
        guard MinimaxPaths.isRegularFile(path) else { throw OpencodeDatabase.OpenError.missing }
        self.path = path
        let mode: SQLiteConnection.Mode = FileStat.stat(path + "-wal") == nil && OpencodeDatabase.headerSaysWAL(path)
            ? .immutable : .readOnly
        connection = try SQLiteConnection(path: path, mode: mode)
        guard Self.sessionColumns.isSubset(of: try Self.columns(of: "local_runtime_sessions", in: connection)),
              Self.messageColumns.isSubset(of: try Self.columns(of: "local_runtime_message_rows", in: connection)),
              Self.tokenColumns.isSubset(of: try Self.columns(of: "local_runtime_token_usage", in: connection)) else {
            throw OpenError.unsupported
        }
        hasIngress = Self.ingressColumns.isSubset(of: try Self.columns(of: "local_runtime_turn_ingress", in: connection))
    }

    private static func columns(of table: String, in connection: SQLiteConnection) throws -> Set<String> {
        let query = try connection.prepare("SELECT name FROM pragma_table_info(?1)")
        query.bind(1, table)
        var names: Set<String> = []
        try query.forEachRow { row in
            if let name = row.string(0) { names.insert(name) }
        }
        return names
    }

    /// Runs `body` in one read transaction, so every table comes from one snapshot.
    func snapshot<T>(_ body: () throws -> T) throws -> T {
        try connection.execute("BEGIN")
        defer { try? connection.execute("COMMIT") }
        return try body()
    }

    // MARK: - Sessions

    private static let sessionSelect = """
        SELECT session_id, parent_session_id, workspace_dir, extra_data_json, updated_at_ms FROM local_runtime_sessions
        """

    func sessions() throws -> [Session] {
        var sessions: [Session] = []
        try connection.prepare(Self.sessionSelect).forEachRow { row in
            if let session = Self.session(row) { sessions.append(session) }
        }
        return sessions
    }

    /// The sessions of these ids that `local_runtime_sessions` lists.
    func sessions(ids: some Sequence<String>) throws -> [Session] {
        let query = try connection.prepare(Self.sessionSelect + " WHERE session_id = ?1")
        var sessions: [Session] = []
        for id in ids {
            query.bind(1, id)
            try query.forEachRow { row in
                if let session = Self.session(row), session.id == id { sessions.append(session) }
            }
        }
        return sessions
    }

    private static func session(_ row: SQLiteStatement) -> Session? {
        guard row.type(0) == SQLITE_TEXT, let id = row.string(0) else { return nil }
        let parent = row.type(1) == SQLITE_TEXT ? MinimaxPaths.trimmed(row.string(1)) : nil
        let workspace = row.type(2) == SQLITE_TEXT ? row.string(2).flatMap { $0.isEmpty ? nil : $0 } : nil
        let model = row.type(3) == SQLITE_TEXT ? row.withText(3, effectiveModel) : nil
        return Session(id: id, parentId: parent, workspace: workspace, model: model, updatedMs: time(row, column: 4))
    }

    /// `effectiveModel` of a JSON object, when it is a string.
    static func effectiveModel(_ bytes: UnsafeRawBufferPointer) -> String? {
        var scanner = JSONScanner(bytes)
        var model: String?
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "effectiveModel"), scanner.nextIsString {
                    model = try scanner.withStoredText { String(decoding: $0, as: UTF8.self) }
                } else if scanner.key(key, is: "effectiveModel") {
                    model = nil
                    try scanner.skipValue()
                } else {
                    try scanner.skipValue()
                }
            }
            try scanner.finish()
        } catch {
            return nil
        }
        return model
    }

    // MARK: - Message rows

    private static let messageSelect = """
        SELECT id, session_id, msg_id, role, turn_id, created_at_ms,
               CASE WHEN typeof(data_json) = 'text' AND length(CAST(data_json AS BLOB)) <= \(maxMessageBytes)
                    THEN data_json END
        FROM local_runtime_message_rows
        """

    /// Every message row of a session, in `id` order.
    func messages(ofSession session: String) throws -> [MessageRow] {
        let query = try connection.prepare(Self.messageSelect + " WHERE session_id = ?1 ORDER BY id")
        query.bind(1, session)
        var rows: [MessageRow] = []
        try query.forEachRow { rows.append(Self.message($0)) }
        return rows
    }

    /// Rows above `id`, in `id` order.
    func messages(after id: Int64) throws -> [MessageRow] {
        let query = try connection.prepare(Self.messageSelect + " WHERE id > ?1 ORDER BY id")
        query.bind(1, id)
        var rows: [MessageRow] = []
        try query.forEachRow { rows.append(Self.message($0)) }
        return rows
    }

    /// The rows of these ids that still exist, in `id` order.
    func messages(ids: [Int64]) throws -> [MessageRow] {
        let query = try connection.prepare(Self.messageSelect + " WHERE id = ?1")
        var rows: [MessageRow] = []
        for id in ids.sorted() {
            query.bind(1, id)
            try query.forEachRow { rows.append(Self.message($0)) }
        }
        return rows
    }

    private static func message(_ row: SQLiteStatement) -> MessageRow {
        let role = text(row, 3)
        let message = row.type(6) == SQLITE_TEXT ? row.withText(6) { MinimaxMessage.parse($0, role: role) } : nil
        return MessageRow(id: row.int64(0), session: text(row, 1), msgId: row.string(2) ?? "", role: role,
                          turn: text(row, 4), timeMs: time(row, column: 5), message: message)
    }

    /// The session of the lowest `id` of every `msg_id` that more than one row has (a fork's copies), by key hash.
    func forkOwners() throws -> [UInt64: MinimaxOwner] {
        var owners: [UInt64: MinimaxOwner] = [:]
        try connection.prepare("""
            SELECT m.msg_id, m.session_id, m.id FROM local_runtime_message_rows m
            JOIN (SELECT min(id) AS first FROM local_runtime_message_rows GROUP BY msg_id HAVING count(*) > 1) d
              ON m.id = d.first
            """).forEachRow { row in
            owners[Self.hash(row, 0)] = MinimaxOwner(id: row.int64(2), session: Self.hash(row, 1))
        }
        return owners
    }

    /// Every `msg_id` with the session and `id` of its lowest row, by key hash (read from the covering index).
    func messageOwners() throws -> [UInt64: MinimaxOwner] {
        var owners: [UInt64: MinimaxOwner] = [:]
        try connection.prepare("SELECT msg_id, session_id, id FROM local_runtime_message_rows").forEachRow { row in
            let key = Self.hash(row, 0)
            let id = row.int64(2)
            if let current = owners[key], current.id <= id { return }
            owners[key] = MinimaxOwner(id: id, session: Self.hash(row, 1))
        }
        return owners
    }

    func maxMessageId() throws -> Int64 { try scalar("SELECT max(id) FROM local_runtime_message_rows") }

    // MARK: - Token rows

    private static let tokenSelect = """
        SELECT id, session_id, turn_id, model, ts, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens
        FROM local_runtime_token_usage
        """

    func tokens(ofSession session: String) throws -> [TokenRow] {
        let query = try connection.prepare(Self.tokenSelect + " WHERE session_id = ?1 ORDER BY id")
        query.bind(1, session)
        var rows: [TokenRow] = []
        try query.forEachRow { rows.append(Self.token($0)) }
        return rows
    }

    func tokens(after id: Int64) throws -> [TokenRow] {
        let query = try connection.prepare(Self.tokenSelect + " WHERE id > ?1 ORDER BY id")
        query.bind(1, id)
        var rows: [TokenRow] = []
        try query.forEachRow { rows.append(Self.token($0)) }
        return rows
    }

    private static func token(_ row: SQLiteStatement) -> TokenRow {
        let counts = MinimaxMessage.Counts(input: count(row, 5), output: count(row, 6), cacheRead: count(row, 7),
                                           cacheWrite: count(row, 8))
        return TokenRow(id: row.int64(0), session: text(row, 1), turn: text(row, 2), model: text(row, 3),
                        ts: time(row, column: 4), counts: counts)
    }

    func maxTokenId() throws -> Int64 { try scalar("SELECT max(id) FROM local_runtime_token_usage") }

    // MARK: - Ingress rows

    /// The ingress rows of these sessions; none without the table.
    func ingress(ofSessions sessions: Set<String>) throws -> [IngressRow] {
        guard hasIngress, !sessions.isEmpty else { return [] }
        var rows: [IngressRow] = []
        try connection.prepare("SELECT turn_id, session_id, status, completed_at_ms FROM local_runtime_turn_ingress")
            .forEachRow { row in
                guard let turn = Self.text(row, 0), let session = Self.text(row, 1), sessions.contains(session) else { return }
                rows.append(IngressRow(turn: turn, session: session, status: Self.text(row, 2),
                                       completedMs: Self.time(row, column: 3)))
            }
        return rows
    }

    /// The status of each of these turns that has an ingress row.
    func ingressStatus(ofTurns turns: some Sequence<String>) throws -> [String: String] {
        guard hasIngress else { return [:] }
        let query = try connection.prepare("SELECT status FROM local_runtime_turn_ingress WHERE turn_id = ?1")
        var statuses: [String: String] = [:]
        for turn in turns {
            query.bind(1, turn)
            try query.forEachRow { row in
                if let status = Self.text(row, 0) { statuses[turn] = status }
            }
        }
        return statuses
    }

    // MARK: - History

    /// Each session's message and token row counts and highest ids; reads no message.
    func sessionStats() throws -> [String: SessionStats] {
        var stats: [String: SessionStats] = [:]
        try connection.prepare("SELECT session_id, count(*), max(id) FROM local_runtime_message_rows GROUP BY session_id")
            .forEachRow { row in
                guard let id = Self.text(row, 0) else { return }
                stats[id, default: SessionStats()].messages = row.int64(1)
                stats[id, default: SessionStats()].maxMessageId = row.int64(2)
            }
        try connection.prepare("SELECT session_id, count(*), max(id) FROM local_runtime_token_usage GROUP BY session_id")
            .forEachRow { row in
                guard let id = Self.text(row, 0) else { return }
                stats[id, default: SessionStats()].tokens = row.int64(1)
                stats[id, default: SessionStats()].maxTokenId = row.int64(2)
            }
        return stats
    }

    // MARK: - Values

    private func scalar(_ sql: String) throws -> Int64 {
        let query = try connection.prepare(sql)
        defer { query.reset() }
        return try query.step() ? query.optionalInt64(0) ?? 0 : 0
    }

    private static func text(_ row: SQLiteStatement, _ column: Int32) -> String? {
        row.type(column) == SQLITE_TEXT ? row.string(column) : nil
    }

    private static func hash(_ row: SQLiteStatement, _ column: Int32) -> UInt64 {
        row.withText(column) { bytes in
            var hash = KeyHash.offsetBasis
            for byte in bytes {
                hash ^= UInt64(byte)
                hash &*= KeyHash.prime
            }
            return hash
        }
    }

    /// Unix milliseconds: an integer, or a finite real truncated and saturated (METRICS 3.6); else nil.
    static func time(_ row: SQLiteStatement, column: Int32) -> Int64? {
        switch row.type(column) {
        case SQLITE_INTEGER: return row.int64(column)
        case SQLITE_FLOAT:
            let value = row.double(column)
            guard value.isFinite else { return nil }
            if value >= 0x1p63 { return .max }
            if value < -0x1p63 { return .min }
            return Int64(value.rounded(.towardZero))
        default: return nil
        }
    }

    /// A token value (METRICS 3.2): a number truncated and clamped, anything else 0.
    private static func count(_ row: SQLiteStatement, _ column: Int32) -> Int {
        switch row.type(column) {
        case SQLITE_INTEGER: return TokenCount.clamp(row.int64(column))
        case SQLITE_FLOAT:
            let value = row.double(column)
            if value.isNaN { return 0 }
            if value >= 0x1p63 { return TokenCount.clamp(.max) }
            if value < -0x1p63 { return 0 }
            return TokenCount.clamp(Int64(value.rounded(.towardZero)))
        default: return 0
        }
    }

    /// The same key hash as `KeyHash.fnv1a`.
    static func hash(_ text: String) -> UInt64 { KeyHash.fnv1a(text) }
}

/// The lowest row of a `msg_id`: its `id` and the key hash of its session (METRICS 4.24 *Message rows*).
struct MinimaxOwner: Equatable, Sendable {
    var id: Int64
    var session: UInt64
}
