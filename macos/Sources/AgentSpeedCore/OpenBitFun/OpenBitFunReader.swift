import Foundation

/// OpenBitFun's location list read as METRICS 4.21 says: its ledgers' records, the session folders that time them,
/// and one agent per tracked session. `startup` is the startup read, `cycle` one later read, `complete` the analysis
/// (no waiting); `emitted` holds the responses the last call emitted, in order.
///
/// Only the records that can still change are kept whole (METRICS 4.21 *Settled*); of every other record read, only its
/// key, so work per change follows the open records and nothing grows with them over days.
///
/// Not thread-safe: owned by `OpenBitFunSource` on the session queue (or by a test).
final class OpenBitFunReader {
    /// A record that can still change.
    enum State: Equatable, Sendable {
        /// Not emitted yet: its turn is in progress and it is recent.
        case waiting
        /// Emitted with its usage time or untimed; it may still get exact timing.
        case usage, untimed
    }

    /// What a later read looks at.
    enum Scope: Equatable, Sendable {
        /// Rediscovery: the roots and every session folder again, every waiting record tried again.
        case full
        /// The 1-second fallback: every ledger file, and the tracked sessions (their turn files only when their
        /// metadata changed at `hotSinceMs` or later).
        case poll(hotSinceMs: Int64)
        /// What the watcher reported: these ledgers' files and these session folders.
        case changes(ledgers: Set<String>, folders: Set<String>)
    }

    struct Emission: Equatable, Sendable {
        var record: ResponseRecord
        /// Read at startup or from a ledger found while running: counts, but raises no live event.
        var seeded: Bool
    }

    final class Agent {
        let id: String
        let sessionId: String
        fileprivate(set) var session: OpenBitFunSessionFolder?
        fileprivate(set) var parentId: String?
        fileprivate(set) var model: String?
        fileprivate(set) var phase: AgentPhase = .idle
        fileprivate(set) var phaseSinceMs: Int64?
        fileprivate(set) var lastLineMs: Int64?
        /// The latest end of the responses emitted that cannot change any more.
        fileprivate var settledEndMs: Int64?
        /// The end of each emitted response that may still change, by key.
        fileprivate var openEnds: [String: Int64] = [:]

        init(id: String, sessionId: String, session: OpenBitFunSessionFolder?) {
            self.id = id
            self.sessionId = sessionId
            self.session = session
        }

        var isSubagent: Bool { session?.metadata?.isSubagent == true }
        var cwdPath: String? { session?.metadata?.workspacePath }
        var project: String { cwdPath.flatMap(DevinPaths.project(ofWorkingDirectory:)) ?? sessionId }
        var inFlightStartMs: Int64? { phase == .generating ? phaseSinceMs : nil }
        /// The latest end of the responses emitted.
        var latestEndMs: Int64? { ([settledEndMs].compactMap { $0 } + Array(openEnds.values)).max() }

        var state: AgentState {
            var state = AgentState(source: .openbitfun, isSubagent: isSubagent)
            state.project = project
            state.cwdPath = cwdPath
            state.model = model
            state.phase = phase
            state.phaseSinceMs = phaseSinceMs
            state.inFlightStartMs = inFlightStartMs
            state.lastLineMs = lastLineMs
            return state
        }

        /// The phase from the session folder, and `lastLineMs` (METRICS 4.21 *Sessions*).
        fileprivate func refresh() {
            if let session { (phase, phaseSinceMs) = session.phase() }
            lastLineMs = [phaseSinceMs, session?.metadata?.lastActiveAt, latestEndMs].compactMap { $0 }.max()
        }
    }

    /// A record that can still change.
    private struct Entry {
        var ledger: String
        var record: OpenBitFunRecord
        var order: Int
        var state: State?
        /// The agent holding its response while it can change.
        var agentId: String?
    }

