import Foundation

/// Default data locations (METRICS 2). Safe to call from any thread.
enum TranscriptLocations {
    static var defaultCodexRoot: URL {
        if let home = environment("CODEX_HOME") {
            return URL(fileURLWithPath: home, isDirectory: true).appendingPathComponent("sessions", isDirectory: true)
        }
        return home.appendingPathComponent(".codex/sessions", isDirectory: true)
    }

    static var defaultClaudeRoot: URL {
        if let directory = environment("CLAUDE_CONFIG_DIR") {
            return URL(fileURLWithPath: directory, isDirectory: true).appendingPathComponent("projects", isDirectory: true)
        }
        return home.appendingPathComponent(".claude/projects", isDirectory: true)
    }

    static var defaultDshRoot: URL {
        if let home = environment("DSH_HOME") {
            return URL(fileURLWithPath: home, isDirectory: true).appendingPathComponent("sessions", isDirectory: true)
        }
        return home.appendingPathComponent(".dsh/sessions", isDirectory: true)
    }

    /// The folder that contains `opencode.db`.
    static var defaultOpencodeRoot: URL {
        if let data = environment("XDG_DATA_HOME") {
            return URL(fileURLWithPath: data, isDirectory: true).appendingPathComponent("opencode", isDirectory: true)
        }
        return home.appendingPathComponent(".local/share/opencode", isDirectory: true)
    }

    /// Gemini CLI's `tmp` folders: `<home>/.gemini/tmp` and, for its macOS seatbelt sandbox (v0.63+),
    /// `<home>/.cache/.gemini/tmp`, where `<home>` is `$GEMINI_CLI_HOME`, else the user's home (METRICS 2).
    static var defaultGeminiRoots: [URL] {
        geminiRoots(cliHome: environment("GEMINI_CLI_HOME"))
    }

    static func geminiRoots(cliHome: String?) -> [URL] {
        let base = cliHome.map { URL(fileURLWithPath: $0, isDirectory: true) } ?? home
        return [
            base.appendingPathComponent(".gemini/tmp", isDirectory: true),
            base.appendingPathComponent(".cache/.gemini/tmp", isDirectory: true),
        ]
    }

    /// omp's automatic roots (METRICS 2, 4.7): the default root, then one per named profile, without duplicates.
    static var defaultOmpRoots: [URL] {
        ompRoots(environment: ProcessInfo.processInfo.environment, home: home)
    }

    /// `<cfg>` = `$PI_CONFIG_DIR`, else `.omp`. The default root is `$PI_CODING_AGENT_DIR/sessions`, else
    /// `$XDG_DATA_HOME/omp/sessions` when `$XDG_DATA_HOME/omp` exists, else `~/<cfg>/agent/sessions`. Profiles are the
    /// folders in `~/<cfg>/profiles` and `$XDG_DATA_HOME/omp/profiles`; each reads `$XDG_DATA_HOME/omp/profiles/<name>/
    /// sessions` when that folder exists, else `~/<cfg>/profiles/<name>/agent/sessions`.
    static func ompRoots(environment: [String: String], home: URL) -> [URL] {
        func value(_ name: String) -> String? {
            guard let value = environment[name], !value.isEmpty else { return nil }
            return value
        }
        let configName = String((value("PI_CONFIG_DIR") ?? ".omp").drop(while: { $0 == "/" || $0 == "\\" }))
        let config = home.appendingPathComponent(configName, isDirectory: true)
        let xdg = value("XDG_DATA_HOME").map {
            URL(fileURLWithPath: $0, isDirectory: true).appendingPathComponent("omp", isDirectory: true)
        }
        var roots: [URL]
        if let agent = value("PI_CODING_AGENT_DIR") {
            roots = [URL(fileURLWithPath: agent, isDirectory: true).appendingPathComponent("sessions", isDirectory: true)]
        } else if let xdg, isDirectory(xdg.path) {
            roots = [xdg.appendingPathComponent("sessions", isDirectory: true)]
        } else {
            roots = [config.appendingPathComponent("agent/sessions", isDirectory: true)]
        }
        var names = Set(subdirectories(of: config.appendingPathComponent("profiles", isDirectory: true)))
        if let xdg { names.formUnion(subdirectories(of: xdg.appendingPathComponent("profiles", isDirectory: true))) }
        for name in names.sorted(by: { $0.unicodeScalars.lexicographicallyPrecedes($1.unicodeScalars) }) {
            if let profile = xdg?.appendingPathComponent("profiles", isDirectory: true).appendingPathComponent(name, isDirectory: true),
               isDirectory(profile.path) {
                roots.append(profile.appendingPathComponent("sessions", isDirectory: true))
            } else {
                roots.append(config.appendingPathComponent("profiles", isDirectory: true)
                    .appendingPathComponent(name, isDirectory: true).appendingPathComponent("agent/sessions", isDirectory: true))
            }
        }
        var seen: Set<String> = []
        return roots.filter { seen.insert(TranscriptDiscovery.normalizedRoot($0.standardizedFileURL.path)).inserted }
    }

