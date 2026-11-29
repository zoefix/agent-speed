import Foundation

/// Follows OpenBitFun for the live monitor (METRICS 4.21): the ledgers and homes of its location list, one reader.
///
/// Not thread-safe: owned by `TranscriptSession` on its serial queue.
final class OpenBitFunSource {
    typealias Upsert = DevinSource.Upsert
    typealias Update = DevinSource.Update

    /// Ledgers own their response keys with ids counting up from here (the history, METRICS 4.21 *History*).
    static let firstFileID: FileID = .min / 16

    let roots: [OpenBitFunRoot]
    private var reader: OpenBitFunReader
    private var seeded = false
    /// Wall-clock milliseconds: the waiting rule (METRICS 4.21 *Timing*) and the 1-second fallback's hot window.
    private let clock: @Sendable () -> Int64
    private var todayStartMs: Int64 = 0
    /// The state each agent was last handed to the engine with.
    private var handed: [String: AgentState] = [:]
    private var emittedKeys: Set<String> = []
    private var canonicalLedgers: [(path: String, canonical: String)] = []
    private var canonicalHomes: [(path: String, canonical: String)] = []
    private(set) var displayRoot = ""

    init(roots: [OpenBitFunRoot], clock: @escaping @Sendable () -> Int64 = { Clock.milliseconds(Date()) }) {
        self.roots = roots
        self.clock = clock
        reader = OpenBitFunReader(roots: roots)
        updateDisplayRoot()
    }

    // MARK: - Availability

    /// A ledger or a home exists (METRICS 4.21 *Roots*).
    var detected: Bool {
        if seeded { return reader.detected }
        let (ledgers, homes) = OpenBitFunPaths.roots(roots)
        return !ledgers.isEmpty || !homes.isEmpty
    }

    var watchedDirectories: [String] { reader.watchedDirectories }
    var unreadableCount: Int { reader.unreadable.count }
    var malformedLines: Int { reader.malformed.values.reduce(0, +) }
    var filesDiscovered: Int { reader.filesDiscovered }
    var filesRead: Int { reader.filesRead }
    var bytesRead: Int64 { reader.bytesRead }

    /// Sessions with a response today, sub-agents not counted (DESIGN 5).
    func activeSessionCount(todayStartMs: Int64) -> Int { reader.sessionCount(todayStartMs: todayStartMs) }

    /// Sub-agent sessions → their parent's agent (METRICS 6.7).
    var parentLinks: [String: String] { reader.parentLinks }

    /// Every agent's state (tests).
    var agentStates: [String: AgentState] { reader.agents.mapValues(\.state) }

    // MARK: - Reading

    /// The startup read (METRICS 4.21 *Reading*).
    func seed(todayStartMs: Int64) -> Update {
        self.todayStartMs = todayStartMs
        reader = OpenBitFunReader(roots: roots)
        handed = [:]
        emittedKeys = []
        reader.startup(sinceMs: sinceMs, nowMs: clock())
        seeded = true
        rememberCanonicalRoots()
        updateDisplayRoot()
        return update(seeded: true)
    }

    /// Reads the ledgers and session folders a set of changed (canonical) paths names.
    func handleChanges(atCanonicalPaths paths: Set<String>) -> Update {
        guard seeded else { return Update() }
        var ledgers: Set<String> = [], folders: Set<String> = []
        for path in paths {
            for (ledger, canonical) in canonicalLedgers where Self.relative(path, to: canonical) != nil {
                ledgers.insert(ledger)
            }
            for (home, canonical) in canonicalHomes {
                guard let relative = Self.relative(path, to: canonical) else { continue }
                let parts = relative.split(separator: "/", omittingEmptySubsequences: true)
                guard parts.count >= 4, parts[0] == "projects", parts[2] == "sessions" else { continue }
                folders.insert(((((home as NSString).appendingPathComponent("projects") as NSString)
                    .appendingPathComponent(String(parts[1])) as NSString).appendingPathComponent("sessions") as NSString)
                    .appendingPathComponent(String(parts[3])))
            }
        }
        guard !ledgers.isEmpty || !folders.isEmpty else { return Update() }
        reader.cycle(nowMs: clock(), sinceMs: sinceMs, scope: .changes(ledgers: ledgers, folders: folders))
        return update(seeded: false)
    }

    /// The 1-second fallback: ledger files and tracked sessions that changed in the hot window.
    func poll() -> Update {
        guard seeded else { return Update() }
        let now = clock()
        reader.cycle(nowMs: now, sinceMs: sinceMs, scope: .poll(hotSinceMs: now - TranscriptSession.hotWindowMs))
        return update(seeded: false)
    }

    /// Periodic check (every 10 s): the roots resolved again, every session folder checked, waiting records retried.
    func rediscover(todayStartMs: Int64) -> Update {
        self.todayStartMs = todayStartMs
        guard seeded else { return seed(todayStartMs: todayStartMs) }
        reader.cycle(nowMs: clock(), sinceMs: sinceMs, scope: .full)
        rememberCanonicalRoots()
        updateDisplayRoot()
        return update(seeded: false)
    }

    // MARK: - Helpers

    private var sinceMs: Int64 { todayStartMs - TranscriptSession.startupLookbackMs }

    private func update(seeded: Bool) -> Update {
        var update = Update()
        for emission in reader.emitted {
            let record = emission.record
            let isCompletion = emittedKeys.insert(record.key).inserted
            let project = reader.agents[record.agentId]?.project ?? record.agentId
            update.upserts.append(Upsert(upsert: ResponseUpsert(record: record, isCompletion: isCompletion),
                                         project: project, seeded: seeded || emission.seeded))
        }
        for (id, agent) in reader.agents {
            let state = agent.state
            guard handed[id] != state else { continue }
            handed[id] = state
            update.agents[id] = state
        }
        return update
    }

    private func rememberCanonicalRoots() {
        canonicalLedgers = reader.ledgers.map { ($0, LocationPaths.resolved($0)) }
        canonicalHomes = reader.homes.map { ($0, LocationPaths.resolved($0)) }
    }

    /// The source row's path: the first root that names a ledger or a home now, else the first root (METRICS 2.1).
    private func updateDisplayRoot() {
        displayRoot = (roots.first { root in
            let (ledger, home) = root.resolved
            return ledger != nil || home != nil
        } ?? roots.first)?.displayFolder ?? ""
    }

    /// The part of `path` inside `folder`, nil when it is not inside.
    private static func relative(_ path: String, to folder: String) -> Substring? {
        let prefix = folder == "/" ? "/" : folder + "/"
        return path.hasPrefix(prefix) ? path.dropFirst(prefix.count) : nil
    }
}