    let roots: [OpenBitFunRoot]
    private(set) var ledgers: [String] = []
    private(set) var homes: [String] = []
    /// Session id → its folder: the first home in list order, then the first `<key>` in ordinal order, has it.
    private(set) var index: [String: String] = [:]
    /// The session ids of `index` in discovery order.
    private var indexOrder: [String] = []
    private var folders: [String: OpenBitFunSessionFolder] = [:]
    /// Session ids looked up without a folder since the last discovery.
    private var missing: Set<String> = []
    /// The ledgers and homes read so far: one that appears later is read as at startup.
    private var knownLedgers: Set<String> = []
    private var knownHomes: Set<String> = []
    /// Every key read (METRICS 3.4): a settled record keeps only this.
    private var seenKeys: Set<String> = []
    private var open: [String: Entry] = [:]
    private var openBySession: [String: Set<String>] = [:]
    private var waiting: Set<String> = []
    private var nextOrder = 0
    private(set) var agents: [String: Agent] = [:]
    private(set) var agentOrder: [String] = []
    /// Ledger file → its stat when last read or left unread at startup (nil: not a regular file).
    private var files: [String: FileStat?] = [:]
    /// Files left unread at startup: read when they change, with the startup window.
    private var skipped: Set<String> = []
    private var fileMalformed: [String: (ledger: String, count: Int)] = [:]
    private(set) var unreadable: [String] = []
    /// The metadata file of every session folder seen, and every turn file of the tracked ones.
    private var metadataStats: [String: FileStat?] = [:]
    private var trackedTurns: [String: [String: FileStat?]] = [:]
    private(set) var emitted: [Emission] = []
    private(set) var filesDiscovered = 0
    private(set) var filesRead = 0
    private(set) var bytesRead: Int64 = 0

    init(roots: [OpenBitFunRoot]) {
        self.roots = roots
    }

    // MARK: - State

    var detected: Bool { !ledgers.isEmpty || !homes.isEmpty }

    /// Malformed elements by ledger, for the ledgers with a file read.
    var malformed: [String: Int] {
        fileMalformed.values.reduce(into: [:]) { sums, file in sums[file.ledger, default: 0] += file.count }
    }

    var waitingKeys: [String] { ordered(waiting) }

    /// The records that can still change (tests).
    var openKeys: [String] { ordered(open.keys) }

    /// Sessions with a response today, sub-agents not counted (METRICS 4.21 *Detected*).
    func sessionCount(todayStartMs: Int64) -> Int {
        agents.values.filter { !$0.isSubagent && ($0.latestEndMs ?? .min) >= todayStartMs }.count
    }

    /// Sub-agent → parent agent, for sessions whose parent is a tracked agent (METRICS 6.7).
    var parentLinks: [String: String] {
        agents.values.reduce(into: [:]) { links, agent in links[agent.id] = agent.parentId }
    }

    /// The canonical folders the watcher reports for: every ledger and every home.
    var watchedDirectories: [String] {
        var paths: [String] = []
        for directory in ledgers + homes {
            let canonical = LocationPaths.resolved(directory)
            if !paths.contains(canonical) { paths.append(canonical) }
        }
        return paths
    }

    // MARK: - Reading

    /// The startup read (METRICS 4.21 *Reading*): ledger files modified at `sinceMs` (todayStartMs − 15 min) or later,
    /// then the session folders tracked by then; responses ending before `sinceMs` are not emitted.
    func startup(sinceMs: Int64, nowMs: Int64) {
        discover()
        emitted = []
        for folder in index.values { metadataStats[folder] = metadataStat(folder) }
        knownHomes = Set(homes)
        var fresh: [String] = []
        for ledger in ledgers { fresh += readNewLedger(ledger, sinceMs: sinceMs) }
        for id in indexOrder {
            guard let folder = index[id], (metadataStats[folder]??.modifiedMs ?? -1) >= sinceMs else { continue }
            track(folder, sessionId: id)
        }
        for key in ordered(fresh) { evaluate(key, nowMs: nowMs, sinceMs: sinceMs, seeded: true) }
        finish()
    }

    /// The analysis (METRICS 8): every ledger file of every ledger, no waiting.
    func complete() {
        discover()
        emitted = []
        var fresh: [String] = []
        for ledger in ledgers {
            knownLedgers.insert(ledger)
            for date in OpenBitFunPaths.ledgerDates(ledger) {
                for path in date.paths { fresh += readFile(ledger: ledger, path: path, lookUp: false) }
            }
        }
        for key in ordered(fresh) { evaluate(key, nowMs: nil, sinceMs: nil, seeded: false) }
        finish()
    }

