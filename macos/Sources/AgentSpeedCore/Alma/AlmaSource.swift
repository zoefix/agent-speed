import Foundation

/// Follows Alma for the live monitor (METRICS 4.25): the databases of its location list, one reader each in list order, a
/// thread read once. The data folders are not watched, since Alma's logs, caches and recordings change in them all the
/// time: the 1-second check finds changes.
///
/// Not thread-safe: owned by `TranscriptSession` on its serial queue.
final class AlmaSource {
    /// Databases own their response keys with ids counting up from here.
    static let firstFileID: FileID = .min / 64

    /// Data folders in list order.
    let roots: [String]
    private let claims = SessionClaims()
    private var readers: [AlmaReader] = []
    private var nextFileID = AlmaSource.firstFileID
    /// A database keeps its dedupe owner across rebuilds of the reader list.
    private var databaseIDs: [String: FileID] = [:]
    private var todayStartMs: Int64 = 0
    private var removedMalformedLines = 0
    private(set) var displayRoot = ""
    private(set) var filesDiscovered = 0
    private(set) var filesRead = 0
    private(set) var bytesRead: Int64 = 0

    init(roots: [String]) {
        self.roots = roots
        updateDisplayRoot()
    }

    // MARK: - Availability

    var detected: Bool { readers.contains(where: \.exists) || !AlmaPaths.databases(in: roots).isEmpty }
    var hasUnsupported: Bool { readers.contains { $0.status == .unsupported } }
    var unreadableCount: Int { readers.filter { $0.status == .unreadable }.count }
    var malformedLines: Int { readers.reduce(removedMalformedLines) { $0 + $1.malformedRows } }

    /// Today's sessions: threads with a turn or a step today (DESIGN 5).
    func activeSessionCount(todayStartMs: Int64) -> Int {
        readers.reduce(0) { $0 + $1.activeSessionCount(todayStartMs: todayStartMs) }
    }

    /// Sub-agents and side chats → their parent's agent (METRICS 6.7).
    var parentLinks: [String: String] {
        readers.reduce(into: [:]) { links, reader in links.merge(reader.agents.parentLinks) { first, _ in first } }
    }

    /// Every agent's state (tests).
    var agentStates: [String: AgentState] {
        var states: [String: AgentState] = [:]
        for reader in readers {
            for (id, state) in reader.agents.states { states[reader.agents.agentId(id)] = state.agent }
        }
        return states
    }

    // MARK: - Reading

    /// Startup read (METRICS 4.25, 5): every database in list order, the rows of the startup window.
    func seed(todayStartMs: Int64, deduper: inout Deduper) -> DevinSource.Update {
        self.todayStartMs = todayStartMs
        var update = DevinSource.Update()
        for reader in readers {
            update.removedAgents += reader.agents.agentIds
            reader.release()
        }
        readers = []
        filesDiscovered = 0
        filesRead = 0
        bytesRead = 0
        updateDisplayRoot()
        syncReaders(AlmaPaths.databases(in: roots))
        for reader in readers {
            if let next = reader.refresh(todayStartMs: todayStartMs, deduper: &deduper) { update.merge(next) }
            guard reader.exists else { continue }
            filesDiscovered += 1
            filesRead += reader.status == .ready ? 1 : 0
            bytesRead += reader.databaseBytes
        }
        update.removedAgents = update.removedAgents.filter { update.agents[$0] == nil }
        return update
    }

    /// The 1-second check: databases whose file or `-wal` changed.
    func poll(deduper: inout Deduper) -> DevinSource.Update {
        var update = DevinSource.Update()
        for reader in readers {
            if let next = reader.refresh(todayStartMs: todayStartMs, deduper: &deduper) { update.merge(next) }
        }
        return update
    }

    /// Periodic check (every 10 s): the roots resolved again; databases that appeared, vanished or moved in the list.
    func rediscover(todayStartMs: Int64, deduper: inout Deduper) -> DevinSource.Update {
        self.todayStartMs = todayStartMs
        updateDisplayRoot()
        var update = DevinSource.Update()
        update.removedAgents += syncReaders(AlmaPaths.databases(in: roots))
        update.merge(poll(deduper: &deduper))
        update.removedAgents = update.removedAgents.filter { update.agents[$0] == nil }
        return update
    }

    // MARK: - Helpers

    /// The row's path: the first root that has a database, else the first root (METRICS 2.1).
    private func updateDisplayRoot() {
        displayRoot = (roots.first { AlmaPaths.database(in: $0) != nil } ?? roots.first) ?? ""
    }

    /// One reader per database in list order. A list that changed starts every reader over, like at startup, so the
    /// earliest database keeps its threads; returns the agents that left.
    @discardableResult
    private func syncReaders(_ databases: [String]) -> [String] {
        guard databases != readers.map(\.path) else { return [] }
        var removed: [String] = []
        for reader in readers {
            removed += reader.agents.agentIds
            removedMalformedLines += reader.malformedRows
            reader.release()
        }
        readers = databases.enumerated().map { position, path in
            let fileID = databaseIDs[path] ?? {
                defer { nextFileID &+= 1 }
                return nextFileID
            }()
            databaseIDs[path] = fileID
            return AlmaReader(path: path, fileID: fileID, claims: claims, owner: position)
        }
        return removed
    }
}
