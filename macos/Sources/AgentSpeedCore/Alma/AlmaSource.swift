import Foundation

final class AlmaSource {
    struct Update {
        var upserts: [(ResponseUpsert, String)] = []
        var agents: [String: AgentState] = [:]
        var removedAgents: [String] = []
        var isEmpty: Bool { upserts.isEmpty && agents.isEmpty && removedAgents.isEmpty }
    }

    let rootPath: String
    var databasePath: String { AlmaDatabase.databasePath(forRoot: rootPath) }
    private(set) var status: OpencodeSource.Status = .missing
    private(set) var parentLinks: [String: String] = [:]
    private var stat: FileStat?
    private var walStat: FileStat?
    private var states: [String: AgentState] = [:]
    private var cursor = AlmaDatabase.Cursor()
    private var sinceMs: Int64?
    private var needsRead = true
    private let fileID: FileID
    /// Shared with the source's other databases: a session one of them reads is skipped here (METRICS 2.1).
    private let claims: SessionClaims?
    private let owner: Int

    init(root: String, fileID: FileID, claims: SessionClaims? = nil, owner: Int = 0) {
        rootPath = root
        self.fileID = fileID
        self.claims = claims
        self.owner = owner
    }

    var exists: Bool { status != .missing }
    var isReady: Bool { status == .ready }
    var watchedDirectory: String? { FileStat.stat(databasePath)?.isRegularFile == true ? (databasePath as NSString).deletingLastPathComponent : nil }
    var databaseSize: Int64 { (FileStat.stat(databasePath)?.size ?? 0) + (FileStat.stat(databasePath + "-wal")?.size ?? 0) }

    func matches(canonicalPath path: String) -> Bool {
        guard let resolved = realpath(databasePath, nil) else { return path == databasePath || path == databasePath + "-wal" }
        defer { free(resolved) }
        let canonical = String(cString: resolved)
        return path == canonical || path == canonical + "-wal"
    }

    @discardableResult
    func refreshAvailability() -> Bool {
        let current = FileStat.stat(databasePath)
        let available = current?.isRegularFile == true
        let changed = available != exists || current?.identity != stat?.identity
        if !available { status = .missing }
        if available, changed || status != .ready {
            do {
                _ = try AlmaDatabase(path: databasePath)
                status = .ready
            } catch let error as SQLiteError {
                status = error.code & 0xFF == 1 ? .unsupported : .unreadable
            } catch {
                status = .unreadable
            }
        }
        if changed {
            cursor = AlmaDatabase.Cursor()
            needsRead = true
        }
        return changed
    }

    func seed(todayStartMs: Int64, deduper: inout Deduper) -> Update {
        sinceMs = todayStartMs - TranscriptSession.startupLookbackMs
        needsRead = true
        return refresh(deduper: &deduper)
    }

    func refreshIfChanged(deduper: inout Deduper) -> Update? {
        let current = FileStat.stat(databasePath), wal = FileStat.stat(databasePath + "-wal")
        guard needsRead || current != stat || wal != walStat else { return nil }
        return refresh(deduper: &deduper)
    }

    func refresh(deduper: inout Deduper) -> Update {
        var update = Update()
        let current = FileStat.stat(databasePath)
        let wal = FileStat.stat(databasePath + "-wal")
        if current?.identity != stat?.identity {
            update.removedAgents = Array(states.keys)
            states = [:]
            parentLinks = [:]
            cursor = AlmaDatabase.Cursor()
            claims?.releaseAll(by: owner)
        }
        guard current?.isRegularFile == true else {
            status = .missing
            stat = nil
            walStat = nil
            needsRead = false
            return update
        }
        do {
            let batch = try AlmaDatabase(path: databasePath).read(sinceMs: sinceMs, after: cursor)
            for row in batch.rows {
                let thread = row.sessionId
                guard thread == "@aux" || claims?.claim(thread, by: owner) ?? true else { continue }
                let id = databasePath + "#" + thread
                var state = states[id] ?? AgentState(source: .alma)
                if let directory = row.workspace { state.setProject(fromWorkingDirectory: directory) }
                state.isSubagent = row.parent != nil
                parentLinks[id] = row.parent.map { databasePath + "#" + $0 }
                if row.time >= (state.lastLineMs ?? .min) {
                    state.model = row.model ?? state.model
                    state.noteLine(at: row.time)
                    state.setPhase(row.running ? .generating : .idle, at: row.time,
                                   inFlightStartMs: row.running ? row.time : nil)
                }
                if states[id] != state { update.agents[id] = state }
                states[id] = state
                guard let record = row.record,
                      deduper.claim(record.key, for: fileID) == .new else { continue }
                update.upserts.append((ResponseUpsert(record: record, isCompletion: true), state.project ?? "Alma"))
            }
            cursor = batch.cursor
            status = .ready
            needsRead = false
            stat = current
            walStat = wal
        } catch let error as SQLiteError {
            status = error.code & 0xFF == 1 ? .unsupported : .unreadable
        } catch {
            status = .unreadable
        }
        return update
    }

    func activeSessionCount(todayStartMs: Int64) -> Int {
        states.filter { !$0.key.hasSuffix("#@aux") && !$0.value.isSubagent && ($0.value.lastLineMs ?? 0) >= todayStartMs }.count
    }
}
