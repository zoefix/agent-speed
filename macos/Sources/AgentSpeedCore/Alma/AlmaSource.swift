import Foundation

extension LiveMonitor {
    public nonisolated static var defaultAlmaRoot: URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Alma")
    }

    public nonisolated static func almaLocationExists(_ url: URL) -> Bool {
        FileStat.lstat(url.appendingPathComponent("chat_threads.db").path)?.isRegularFile == true
    }
}

extension MonitorConfiguration {
    var almaRoots: [String] {
        let root = almaHome?.appendingPathComponent("Library/Application Support/Alma") ?? LiveMonitor.defaultAlmaRoot
        return LocationPaths.unique(locations[.alma].map { LocationPaths.resolved($0.path ?? root.path) })
    }
}

/// One reader per monitor or history worker. When only the proxy grows, don't reopen SQLite.
final class AlmaSource {
    private let roots: [String]
    private let enabled: Set<SourceKind>
    private let automatic: String?
    private let timing: OpenCodexTiming?
    private var stamps: [String: FileStat] = [:]
    private var rows: [String: [AlmaDatabase.Call]] = [:]
    private var incomplete = Set<String>()
    private var since: Int64?
    private var historyEntries: [DevinHistoryEntry]?
    private(set) var records: [ResponseRecord] = []
    private(set) var agents: [String: AgentState] = [:]
    private(set) var unreadable = 0
    private(set) var discovered = 0
    private(set) var scans = 0
    private(set) var withdrawn = Set<String>()
    private(set) var duplicateSessions: [String: SourceKind] = [:]

    init?(_ configuration: MonitorConfiguration, live: Bool) {
        enabled = configuration.enabledSources.intersection(TranscriptFolder.alma.sources)
        guard !enabled.isEmpty else { return nil }
        roots = configuration.almaRoots
        if configuration.locations[.alma].contains(.automatic) {
            let home = configuration.almaHome ?? FileManager.default.homeDirectoryForCurrentUser
            automatic = roots.first
            timing = OpenCodexTiming(path: home.appendingPathComponent(".opencodex/usage.jsonl").path, live: live)
        } else {
            automatic = nil
            timing = nil
        }
    }

    var location: (path: String, available: Bool) {
        let found = roots.first { LiveMonitor.almaLocationExists(URL(fileURLWithPath: $0)) }
        return (found ?? roots.first ?? "", found != nil)
    }

    @discardableResult
    func refresh(since lower: Int64?) -> Bool {
        var changed = false
        if since != lower {
            since = lower
            stamps.removeAll()
        }
        var automaticReady = false
        unreadable = 0
        discovered = 0
        for root in roots {
            let path = root + "/chat_threads.db"
            guard let stat = FileStat.databaseStat(path) else { continue }
            discovered += 1
            if stamps[path] == stat {
                if incomplete.contains(path) { unreadable += 1 }
                else if root == automatic { automaticReady = true }
                continue
            }
            do {
                // Match against all sibling ledgers before applying the switches. A disabled source
                // can still make a timing ambiguous, but its records never enter the engine or history.
                let sources = root == automatic ? Set(TranscriptFolder.alma.sources) : enabled
                let snapshot = try AlmaDatabase.read(path, since: lower, sources: sources)
                scans += 1
                if snapshot.incomplete.isEmpty {
                    if root == automatic { automaticReady = true }
                    incomplete.remove(path)
                    rows[path] = snapshot.calls
                } else {
                    incomplete.insert(path)
                    unreadable += 1
                    let held = (rows[path] ?? []).filter { snapshot.incomplete.contains($0.record.source) }
                    rows[path] = held + snapshot.calls.filter { !snapshot.incomplete.contains($0.record.source) }
                }
                stamps[path] = stat
                changed = true
            } catch {
                // Keep the previous snapshot and retry even if the writer releases a lock without another write.
                unreadable += 1
            }
        }
        let local = automatic.flatMap { rows[$0 + "/chat_threads.db"] } ?? []
        if automaticReady, local.contains(where: { enabled.contains($0.record.source) }),
           timing?.refresh(since: lower) == true { changed = true }
        guard changed else { return false }
        var keys = Set<String>()
        var responses = Set<String>()
        var duplicates = Set<String>()
        duplicateSessions.removeAll()
        var next: [ResponseRecord] = []
        for root in roots {
            let path = root + "/chat_threads.db"
            let calls = (rows[path] ?? []).filter { call in
                guard keys.insert(call.record.key).inserted else { return false }
                guard let id = call.responseID, !id.isEmpty else { return true }
                guard responses.insert(id).inserted else {
                    duplicates.insert(call.record.key)
                    if enabled.contains(call.record.source) {
                        duplicateSessions["alma:" + call.record.agentId] = call.record.source
                    }
                    return false
                }
                return true
            }
            let enriched = root == automatic && !incomplete.contains(path) ? timing?.enrich(calls) : nil
            next += (enriched ?? calls.map(\.record)).filter { enabled.contains($0.source) }
        }
        for record in next { duplicateSessions["alma:" + record.agentId] = nil }
        next.sort { ($0.endMs, $0.key) < ($1.endMs, $1.key) }
        guard next != records else { return false }
        withdrawn = duplicates.intersection(records.map(\.key))
        historyEntries = nil
        records = next
        return true
    }

    func poll(todayStartMs: Int64, seed: Bool) -> DevinSource.Update {
        withdrawn.removeAll()
        let previous = records
        guard refresh(since: todayStartMs - ResponseTiming.maxIntervalMs) || seed else { return .init() }
        let old = Dictionary(uniqueKeysWithValues: previous.map { ($0.key, $0) })
        var update = DevinSource.Update()
        for record in records {
            let id = record.agentId
            var state = update.agents[id] ?? AgentState(source: record.source)
            state.model = record.model
            state.noteLine(at: record.endMs)
            update.agents[id] = state
            if seed || old[record.key] != record {
                let upsert = ResponseUpsert(record: record, isCompletion: old[record.key] == nil)
                update.upserts.append(.init(upsert: upsert, project: "", seeded: seed))
            }
        }
        update.removedAgents = agents.keys.filter { update.agents[$0] == nil }
        agents = update.agents
        return update
    }

    /// History identity includes the interval: a late unique proxy match can change timing without changing usage.
    func history() -> [DevinHistoryEntry] {
        if let historyEntries { return historyEntries }
        let sessions = Dictionary(grouping: records, by: \.agentId)
        let entries = sessions.sorted { $0.key < $1.key }.map { id, calls in
            var hash = KeyHash.offsetBasis
            for call in calls {
                let u = call.usage
                let fields = [call.key, call.model ?? "", String(call.startMs ?? -1), String(call.endMs),
                              String(call.firstMs ?? -1), String(u.input), String(u.cachedInput),
                              String(u.cacheWriteInput), String(u.output), String(u.reasoning)]
                hash = (hash ^ KeyHash.fnv1a(fields.joined(separator: "\u{0}"))) &* KeyHash.prime
            }
            return DevinHistoryEntry(key: "alma:" + id, records: calls, size: Int64(calls.count),
                                     modified: Int64(bitPattern: hash), fileID: .min / 64)
        }
        historyEntries = entries
        return entries
    }
}