    /// Antigravity's automatic folders (METRICS 2, 4.8): the native stores (CLI, desktop app and IDE extensions, IDE
    /// 2.x), which no environment variable moves, then T3 Code's, then Orca's session folder.
    static var defaultAntigravityStores: [URL] {
        antigravityStores(environment: ProcessInfo.processInfo.environment, home: home)
    }

    /// The native stores of `<home>/.gemini`, then `<t3>/userdata/providers/antigravity/<instance>/antigravity-acp` for
    /// every real (not symlinked) instance folder whose store has a `conversations` folder, in ordinal order, then
    /// Orca's session folder, whether or not it exists.
    static func antigravityStores(environment: [String: String], home: URL) -> [URL] {
        let gemini = home.appendingPathComponent(".gemini", isDirectory: true)
        var stores = ["antigravity-cli", "antigravity", "antigravity-ide"].map { gemini.appendingPathComponent($0, isDirectory: true) }
        if let t3 = t3CodeHome(environment: environment, home: home.path) {
            let providers = URL(fileURLWithPath: t3, isDirectory: true)
                .appendingPathComponent("userdata/providers/antigravity", isDirectory: true)
            stores += subdirectories(of: providers)
                .sorted { $0.unicodeScalars.lexicographicallyPrecedes($1.unicodeScalars) }
                .map { providers.appendingPathComponent($0, isDirectory: true).appendingPathComponent("antigravity-acp", isDirectory: true) }
                .filter { isDirectory($0.appendingPathComponent("conversations", isDirectory: true).path) }
        }
        return stores + [home.appendingPathComponent(orcaSessionsFolder, isDirectory: true)]
    }

    /// Whether a folder is Orca's session folder, one root whose slots are stores (METRICS 4.8). Only the automatic
    /// entry reads it so: a user location naming it is a store.
    static func isOrcaSessions(_ folder: String) -> Bool {
        TranscriptDiscovery.normalizedRoot(folder).hasSuffix("/" + orcaSessionsFolder)
    }

    /// Whether a store is a slot of an Orca session folder, by the names of the folders above it however its root was
    /// given: `agy-sessions`, or `sessions` inside `.gemini` (METRICS 4.8).
    static func isOrcaSlot(_ store: String) -> Bool {
        let parent = (store as NSString).deletingLastPathComponent
        switch (parent as NSString).lastPathComponent {
        case "agy-sessions": return true
        case "sessions": return ((parent as NSString).deletingLastPathComponent as NSString).lastPathComponent == ".gemini"
        default: return false
        }
    }

    /// The root an automatic folder names: Orca's session folder itself, a store its `conversations` folder.
    static func antigravityRoot(_ folder: URL) -> URL {
        isOrcaSessions(folder.path) ? folder : antigravityConversations(folder)
    }

