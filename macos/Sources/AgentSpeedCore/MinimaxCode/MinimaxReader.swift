import Foundation

/// The live state of one MiniMax Code runtime database (METRICS 4.24 *Reading*): its sessions as agents, read
/// incrementally by row `id`, with pending rows and the ingress rows of busy sessions read again.
///
/// Not thread-safe: owned by `MinimaxSource` on the session queue.
final class MinimaxReader {
    /// The rows of one read, fetched in one snapshot before anything is applied.
    private struct Read {
        var sessions: [MinimaxDatabase.Session] = []
        var owners: [UInt64: MinimaxOwner]?
        var messages: [MinimaxDatabase.MessageRow] = []
        var again: [MinimaxDatabase.MessageRow] = []
        var tokens: [MinimaxDatabase.TokenRow] = []
        var ingress: [MinimaxDatabase.IngressRow] = []
        var statuses: [String: String] = [:]
        var maxMessage: Int64 = 0
        var maxToken: Int64 = 0
    }

    let path: String
    let fileID: FileID
    private let claims: SessionClaims
    private let owner: Int
    private(set) var status: OpencodeSource.Status = .missing
    private var stat: FileStat?
    private var walStat: FileStat?
    private var needsSeed = true
    private var maxMessage: Int64 = 0
    private var maxToken: Int64 = 0
    let sessions: MinimaxSessions

    init(path: String, fileID: FileID, claims: SessionClaims, owner: Int) {
        self.path = path
        self.fileID = fileID
        self.claims = claims
        self.owner = owner
        sessions = MinimaxSessions(path: path)
    }

    var exists: Bool { status != .missing }
    var watchedDirectory: String? { exists ? (path as NSString).deletingLastPathComponent : nil }
    var databaseBytes: Int64 { (FileStat.lstat(path)?.size ?? 0) + (FileStat.lstat(path + "-wal")?.size ?? 0) }
    var malformedRows: Int { sessions.states.values.reduce(0) { $0 + $1.agent.malformedLines } }
    var agentIds: [String] { sessions.agentIds }
    var parentLinks: [String: String] { sessions.parentLinks }

    func agentId(_ session: String) -> String { sessions.agentId(session) }

    func matches(canonicalPath changed: String) -> Bool {
        let canonical = LocationPaths.resolved(path)
        return changed == canonical || changed == canonical + "-wal" || changed == path || changed == path + "-wal"
    }

    /// Today's sessions: sessions that are not sub-agents with a row today (DESIGN 5).
    func activeSessionCount(todayStartMs: Int64) -> Int {
        sessions.states.values.filter { !$0.agent.isSubagent && ($0.agent.lastLineMs ?? .min) >= todayStartMs }.count
    }

    func release() {
        claims.releaseAll(by: owner)
    }

    /// Reads what changed: the startup window when the database is new or was replaced or shrank (`seeded`), else the
    /// rows above the highest ids seen and the pending rows again. Nil when nothing changed.
    func refresh(todayStartMs: Int64, deduper: inout Deduper, force: Bool = false) -> MinimaxSource.Update? {
        let current = FileStat.lstat(path)
        let wal = FileStat.lstat(path + "-wal")
        guard current?.isRegularFile == true else {
            guard exists else { return nil }
            status = .missing
            var update = MinimaxSource.Update()
            update.removedAgents = agentIds
            reset()
            return update
        }
        let replaced = stat.map { $0.identity != current?.identity || (current?.size ?? 0) < $0.size } ?? false
        guard force || needsSeed || replaced || status != .ready || current != stat || wal != walStat else { return nil }
        var update = MinimaxSource.Update()
        if replaced {
            update.removedAgents = agentIds
            reset()
        }
        do {
            let database = try MinimaxDatabase(path: path)
            let seeding = needsSeed
            let since = todayStartMs - TranscriptSession.startupLookbackMs
            let read = try database.snapshot { seeding ? try startupRead(database, since: since) : try liveRead(database) }
            status = .ready
            needsSeed = false
            apply(read, seeding: seeding, deduper: &deduper, into: &update)
            stat = current
            walStat = wal
        } catch MinimaxDatabase.OpenError.unsupported {
            status = .unsupported
        } catch let error as SQLiteError {
            status = error.code & 0xFF == 1 ? .unsupported : .unreadable
        } catch {
            status = .unreadable
        }
        return update
    }