    /// One read after startup: changed ledger files are read again (their new records processed), changed session
    /// folders are tracked and read again, and the records not final whose session changed (or, while waiting, whose
    /// ledger changed) are timed again.
    func cycle(nowMs: Int64, sinceMs: Int64, scope: Scope) {
        emitted = []
        var fresh: [String] = [], windowed: Set<String> = [], seeded: Set<String> = []
        var changedLedgers: Set<String> = []
        var newHomes: Set<String> = []
        if scope == .full {
            discover()
            newHomes = Set(homes).subtracting(knownHomes)
            // A ledger or home that appears while running is read as at startup, with this day's window.
            for ledger in ledgers where !knownLedgers.contains(ledger) {
                let keys = readNewLedger(ledger, sinceMs: sinceMs)
                fresh += keys
                windowed.formUnion(keys)
                seeded.formUnion(keys)
            }
        }
        // The 1-second fallback looks only at files new or changed in the hot window, like transcripts (METRICS 5).
        let isCold: (String) -> Bool = { path in
            guard case .poll(let hotSinceMs) = scope, let known = self.files[path] else { return false }
            return (known?.modifiedMs ?? .min) < hotSinceMs
        }
        for ledger in ledgers where knownLedgers.contains(ledger) {
            if case .changes(let named, _) = scope, !named.contains(ledger) { continue }
            for date in OpenBitFunPaths.ledgerDates(ledger, isRegular: { isCold($0) || OpenBitFunPaths.isRegularFile($0) }) {
                for path in date.paths where !isCold(path) {
                    let stat = FileStat.lstat(path)
                    guard files[path].map({ $0 != stat }) ?? true else { continue }
                    changedLedgers.insert(ledger)
                    let keys = readFile(ledger: ledger, path: path, lookUp: true, stat: stat)
                    fresh += keys
                    if skipped.remove(path) != nil { windowed.formUnion(keys) }
                }
            }
        }
        let changed = changedFolders(scope, sinceMs: sinceMs, newHomes: newHomes)
        var candidates = Set(fresh)
        for id in indexOrder {
            guard let folder = index[id], changed.contains(folder) else { continue }
            track(folder, sessionId: id)
            candidates.formUnion(openBySession[id] ?? [])
        }
        for key in waiting where scope == .full || open[key].map({ changedLedgers.contains($0.ledger) }) == true {
            candidates.insert(key)
        }
        for key in ordered(candidates) {
            evaluate(key, nowMs: nowMs, sinceMs: windowed.contains(key) ? sinceMs : nil, seeded: seeded.contains(key))
        }
        // A response that ended before this day's window cannot change any more.
        for (key, entry) in open {
            guard let id = entry.agentId, let agent = agents[id], let end = agent.openEnds[key], end < sinceMs else { continue }
            settle(key, agent: agent)
        }
        if scope == .full {
            knownLedgers = Set(ledgers)
            knownHomes = Set(homes)
        }
        finish()
    }

    // MARK: - Roots and sessions

    private func discover() {
        (ledgers, homes) = OpenBitFunPaths.roots(roots)
        var index: [String: String] = [:]
        var order: [String] = []
        for home in homes {
            for (id, folder) in OpenBitFunPaths.sessionCandidates(home: home) where index[id] == nil {
                guard sessionFolder(folder).isSession(id) else { continue }
                index[id] = folder
                order.append(id)
            }
        }
        self.index = index
        indexOrder = order
        missing = []
        let kept = Set(index.values).union(agents.values.compactMap { $0.session?.folder })
        if folders.count > kept.count { folders = folders.filter { kept.contains($0.key) } }
    }

    private func sessionFolder(_ folder: String) -> OpenBitFunSessionFolder {
        if let existing = folders[folder] { return existing }
        let created = OpenBitFunSessionFolder(folder: folder)
        folders[folder] = created
        return created
    }

    /// The folder of a session id; a record that names an id not found since the last discovery looks it up again
    /// (`lookUp`), once until the next discovery.
    private func folder(ofSession id: String, lookUp: Bool) -> String? {
        if let folder = index[id] { return folder }
        guard lookUp, !missing.contains(id) else { return nil }
        for home in homes {
            for folder in OpenBitFunPaths.sessionCandidates(id: id, home: home) where sessionFolder(folder).isSession(id) {
                index[id] = folder
                indexOrder.append(id)
                return folder
            }
        }
        missing.insert(id)
        return nil
    }

