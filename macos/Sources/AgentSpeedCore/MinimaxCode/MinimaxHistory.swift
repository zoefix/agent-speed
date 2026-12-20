import Foundation

/// One history entry of MiniMax Code (METRICS 4.24 *History*, 8): a session of a runtime database with its calls.
struct MinimaxHistoryEntry: Sendable {
    enum Completion: Sendable {
        case response(String)
        case call(ToolCompletion, key: String)
    }

    /// The entry's store key: `<database path>#<session id>`.
    var key: String
    /// The last record of each call, in first-seen order.
    var records: [ResponseRecord]
    /// Responses as they first become measured and tool calls as their result is read (METRICS 6.11).
    var completions: [Completion]
    var size: Int64
    var modified: Int64
}

/// The sessions of one database whose identity changed since the store's.
struct MinimaxHistoryDatabase: Sendable {
    var path: String
    var fileID: FileID
    var sessions: [MinimaxDatabase.Session]
    var identities: [String: (size: Int64, modified: Int64)]
}

/// Plans and reads MiniMax Code's part of the daily history: every database of the list in order, each session once,
/// read again only when its identity (row counts, highest ids, `updated_at_ms`) changed.
///
/// Not thread-safe: owned by `HistoryAnalyzer`.
final class MinimaxHistoryPlanner {
    private struct DatabaseCache {
        var identity: [Int64]
        var stats: [String: MinimaxDatabase.SessionStats]
    }

    private var databases: [String: DatabaseCache] = [:]
    private(set) var discovered = 0

    /// The databases with sessions whose identity differs from the stored one (`isUnchanged` says), in list order; a
    /// session an earlier database has is left out.
    func plan(roots: [MinimaxRoot], isUnchanged: (String, Int64, Int64) -> Bool) -> [MinimaxHistoryDatabase] {
        discovered = 0
        var planned: [MinimaxHistoryDatabase] = []
        var claimed: Set<String> = []
        for (position, path) in MinimaxPaths.databases(roots).enumerated() {
            guard let database = try? MinimaxDatabase(path: path) else { continue }
            discovered += 1
            guard let changed = try? database.snapshot({ () throws -> MinimaxHistoryDatabase in
                let sessions = try database.sessions().filter { claimed.insert($0.id).inserted }
                let stats = try stats(of: database)
                var result = MinimaxHistoryDatabase(path: path, fileID: MinimaxSource.firstFileID &+ FileID(position),
                                                    sessions: [], identities: [:])
                for session in sessions.sorted(by: { $0.id.utf8.lexicographicallyPrecedes($1.id.utf8) }) {
                    guard let stat = stats[session.id], stat.messages > 0 || stat.tokens > 0 else { continue }
                    let identity = Self.identity(stat, updatedMs: session.updatedMs)
                    if isUnchanged(path + "#" + session.id, identity.size, identity.modified) { continue }
                    result.sessions.append(session)
                    result.identities[session.id] = identity
                }
                return result
            }), !changed.sessions.isEmpty else { continue }
            planned.append(changed)
        }
        return planned
    }

    /// Reads a planned database's sessions with the rules of METRICS 4.24; a call whose key another database owns adds
    /// nothing. Nil when the database cannot be read now.
    func read(_ planned: MinimaxHistoryDatabase, deduper: inout Deduper) -> [MinimaxHistoryEntry]? {
        guard let database = try? MinimaxDatabase(path: planned.path) else { return nil }
        let rows = try? database.snapshot { () throws -> ([MinimaxDatabase.MessageRow], [MinimaxDatabase.TokenRow],
                                                          [UInt64: MinimaxOwner]) in
            var messages: [MinimaxDatabase.MessageRow] = []
            var tokens: [MinimaxDatabase.TokenRow] = []
            for session in planned.sessions {
                messages += try database.messages(ofSession: session.id)
                tokens += try database.tokens(ofSession: session.id)
            }
            return (messages.sorted { $0.id < $1.id }, tokens.sorted { $0.id < $1.id }, try database.forkOwners())
        }
        guard let (messages, tokens, owners) = rows else { return nil }
        let sessions = MinimaxSessions(path: planned.path)
        for session in planned.sessions { sessions.add(session) }
        sessions.setOwners(owners)
        var records: [String: [String: ResponseRecord]] = [:]
        var order: [String: [String]] = [:]
        var completions: [String: [MinimaxHistoryEntry.Completion]] = [:]
        var measured: Set<String> = []
        var keyOfCall: [String: String] = [:]
        sessions.apply(messages: messages, tokens: tokens, ingress: [], seeding: false,
                       keys: .init(fileID: planned.fileID, claims: false), deduper: &deduper) { emission in
            switch emission {
            case .response(let upsert, _):
                let record = upsert.record
                if records[record.agentId, default: [:]].updateValue(record, forKey: record.key) == nil {
                    order[record.agentId, default: []].append(record.key)
                }
                keyOfCall[record.agentId] = record.key
                if record.isMeasured, measured.insert(record.key).inserted {
                    completions[record.agentId, default: []].append(.response(record.key))
                }
            case .completion(let agentId, let completion):
                completions[agentId, default: []].append(.call(completion, key: keyOfCall[agentId] ?? ""))
            }
        }
        return planned.sessions.map { session in
            let id = sessions.agentId(session.id)
            let identity = planned.identities[session.id] ?? (0, 0)
            return MinimaxHistoryEntry(key: id, records: (order[id] ?? []).compactMap { records[id]?[$0] },
                                       completions: completions[id] ?? [], size: identity.size,
                                       modified: identity.modified)
        }
    }

    /// Row counts and highest ids, read again only when the database or its `-wal` changed.
    private func stats(of database: MinimaxDatabase) throws -> [String: MinimaxDatabase.SessionStats] {
        let main = FileStat.lstat(database.path), wal = FileStat.lstat(database.path + "-wal")
        let device = main.map { Int64(bitPattern: $0.identity.device) }
        let inode = main.map { Int64(bitPattern: $0.identity.inode) }
        let identity = [device, inode, main?.size, main?.modifiedNs, wal?.size, wal?.modifiedNs].map { $0 ?? -1 }
        if let cached = databases[database.path], cached.identity == identity { return cached.stats }
        let stats = try database.sessionStats()
        databases[database.path] = DatabaseCache(identity: identity, stats: stats)
        return stats
    }

    /// The message row count as the size; the counts, highest ids and `updated_at_ms` in one number.
    static func identity(_ stats: MinimaxDatabase.SessionStats, updatedMs: Int64?) -> (size: Int64, modified: Int64) {
        let text = [stats.messages, stats.maxMessageId, stats.tokens, stats.maxTokenId].map(String.init).joined(separator: "|")
            + "|" + (updatedMs.map(String.init) ?? "")
        // Reread sessions cached before advisor calls were counted without invalidating other sources.
        return (stats.messages, Int64(bitPattern: KeyHash.fnv1a("advisor|" + text)))
    }
}
