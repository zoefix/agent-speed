import Foundation

/// The live state of one Alma database (METRICS 4.25 *Reading*): read incrementally by `rowid`, and again from the
/// startup window when the `rowid`s seen no longer name the same rows.
///
/// Not thread-safe: owned by `AlmaSource` on the session queue.
final class AlmaReader {
    let path: String
    let fileID: FileID
    let agents: AlmaAgents
    private let claims: SessionClaims
    private let owner: Int
    private(set) var status: OpencodeSource.Status = .missing
    private var stat: FileStat?
    private var walStat: FileStat?
    /// The newest row seen of each table; empty until the first read.
    private var positions: [AlmaDatabase.Table: AlmaDatabase.Position] = [:]
    private var keys: Set<String> = []

    init(path: String, fileID: FileID, claims: SessionClaims, owner: Int) {
        self.path = path
        self.fileID = fileID
        self.claims = claims
        self.owner = owner
        agents = AlmaAgents(path: path)
    }

    var exists: Bool { status != .missing }
    var databaseBytes: Int64 { (FileStat.lstat(path)?.size ?? 0) + (FileStat.lstat(path + "-wal")?.size ?? 0) }
    var malformedRows: Int { agents.states.values.reduce(0) { $0 + $1.agent.malformedLines } }

    /// Today's sessions: threads with a turn or a step today (DESIGN 5).
    func activeSessionCount(todayStartMs: Int64) -> Int {
        agents.states.values.filter { !$0.agent.isSubagent && ($0.agent.lastLineMs ?? .min) >= todayStartMs }.count
    }

    func release() {
        claims.releaseAll(by: owner)
    }

    /// Reads what changed; nil when nothing did. A file that only shrinks is the same database: Alma returns free pages
    /// to the disk while it is idle.
    func refresh(todayStartMs: Int64, deduper: inout Deduper) -> DevinSource.Update? {
        let current = FileStat.lstat(path)
        let wal = FileStat.lstat(path + "-wal")
        guard current?.isRegularFile == true else {
            guard exists else { return nil }
            status = .missing
            var update = DevinSource.Update()
            update.removedAgents = agents.agentIds
            reset()
            return update
        }
        guard status == .unreadable || current != stat || wal != walStat else { return nil }
        var update = DevinSource.Update()
        if let stat, stat.identity != current?.identity {
            update.removedAgents = agents.agentIds
            reset()
        }
        do {
            let database = try AlmaDatabase(path: path)
            let since = todayStartMs - TranscriptSession.startupLookbackMs
            let (read, newest, seeded) = try database.snapshot { try fetch(database, since: since) }
            status = .ready
            positions = newest
            apply(read, seeded: seeded, deduper: &deduper, into: &update)
        } catch AlmaDatabase.OpenError.unsupported {
            status = .unsupported
        } catch let error as SQLiteError {
            status = error.code & 0xFF == 1 ? .unsupported : .unreadable
        } catch {
            status = .unreadable
        }
        stat = current
        walStat = wal
        return update
    }

    private func reset() {
        release()
        agents.reset()
        keys = []
        positions = [:]
        stat = nil
        walStat = nil
    }

    /// The rows above the ones seen, or those of the startup window (`seeded`): at the first read and when a `VACUUM`
    /// moved the rows.
    private func fetch(_ database: AlmaDatabase, since: Int64) throws
        -> (read: AlmaAgents.Read, newest: [AlmaDatabase.Table: AlmaDatabase.Position], seeded: Bool) {
        let tables = AlmaDatabase.Table.allCases
        var seeded = positions.isEmpty
        for table in tables where !seeded {
            seeded = try !database.holds(positions[table] ?? AlmaDatabase.Position(), in: table)
        }
        let window = DayLabeler(timeZone: .gmt).label(for: Date(timeIntervalSince1970: TimeInterval(since) / 1000))
        func selection(_ table: AlmaDatabase.Table) -> AlmaDatabase.Selection {
            seeded ? .since(window) : .after(positions[table]?.rowId ?? 0)
        }
        /// A row without a valid time is read: it counts as malformed.
        func isInWindow(_ time: Int64?) -> Bool { !seeded || time.map { $0 >= since } ?? true }

        var read = AlmaAgents.Read()
        read.steps = try database.steps(selection(.steps)).filter { isInWindow($0.createdMs) }
        read.ops = try database.ops(selection(.ops)).filter { isInWindow($0.startedMs) }
        read.rows = try (database.auxRows(selection(.aux)) + database.usageRows(selection(.usage)))
            .filter { isInWindow($0.timeMs) }
        let wanted = Set(read.steps.map(\.op)).union(seeded ? [] : agents.busyOps).subtracting(read.ops.map(\.id))
        read.ops += try database.ops(ids: wanted)
        read.threads = try database.threads(Set(read.ops.compactMap(\.thread)))
        read.providers = try database.providers()
        var newest: [AlmaDatabase.Table: AlmaDatabase.Position] = [:]
        for table in tables { newest[table] = try database.newest(table) }
        return (read, newest, seeded)
    }

    private func apply(_ read: AlmaAgents.Read, seeded: Bool, deduper: inout Deduper, into update: inout DevinSource.Update) {
        let (calls, touched) = agents.apply(read) { claims.claim($0, by: owner) }
        for (record, agent) in calls {
            let claim = deduper.claim(record.key, for: fileID)
            if claim == .otherFile { continue }
            let isCompletion = keys.insert(record.key).inserted && claim == .new
            update.upserts.append(.init(upsert: ResponseUpsert(record: record, isCompletion: isCompletion),
                                        project: agents.states[agent]?.agent.project ?? AlmaCalls.noProject, seeded: seeded))
        }
        for id in touched {
            if let state = agents.states[id] { update.agents[agents.agentId(id)] = state.agent }
        }
    }
}