    /// T3 Code's base folder `<t3>` (METRICS 4.8): `$T3CODE_HOME` trimmed, `~` alone or a leading `~/` or `~\` meaning
    /// the home folder, when that is an absolute path (nil otherwise: T3 Code resolves it against its working folder);
    /// unset or blank, `~/.t3`.
    static func t3CodeHome(environment: [String: String], home: String) -> String? {
        let raw = (environment["T3CODE_HOME"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if raw.isEmpty { return (home as NSString).appendingPathComponent(".t3") }
        var value = raw
        if raw == "~" {
            value = home
        } else if raw.hasPrefix("~/") || raw.hasPrefix("~\\") {
            value = (home as NSString).appendingPathComponent(String(raw.dropFirst(2)))
        }
        return value.hasPrefix("/") ? value : nil
    }

    /// The `conversations` folder of a store; a folder that is itself called `conversations` is used directly.
    static func antigravityConversations(_ folder: URL) -> URL {
        let normalized = URL(fileURLWithPath: TranscriptDiscovery.normalizedRoot(folder.path), isDirectory: true)
        if normalized.lastPathComponent == "conversations" { return normalized }
        return normalized.appendingPathComponent("conversations", isDirectory: true)
    }

    /// False for the `conversations` folder of a `*-backup` store, which is never read (METRICS 4.8).
    static func isReadableAntigravityRoot(_ conversations: String) -> Bool {
        let store = (TranscriptDiscovery.normalizedRoot(conversations) as NSString).deletingLastPathComponent
        return !(store as NSString).lastPathComponent.hasSuffix("-backup")
    }

    /// `config/config.json` in the folder that holds an Antigravity store; for Orca's session folder the home's
    /// `.gemini`, as Orca passes agy no `--gemini-dir` (EXECUTION-MODES, Configured values; METRICS 4.8).
    static func antigravityConfig(ofRoot root: String) -> String {
        let root = TranscriptDiscovery.normalizedRoot(root)
        if isOrcaSessions(root) { return root.dropLast(orcaSessionsFolder.count) + ".gemini/config/config.json" }
        let store = (root as NSString).deletingLastPathComponent
        return ((store as NSString).deletingLastPathComponent as NSString).appendingPathComponent("config/config.json")
    }

    /// `<home>/.gemini/settings.json`, where `<home>` is `$GEMINI_CLI_HOME`, else the user's home (METRICS 2).
    static var defaultGeminiSettings: String {
        (environment("GEMINI_CLI_HOME").map { URL(fileURLWithPath: $0, isDirectory: true) } ?? home)
            .appendingPathComponent(".gemini/settings.json").path
    }

    /// WorkBuddy's data folders (METRICS 2, 4.9). `WORKBUDDY_CONFIG_DIR` and `CODEBUDDY_CONFIG_DIR` are not honoured.
    static var defaultWorkBuddyDataFolder: URL { home.appendingPathComponent(".workbuddy", isDirectory: true) }
    static var defaultWorkBuddyAiDataFolder: URL { home.appendingPathComponent(".workbuddy-ai", isDirectory: true) }

    /// The `projects` folder of a WorkBuddy data folder; a folder that is itself called `projects` is used directly.
    static func workbuddyProjects(_ folder: URL) -> URL {
        var path = folder.path
        while path.count > 1, path.hasSuffix("/") || path.hasSuffix("\\") { path.removeLast() }
        let normalized = URL(fileURLWithPath: path, isDirectory: true)
        if normalized.lastPathComponent == "projects" { return normalized }
        return normalized.appendingPathComponent("projects", isDirectory: true)
    }

    /// CodeBuddy Code's config folder (METRICS 4.20): `$CODEBUDDY_CONFIG_DIR` when it is not blank, used as it is, else
    /// `~/.codebuddy`.
    static var defaultCodebuddyCodeConfigFolder: URL {
        codebuddyCodeConfigFolder(environment: ProcessInfo.processInfo.environment, home: home)
    }

    static func codebuddyCodeConfigFolder(environment: [String: String], home: URL) -> URL {
        if let value = visibleValue(environment["CODEBUDDY_CONFIG_DIR"]) {
            return URL(fileURLWithPath: value, isDirectory: true)
        }
        return home.appendingPathComponent(".codebuddy", isDirectory: true)
    }

    /// Command Code's `projects` folder (METRICS 4.22): `<home>/.commandcode/projects`, with `<home>` = `$HOME` when it
    /// is not blank, used as it is, else the home folder. No variable of Command Code's own moves it.
    static var defaultCommandCodeRoot: URL {
        commandCodeRoot(environment: ProcessInfo.processInfo.environment, home: home)
    }

    static func commandCodeRoot(environment: [String: String], home: URL) -> URL {
        let base = visibleValue(environment["HOME"]).map { URL(fileURLWithPath: $0, isDirectory: true) } ?? home
        return base.appendingPathComponent(".commandcode/projects", isDirectory: true)
    }

    /// Qianwen Go's data root (METRICS 4.23): `~/Library/Application Support/Qianwen/qwen-agent`.
    static var defaultQianwenGoRoot: URL { QianwenGoPaths.automaticRoot(home: home) }

    /// The data folder whose `projects` folder is `root`: a WorkBuddy source is detected when it exists.
    static func workbuddyDataFolder(ofRoot root: String) -> String {
        (TranscriptDiscovery.normalizedRoot(root) as NSString).deletingLastPathComponent
    }

    static var defaultZcodeRoot: URL {
        let base = environment("ZCODE_DATA_BASE_DIR").map { URL(fileURLWithPath: $0, isDirectory: true) } ?? home
        return base.appendingPathComponent(".zcode/cli/db", isDirectory: true)
    }

    static var defaultKimiRoot: URL {
        let base = environment("KIMI_CODE_HOME").map { URL(fileURLWithPath: $0, isDirectory: true) }
            ?? home.appendingPathComponent(".kimi-code", isDirectory: true)
        return base.appendingPathComponent("sessions", isDirectory: true)
    }

    static var defaultGrokBuildRoot: URL {
        let base = environment("GROK_HOME").map { URL(fileURLWithPath: $0, isDirectory: true) }
            ?? home.appendingPathComponent(".grok", isDirectory: true)
        return base.appendingPathComponent("sessions", isDirectory: true)
    }

    /// Pi's automatic roots (METRICS 2, 4.13) for this process's environment and home folder.
    static var defaultPiRoots: [URL] { PiHome.current.allRoots }

    /// OpenClaw's state folders (METRICS 2, 4.14) for this process's environment and home folder.
    static var defaultOpenclawRoots: [URL] { OpenClawHome.current.stateFolders }

    /// The Hermes Agent home (METRICS 2, 4.15) for this process's environment and home folder.
    static var defaultHermesHome: URL { URL(fileURLWithPath: HermesHome.current.folder, isDirectory: true) }

    /// Factory Droid's sessions folder (METRICS 2, 4.16); no environment variable moves it.
    static var defaultDroidRoot: URL { DroidPaths.defaultRoot(home: home) }

    /// Devin's automatic root (METRICS 2, 4.17): the CLI database.
    static var defaultDevinRoots: [DevinRoot] {
        DevinPaths.automaticRoots(environment: ProcessInfo.processInfo.environment, home: home.path)
    }

    /// Qoder IDE's automatic roots (METRICS 2, 4.18): the database of each edition.
    static var defaultQoderRoots: [QoderRoot] { QoderPaths.automaticRoots(home: home.path) }

    /// OpenBitFun's automatic roots (METRICS 2, 4.21): the ledger of its user data folder and its home.
    static var defaultOpenbitfunRoots: [OpenBitFunRoot] {
        OpenBitFunPaths.automaticRoots(environment: ProcessInfo.processInfo.environment, home: home.path)
    }

    /// MiniMax Code's automatic roots (METRICS 2, 4.24): the runtime's data folder, then every profile folder.
    static var defaultMinimaxRoots: [MinimaxRoot] {
        MinimaxPaths.automaticRoots(environment: ProcessInfo.processInfo.environment, home: home.path)
    }

    /// Alma's automatic data folder (METRICS 2, 4.25).
    static var defaultAlmaRoots: [String] {
        AlmaPaths.automaticFolders(environment: ProcessInfo.processInfo.environment, home: home.path)
    }

    /// Qoder CLI's automatic roots (METRICS 2, 4.19): the `projects` folder of each edition's config folder.
    static var defaultQoderCliRoots: [URL] {
        QoderPaths.cliRoots(environment: ProcessInfo.processInfo.environment, home: home.path)
            .map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    static func sessionsFolder(_ folder: URL) -> URL {
        folder.lastPathComponent == "sessions" ? folder : folder.appendingPathComponent("sessions", isDirectory: true)
    }

    /// Default roots of a family; Gemini CLI has two, omp one per profile, Antigravity one per store and Orca's session
    /// folder, Pi its own and PI-Desktop's.
    static func defaultRoots(for family: TranscriptFamily) -> [URL] {
        switch family {
        case .codex: [defaultCodexRoot]
        case .claude: [defaultClaudeRoot]
        case .dsh: [defaultDshRoot]
        case .gemini: defaultGeminiRoots
        case .omp: defaultOmpRoots
        case .antigravity: defaultAntigravityStores.map(antigravityRoot)
        case .workbuddy: [workbuddyProjects(defaultWorkBuddyDataFolder)]
        case .workbuddyAi: [workbuddyProjects(defaultWorkBuddyAiDataFolder)]
        case .kimi: [defaultKimiRoot]
        case .grokBuild: [defaultGrokBuildRoot]
        case .pi: defaultPiRoots
        case .droid: [defaultDroidRoot]
        case .qoderCli: defaultQoderCliRoots
        case .codebuddyCode: [defaultCodebuddyCodeConfigFolder.appendingPathComponent("projects", isDirectory: true)]
        case .commandCode: [defaultCommandCodeRoot]
        case .qianwenGo: [defaultQianwenGoRoot]
        }
    }

    private static var home: URL { FileManager.default.homeDirectoryForCurrentUser }

    /// Orca's session folder in a home (METRICS 4.8): `<data>/orca/agy-sessions`, `<data>` being Electron's app data
    /// folder.
    private static let orcaSessionsFolder = "Library/Application Support/orca/agy-sessions"

    private static func environment(_ name: String) -> String? {
        guard let value = ProcessInfo.processInfo.environment[name], !value.isEmpty else { return nil }
        return value
    }

    /// A variable's value unless it is unset or blank (METRICS 4.9 *Blank*).
    private static func visibleValue(_ value: String?) -> String? {
        guard let value, value.unicodeScalars.contains(where: { !JSONScanner.isPythonWhitespace($0.value) }) else {
            return nil
        }
        return value
    }

    private static func isDirectory(_ path: String) -> Bool {
        FileStat.stat(path)?.isDirectory == true
    }

    /// Names of the real (not symlinked) folders inside `folder`.
    private static func subdirectories(of folder: URL) -> [String] {
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: folder.path) else { return [] }
        return names.filter { FileStat.lstat(folder.appendingPathComponent($0).path)?.isDirectory == true }
    }
}
