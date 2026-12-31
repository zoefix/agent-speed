import Foundation

/// What file-based agents show beyond their own facts: configured values, WorkBuddy's session-current effort, and the
/// effort and project of PI-Desktop's sessions. Files are checked at startup and at every rediscovery and read again
/// only when their size or modification time changed.
///
/// Not thread-safe: owned by `TranscriptSession` on its serial queue.
final class AgentModeContext {
    private struct Watched<Value: Equatable> {
        let path: String
        let read: (String) -> Value
        var value: Value
        private var signature: [Int64]?

        init(path: String, empty: Value, read: @escaping (String) -> Value) {
            self.path = path
            self.read = read
            value = empty
        }

        /// True when the value changed.
        mutating func refresh() -> Bool {
            let stat = FileStat.lstat(path)
            let current = stat.map { [$0.size, $0.modifiedNs] }
            guard current != signature else { return false }
            signature = current
            let next = read(path)
            defer { value = next }
            return next != value
        }
    }

    /// What an app's own database says about its sessions: WorkBuddy's `workbuddy.db` beside one `projects` folder,
    /// PI-Desktop's `pi.sqlite` beside one `sessions` folder.
    private struct SessionStore<Value: Equatable> {
        let path: String
        let read: (_ path: String, _ sessions: [String]) -> [String: Value]
        private var stat: FileStat?
        private var walStat: FileStat?
        private(set) var values: [String: Value] = [:]
        private var queried: Set<String> = []

        init(path: String, read: @escaping (_ path: String, _ sessions: [String]) -> [String: Value]) {
            self.path = path
            self.read = read
        }

        /// Queries when the file changed, else only the sessions not queried yet. True when a value changed.
        mutating func refresh(sessions: Set<String>) -> Bool {
            let current = FileStat.lstat(path), wal = FileStat.lstat(path + "-wal")
            let changed = current != stat || wal != walStat
            let pending = changed ? sessions : sessions.subtracting(queried)
            guard !pending.isEmpty else {
                (stat, walStat) = (current, wal)
                return false
            }
            let answers = read(path, pending.sorted())
            (stat, walStat) = (current, wal)
            queried.formUnion(pending)
            var updated = false
            for session in pending {
                let value = answers[session]
                if value != values[session] { updated = true }
                values[session] = value
            }
            return updated
        }
    }

    private var rootFiles: [String: Watched<ExecutionModes>] = [:]
    private var codexRoots: Set<String> = []
    /// Gemini CLI's settings files by path, and the file of each Gemini root (several roots can share one).
    private var gemini: [String: Watched<ConfiguredModes.GeminiEfforts>] = [:]
    private var geminiFiles: [String: String] = [:]
    private var workBuddy: [String: SessionStore<ExecutionModes>] = [:]
    /// By the path of the database; only folders with sessions that were read.
    private var piDesktop: [String: SessionStore<PiDesktopSession>] = [:]

    /// `roots`: the enabled roots; a disabled source's files are not read. `geminiSettings`: the settings file of each
    /// Gemini CLI root (METRICS 2.1).
    init(roots: [(family: TranscriptFamily, path: String)], geminiSettings: [String: String]) {
        for root in roots {
            switch root.family {
            case .codex:
                codexRoots.insert(root.path)
                watchCodex(root.path)
            case .antigravity:
                rootFiles[root.path] = Watched(path: TranscriptLocations.antigravityConfig(ofRoot: root.path), empty: .empty,
                                               read: ConfiguredModes.antigravity(path:))
            case .workbuddy, .workbuddyAi:
                let folder = TranscriptLocations.workbuddyDataFolder(ofRoot: root.path)
                rootFiles[root.path] = Watched(path: (folder as NSString).appendingPathComponent("settings.json"), empty: .empty,
                                               read: ConfiguredModes.workBuddy(path:))
                workBuddy[root.path] = SessionStore(path: (folder as NSString).appendingPathComponent("workbuddy.db"),
                                                    read: SessionModes.workBuddy(databasePath:sessions:))
            case .codebuddyCode:
                // Only the configured value: the CLI keeps no session database (EXECUTION-MODES).
                let folder = TranscriptLocations.workbuddyDataFolder(ofRoot: root.path)
                rootFiles[root.path] = Watched(path: (folder as NSString).appendingPathComponent("settings.json"), empty: .empty,
                                               read: ConfiguredModes.workBuddy(path:))
            case .gemini:
                guard let file = geminiSettings[root.path] else { break }
                geminiFiles[root.path] = file
                if gemini[file] == nil {
                    gemini[file] = Watched(path: file, empty: ConfiguredModes.GeminiEfforts(), read: ConfiguredModes.gemini(path:))
                }
            default:
                break
            }
        }
    }

    /// Codex's roots, when Orca's accounts changed them (METRICS 4.2): each has a `config.toml` of its own.
    func setCodexRoots(_ roots: [String]) {
        for root in codexRoots.subtracting(roots) { rootFiles[root] = nil }
        for root in Set(roots).subtracting(codexRoots) { watchCodex(root) }
        codexRoots = Set(roots)
    }

    private func watchCodex(_ root: String) {
        rootFiles[root] = Watched(path: ConfiguredModes.codexConfigPath(sessionsRoot: root), empty: .empty,
                                  read: ConfiguredModes.codex(path:))
    }

    /// `workBuddySessions`: the main sessions of each WorkBuddy root; `piDesktopSessions`: PI-Desktop's by the database
    /// that knows them. True when any value changed.
    func refresh(workBuddySessions: [String: Set<String>] = [:], piDesktopSessions: [String: Set<String>] = [:]) -> Bool {
        var changed = false
        for root in rootFiles.keys where rootFiles[root]?.refresh() == true { changed = true }
        for file in gemini.keys where gemini[file]?.refresh() == true { changed = true }
        for root in workBuddy.keys where workBuddy[root]?.refresh(sessions: workBuddySessions[root] ?? []) == true { changed = true }
        piDesktop = piDesktop.filter { piDesktopSessions[$0.key] != nil }
        for (database, sessions) in piDesktopSessions {
            var store = piDesktop[database] ?? SessionStore(path: database, read: PiDesktopSession.read(database:sessions:))
            if store.refresh(sessions: sessions) { changed = true }
            piDesktop[database] = store
        }
        return changed
    }

    /// The configured facts of an agent found under `root`, from that root's files; Gemini's depend on its model.
    func configured(family: TranscriptFamily, root: String, model: String?) -> ExecutionModes {
        guard family == .gemini else { return rootFiles[root]?.value ?? .empty }
        return geminiFiles[root].flatMap { gemini[$0] }?.value.modes(model: model) ?? .empty
    }

    /// The session-current fact of a WorkBuddy transcript.
    func session(root: String, sessionId: String) -> ExecutionModes {
        workBuddy[root]?.values[sessionId] ?? .empty
    }

    /// The project and session-current effort of a PI-Desktop transcript.
    func piDesktopSession(ofTranscript path: String) -> PiDesktopSession? {
        guard !piDesktop.isEmpty else { return nil }
        return piDesktop[PiDesktopSession.database(ofTranscript: path)]?.values[PiDesktopSession.id(ofTranscript: path)]
    }

    /// A source's configured value, where it has one per source.
    func sourceConfigured(root: String?) -> ExecutionModes {
        root.flatMap { rootFiles[$0]?.value } ?? .empty
    }
}