    @discardableResult
    private func agentOf(ledger: String, sessionId: String, lookUp: Bool) -> Agent {
        let folder = folder(ofSession: sessionId, lookUp: lookUp)
        let id = folder ?? ledger + "#" + sessionId
        if let agent = agents[id] { return agent }
        let session = folder.map(sessionFolder)
        session?.refresh()
        if let folder, trackedTurns[folder] == nil { trackedTurns[folder] = session?.identity(withTurns: true).turns ?? [:] }
        let agent = Agent(id: id, sessionId: sessionId, session: session)
        agents[id] = agent
        agentOrder.append(id)
        return agent
    }

    /// A session folder whose metadata is recent or changed becomes an agent, or its agent reads it again.
    private func track(_ folder: String, sessionId: String) {
        let session = sessionFolder(folder)
        session.refresh()
        if trackedTurns[folder] == nil { trackedTurns[folder] = session.identity(withTurns: true).turns ?? [:] }
        if let agent = agents[folder] {
            agent.session = session
            return
        }
        agents[folder] = Agent(id: folder, sessionId: sessionId, session: session)
        agentOrder.append(folder)
    }

    private func metadataStat(_ folder: String) -> FileStat? {
        FileStat.lstat(OpenBitFunPaths.metadataPath(of: folder)).flatMap { $0.isRegularFile ? $0 : nil }
    }

    /// The session folders whose metadata (or, when tracked, a turn file) changed since the last look. A folder of a
    /// home found while running counts only by the startup rule: its metadata in the window, or a record read.
    private func changedFolders(_ scope: Scope, sinceMs: Int64, newHomes: Set<String>) -> Set<String> {
        let candidates: [(folder: String, turns: Bool)]
        switch scope {
        case .full:
            candidates = indexOrder.compactMap { index[$0] }.map { ($0, trackedTurns[$0] != nil) }
        case .poll(let hotSinceMs):
            candidates = trackedTurns.keys.map { ($0, (metadataStat($0)?.modifiedMs ?? .min) >= hotSinceMs) }
        case .changes(_, let named):
            let indexed = Set(index.values)
            candidates = named.sorted().compactMap { folder in
                guard indexed.contains(folder) || folderOfNewSession(folder) else { return nil }
                return (folder, trackedTurns[folder] != nil)
            }
        }
        var changed: Set<String> = []
        for (folder, turns) in candidates {
            let stat = metadataStat(folder)
            let previous = metadataStats[folder]
            metadataStats[folder] = stat
            if previous == nil, newHomes.contains(where: { folder.hasPrefix($0 + "/") }) {
                if (stat?.modifiedMs ?? -1) >= sinceMs || agents[folder] != nil { changed.insert(folder) }
            } else if previous.map({ $0 != stat }) ?? true {
                changed.insert(folder)
            }
            guard turns, let known = trackedTurns[folder] else { continue }
            let current = sessionFolder(folder).identity(withTurns: true).turns ?? [:]
            if current != known {
                trackedTurns[folder] = current
                changed.insert(folder)
            }
        }
        return changed
    }

    /// A folder the watcher named whose session id has no folder yet: indexed when it is that session's.
    private func folderOfNewSession(_ folder: String) -> Bool {
        let id = (folder as NSString).lastPathComponent
        guard index[id] == nil else { return false }
        missing.remove(id)
        return self.folder(ofSession: id, lookUp: true) == folder
    }

    // MARK: - Ledger files

    /// A ledger read for the first time: its files modified at `sinceMs` or later; the others wait for a change.
    private func readNewLedger(_ ledger: String, sinceMs: Int64) -> [String] {
        knownLedgers.insert(ledger)
        var fresh: [String] = []
        for date in OpenBitFunPaths.ledgerDates(ledger) {
            for path in date.paths {
                filesDiscovered += 1
                let stat = FileStat.lstat(path)
                if (stat?.modifiedMs ?? -1) >= sinceMs {
                    fresh += readFile(ledger: ledger, path: path, lookUp: false, stat: stat)
                } else {
                    files[path] = .some(stat)
                    skipped.insert(path)
                }
            }
        }
        return fresh
    }