    private func reset() {
        release()
        sessions.reset()
        maxMessage = 0
        maxToken = 0
        stat = nil
        walStat = nil
        needsSeed = true
    }

    /// The startup read (METRICS 4.24 *Reading*): every session listed, the rows of those updated since `since`, and
    /// the owner of every `msg_id` in the whole table.
    private func startupRead(_ database: MinimaxDatabase, since: Int64) throws -> Read {
        var read = Read()
        read.sessions = try database.sessions().filter { claims.claim($0.id, by: owner) }
        read.owners = try database.messageOwners()
        let chosen = read.sessions.filter { ($0.updatedMs ?? .min) >= since }.map(\.id)
        for session in chosen {
            read.messages += try database.messages(ofSession: session)
            read.tokens += try database.tokens(ofSession: session)
        }
        read.messages.sort { $0.id < $1.id }
        read.tokens.sort { $0.id < $1.id }
        read.ingress = try database.ingress(ofSessions: Set(chosen))
        read.maxMessage = try database.maxMessageId()
        read.maxToken = try database.maxTokenId()
        return read
    }

    /// A later read: rows above the highest ids seen, the pending rows again, the sessions those rows name that are
    /// not known yet, and the ingress rows of sessions that are busy or new to this read.
    private func liveRead(_ database: MinimaxDatabase) throws -> Read {
        var read = Read()
        read.messages = try database.messages(after: maxMessage)
        read.again = sessions.pending.isEmpty ? [] : try database.messages(ids: Array(sessions.pending.keys))
        read.tokens = try database.tokens(after: maxToken)
        var named: [String] = []
        var seen: Set<String> = []
        for session in read.messages.compactMap(\.session) + read.tokens.compactMap(\.session)
        where seen.insert(session).inserted {
            named.append(session)
        }
        let unknown = named.filter { sessions.sessions[$0] == nil && claims.claim($0, by: owner) }
        read.sessions = unknown.isEmpty ? [] : try database.sessions(ids: unknown)
        let busy = Set(sessions.busySessions).union(named.filter { sessions.states[$0] == nil })
        read.ingress = try database.ingress(ofSessions: busy)
        let turns = Set(sessions.pending.values.compactMap(\.turn))
        read.statuses = turns.isEmpty ? [:] : try database.ingressStatus(ofTurns: turns)
        read.maxMessage = read.messages.last?.id ?? 0
        read.maxToken = read.tokens.last?.id ?? 0
        return read
    }

    private func apply(_ read: Read, seeding: Bool, deduper: inout Deduper, into update: inout MinimaxSource.Update) {
        for session in read.sessions { sessions.add(session) }
        if let owners = read.owners { sessions.setOwners(owners) }
        sessions.noteOwners(of: read.messages)
        maxMessage = max(maxMessage, read.maxMessage)
        maxToken = max(maxToken, read.maxToken)
        let touched = sessions.apply(messages: read.messages, again: read.again, tokens: read.tokens,
                                     ingress: read.ingress, statuses: read.statuses, seeding: seeding,
                                     keys: .init(fileID: fileID, claims: true), deduper: &deduper) { emission in
            switch emission {
            case .response(let upsert, let project):
                update.upserts.append(.init(upsert: upsert, project: project, seeded: seeding))
            case .completion(let agentId, let completion):
                update.toolResults.append((agentId, completion, update.upserts.count))
            }
        }
        for session in touched {
            if let state = sessions.states[session] { update.agents[agentId(session)] = state.agent }
        }
    }
}