    /// Reads one ledger file whole; returns the keys not seen before.
    private func readFile(ledger: String, path: String, lookUp: Bool, stat: FileStat?? = nil) -> [String] {
        let stat = stat ?? FileStat.lstat(path)
        files[path] = .some(stat)
        unreadable.removeAll { $0 == path }
        guard let document = OpenBitFunLedger.read(path) else {
            unreadable.append(path)
            fileMalformed[path] = (ledger, 0)
            return []
        }
        filesRead += 1
        bytesRead += stat?.size ?? 0
        fileMalformed[path] = (ledger, document.malformed)
        var fresh: [String] = []
        for record in document.records where seenKeys.insert(record.key).inserted {
            open[record.key] = Entry(ledger: ledger, record: record, order: nextOrder)
            nextOrder += 1
            openBySession[record.sessionId, default: []].insert(record.key)
            agentOf(ledger: ledger, sessionId: record.sessionId, lookUp: lookUp)
            fresh.append(record.key)
        }
        return fresh
    }

    private func ordered<Keys: Sequence>(_ keys: Keys) -> [String] where Keys.Element == String {
        keys.compactMap { key in open[key].map { (key, $0.order) } }.sorted { $0.1 < $1.1 }.map(\.0)
    }

    // MARK: - Timing

    /// Applies one record's timing; emits it when it is new or gets exact timing (METRICS 4.21 *Updates*), and lets it
    /// go once it cannot change any more (*Settled*).
    private func evaluate(_ key: String, nowMs: Int64?, sinceMs: Int64?, seeded: Bool) {
        guard let entry = open[key] else { return }
        let agent = agentOf(ledger: entry.ledger, sessionId: entry.record.sessionId, lookUp: false)
        if entry.record.isEmpty { return settle(key, agent: agent) }
        let before = entry.state
        let timing = OpenBitFunTiming.evaluate(entry.record, session: agent.session, nowMs: nowMs)
        if timing.kind == .waiting {
            if before == nil { setState(.waiting, of: key) }
            return
        }
        let unemitted = before == nil || before == .waiting
        if !unemitted, timing.kind != .exact { return }
        if unemitted, let sinceMs, timing.endMs < sinceMs { return settle(key, agent: agent) }
        let response = OpenBitFunTiming.response(entry.record, agentId: agent.id, timing: timing)
        if let model = entry.record.model { agent.model = model }
        emitted.append(Emission(record: response, seeded: seeded))
        if let previous = entry.agentId, previous != agent.id, let holder = agents[previous] {
            holder.openEnds[key] = nil
        }
        agent.openEnds[key] = response.endMs
        open[key]?.agentId = agent.id
        if timing.kind == .exact || !Self.canImprove(entry.record, session: agent.session) {
            settle(key, agent: agent)
        } else {
            setState(timing.kind == .usage ? .usage : .untimed, of: key)
        }
    }

    /// An untimed or usage-timed record may still get exact timing: it has a context and a session folder, and its turn
    /// is still in progress (OpenBitFun writes a finished turn's rounds once).
    private static func canImprove(_ record: OpenBitFunRecord, session: OpenBitFunSessionFolder?) -> Bool {
        guard record.hasContext, let session, let last = session.metadata?.lastTurn else { return false }
        return last.turnId == record.turnId && last.inProgress
    }

    private func setState(_ state: State, of key: String) {
        open[key]?.state = state
        if state == .waiting { waiting.insert(key) } else { waiting.remove(key) }
    }

    /// The record cannot change any more: only its key stays.
    private func settle(_ key: String, agent: Agent) {
        guard let entry = open.removeValue(forKey: key) else { return }
        waiting.remove(key)
        openBySession[entry.record.sessionId]?.remove(key)
        if openBySession[entry.record.sessionId]?.isEmpty == true { openBySession[entry.record.sessionId] = nil }
        if let end = agent.openEnds.removeValue(forKey: key) {
            agent.settledEndMs = max(agent.settledEndMs ?? end, end)
        }
    }

    /// Parents (METRICS 6.7; self references and cycles resolve to none) and every agent's phase.
    private func finish() {
        var bySession: [String: Agent] = [:]
        for id in agentOrder {
            guard let agent = agents[id], agent.session != nil else { continue }
            bySession[agent.sessionId] = agent
        }
        for agent in agents.values {
            let parent = agent.isSubagent ? agent.session?.metadata?.parentSessionId : nil
            agent.parentId = parent.flatMap { bySession[$0]?.id }
        }
        let parents = agents.mapValues(\.parentId)
        for agent in agents.values {
            var seen: Set<String> = []
            var current: String? = agent.id
            while let id = current, seen.insert(id).inserted { current = parents[id] ?? nil }
            if current != nil { agent.parentId = nil }
            agent.refresh()
        }
    }
}
