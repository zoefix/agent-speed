import Foundation

/// The agent-process rows of METRICS 10.5: which source, if any, a process runs.
struct AgentProcessRules: Sendable {
    static let scriptHosts: Set<String> = ["node", "nodejs", "bun", "deno"]
    /// Arguments of a Python host that mark Hermes Agent: its launcher bootstrap, `hermes_cli` and its ACP adapter.
    static let hermesMarkers = ["hermes_bootstrap", "hermes_cli", "acp_adapter"]
    /// Console scripts that run Hermes Agent on a Python host.
    static let hermesScripts: Set<String> = ["hermes", "hermes-agent", "hermes-acp"]

    let platform: TrafficPlatform
    /// `claudeDesktopApp`, normalized.
    let claudeDesktopAppPrefixes: [String]

    init(platform: TrafficPlatform) {
        self.platform = platform
        claudeDesktopAppPrefixes = Self.claudeDesktopApp(platform).map { platform.normalize($0) }
    }

    private var claudeDesktopCode: [String] {
        platform.isWindows
            ? ["%LOCALAPPDATA%/Claude/claude-code/", "%LOCALAPPDATA%/Claude-3p/claude-code/", "%APPDATA%/Claude/claude-code/"]
            : ["~/Library/Application Support/Claude/claude-code/"]
    }

    private static func claudeDesktopApp(_ platform: TrafficPlatform) -> [String] {
        platform.isWindows ? ["%LOCALAPPDATA%/AnthropicClaude/"] : ["/Applications/Claude.app/Contents/MacOS/Claude"]
    }

    /// Desktop apps' own executables, never agent processes.
    private var desktopApps: [String] {
        platform.isWindows
            ? ["%LOCALAPPDATA%/AnthropicClaude/", "%LOCALAPPDATA%/Programs/Devin/Devin.exe"]
            : ["/Applications/Claude.app/Contents/MacOS/Claude", "/Applications/ChatGPT.app/Contents/MacOS/ChatGPT",
               "/Applications/Codex.app/Contents/MacOS/Codex", "/Applications/OpenCode.app/Contents/MacOS/OpenCode",
               "/Applications/Antigravity.app/Contents/MacOS/Antigravity", "/Applications/Devin.app/Contents/MacOS/Devin",
               "/Applications/Qoder IDE.app/Contents/MacOS/Qoder", "/Applications/Alma.app/Contents/MacOS/Alma"]
    }

    private static let desktopPackages = ["claude_", "openai.codex_", "openai.chatgpt"]

    /// Windows desktop apps by location: the package prefix when a normalized (lower-case) path lies directly in the `app`
    /// folder of one of their packages. The tools a package bundles deeper (`app/resources/codex.exe`) follow the rows.
    private static func desktopPackage(_ normalized: String) -> String? {
        let parts = normalized.split(separator: "/", omittingEmptySubsequences: false)
        guard parts.count >= 4, parts[parts.count - 2] == "app", parts[parts.count - 4] == "windowsapps" else { return nil }
        let package = parts[parts.count - 3]
        return desktopPackages.first { package.hasPrefix($0) }
    }

    private var deepseekApp: [String] {
        platform.isWindows ? [] : ["/Applications/DeepSeek Harness.app/Contents/MacOS/DeepSeek Harness"]
    }

    /// WorkBuddy runs its embedded CLI on the app's own executable: macOS by the app's bundle id, Windows by its (lower-case)
    /// name.
    private static let workbuddyBundles: [String: SourceKind] = [
        "com.tencent.workbuddy.mac": .workbuddy, "com.workbuddy.workbuddy-ai": .workbuddyAi,
    ]
    private static let workbuddyExecutables: [String: SourceKind] = ["workbuddy": .workbuddy, "workbuddyai": .workbuddyAi]
    private static let workbuddyCLI = "/app.asar.unpacked/cli/"

    /// PI-Desktop runs its agent process on the app's own executable too.
    private var piDesktopExecutable: String { platform.isWindows ? "pi-desktop" : "PI-Desktop" }
    private static let piDesktopSidecar = "/agent-runtime/sidecar.js"

    /// The rules read a process's arguments only for script hosts, `claude` executables (the Chrome bridge check),
    /// WorkBuddy's and PI-Desktop's executables, a plain `language_server` and `antigravity`; everything else is decided
    /// by the path.
    func needsArguments(executable: String, bundleIdentifier: () -> String?) -> Bool {
        let name = platform.name(executable)
        return Self.scriptHosts.contains(name.lowercased()) || isPythonHost(executable) || name == "claude"
            || name == "language_server" || name == "antigravity" || name == piDesktopExecutable
            || platform.isUnder(executable, ["~/.local/share/claude/versions"])
            || workbuddyEdition(executable: executable, bundleIdentifier: bundleIdentifier) != nil
    }

    /// The WorkBuddy edition whose executable this is.
    func workbuddyEdition(executable: String, bundleIdentifier: () -> String?) -> SourceKind? {
        if platform.isWindows { return Self.workbuddyExecutables[platform.name(executable)] }
        return bundleIdentifier().flatMap { Self.workbuddyBundles[$0] }
    }

    /// A plain `language_server` is Antigravity's only inside one of its apps or with `--app_data_dir` and antigravity.
    func isAntigravityServer(_ executable: String, arguments: [String]) -> Bool {
        let path = platform.normalize(executable)
        let inApp = AntigravityRules.appBundles.contains { path.contains(platform.isWindows ? $0.lowercased() : $0) }
        return inApp || AntigravityRules.namesAppData(arguments)
    }

    func isScriptHost(_ executable: String) -> Bool {
        Self.scriptHosts.contains(platform.name(executable).lowercased())
    }

    /// `python`, `pythonw` or `python` followed by digits and dots (`python3`, `python3.14`), with or without `.exe`,
    /// in any case (macOS framework builds run `Python`).
    func isPythonHost(_ executable: String) -> Bool {
        var name = platform.name(executable).lowercased()
        if name.hasSuffix(".exe") { name.removeLast(4) }
        guard name.hasPrefix("python") else { return false }
        let rest = name.utf8.dropFirst(6)
        if rest.isEmpty || rest.elementsEqual("w".utf8) { return true }
        guard let first = rest.first, (UInt8(ascii: "0")...UInt8(ascii: "9")).contains(first) else { return false }
        return rest.allSatisfy { (UInt8(ascii: "0")...UInt8(ascii: "9")).contains($0) || $0 == UInt8(ascii: ".") }
    }

    /// A Python host running Hermes Agent: an argument after the first contains one of its module names, or names
    /// one of its console scripts.
    private func isHermes(executable: String, arguments: () -> [String]?) -> Bool {
        guard isPythonHost(executable) else { return false }
        return (arguments() ?? []).dropFirst().contains { argument in
            Self.hermesMarkers.contains(where: argument.contains) || Self.hermesScripts.contains(platform.name(argument))
        }
    }

    func isClaudeDesktopApp(_ executable: String) -> Bool {
        isClaudeDesktopApp(normalized: platform.normalize(executable), executable: executable)
    }

    /// `normalized`: `executable`, normalized.
    func isClaudeDesktopApp(normalized: String, executable: String) -> Bool {
        if claudeDesktopAppPrefixes.contains(where: { TrafficPlatform.normalizedPath(normalized, isUnderNormalized: $0) }) {
            return true
        }
        return platform.isWindows && platform.name(executable) == "claude"
            && Self.desktopPackage(normalized) == "claude_"
    }

    func isDesktopApp(_ executable: String) -> Bool {
        if platform.isUnder(executable, desktopApps) { return true }
        guard platform.isWindows else { return false }
        return Self.desktopPackage(platform.normalize(executable)) != nil
    }

    private func scriptArguments(executable: String, arguments: [String]?) -> String {
        guard isScriptHost(executable) else { return "" }
        return (arguments ?? []).dropFirst().map { argument in
            argument.contains("/") || argument.contains("\\") ? platform.normalize(argument) : argument
        }.joined(separator: " ")
    }

    /// The source whose row matches; `ancestorExecutables` are the process's ancestors, nearest first.
    func source(
        executable: String,
        arguments: () -> [String]?,
        bundleIdentifier: () -> String? = { nil },
        ancestorExecutables: [String]
    ) -> SourceKind? {
        if isDesktopApp(executable) { return nil }
        let name = platform.name(executable)
        if isQianwenGoHost(executable, name: name) { return .qianwenGo }
        if name == "claude" {
            if platform.isUnder(executable, claudeDesktopCode) || ancestorExecutables.contains(where: isClaudeDesktopApp) {
                return .claudeDesktop
            }
            return (arguments() ?? []).contains("--chrome-native-host") ? nil : .claudeCode
        }
        if platform.isUnder(executable, ["~/.local/share/claude/versions"]) {
            return (arguments() ?? []).contains("--chrome-native-host") ? nil : .claudeCode
        }
        let script = isScriptHost(executable) ? scriptArguments(executable: executable, arguments: arguments()) : ""
        if script.contains("@anthropic-ai/claude-code/") { return .claudeCode }
        if name == "codex" || (name.hasPrefix("codex-") && Self.containsAny(name, ["x86_64", "aarch64", "apple-darwin", "linux", "windows"])) {
            return .codex
        }
        if script.contains("@openai/codex/bin/codex.js") { return .codex }
        if name == "dsh" || platform.isUnder(executable, deepseekApp) || (platform.isWindows && name == "deepseek harness") {
            return .deepseek
        }
        if name == "opencode" || name == "opencode-cli"
            || (name.hasPrefix("opencode-") && Self.containsAny(name, ["darwin", "linux", "windows"])) {
            return .opencode
        }
        if script.contains("opencode-ai/bin/opencode") { return .opencode }
        if script.contains("/@google/gemini-cli/") || name == "gemini" { return .gemini }
        if name == "omp" || script.contains("/@oh-my-pi/") || script.contains("/oh-my-pi/") { return .omp }
        if name == "agy" || name.hasPrefix("language_server_") { return .antigravity }
        if name == "language_server", isAntigravityServer(executable, arguments: arguments() ?? []) { return .antigravity }
        // `antigravity acp`, the agent T3 Code starts; without `acp` the name is the desktop app's (Linux, Windows).
        if name == "antigravity", (arguments() ?? []).dropFirst().first == "acp" { return .antigravity }
        if name == "zcode" || name == "zcode-cli" || script.contains("/@zcode/cli/") { return .zcode }
        if name == "kimi" || name == "kimi-code" || script.contains("/@moonshot-ai/kimi-code/") { return .kimi }
        if name == "grok" || name == "grok-build" { return .grokBuild }
        if name == "pi" || script.contains("/@earendil-works/pi-coding-agent/") || script.contains("/@mariozechner/pi-coding-agent/") {
            return .pi
        }
        if isPiDesktop(executable: executable, name: name, arguments: arguments) { return .pi }
        if name == "openclaw" || script.contains("/openclaw.mjs") || script.contains("/openclaw/dist/") { return .openclaw }
        if isHermes(executable: executable, arguments: arguments) { return .hermes }
        // Factory Droid is one native executable for the CLI, its `droid exec` children and Factory Desktop's daemon.
        if name == "droid" { return .droid }
        // Devin CLI, interactive or `devin acp` (which Devin Desktop starts for its local agent).
        if name == "devin" { return .devin }
        // Qoder IDE's agent core, `resources/bin/<platform>/Qoder` inside the IDE; the IDE's own executable is not.
        if name == (platform.isWindows ? "qoder" : "Qoder"), Self.isQoderCore(platform.normalize(executable)) { return .qoder }
        if name == "qodercli" || name == "qoderclicn" || script.contains("/@qoder-ai/qodercli/")
            || script.contains("/@qodercn-ai/qoderclicn/") {
            return .qoderCli
        }
        // The standalone CodeBuddy Code CLI from npm; WorkBuddy's embedded copy runs from `app.asar.unpacked/cli/`.
        if script.contains("/@tencent-ai/codebuddy-code/") { return .codebuddyCode }
        // OpenBitFun's command-line edition and the desktop app's own executable, whose process runs the agent runtime
        // and makes the model calls: the whole app tree counts.
        if name == "openbitfun" || name == "openbitfun-desktop" { return .openbitfun }
        // Every link of the npm package (`cmd`, `cmdc`, `command-code`, `commandcode`) starts its `dist/index.mjs`.
        if script.contains("/node_modules/command-code/dist/") { return .commandCode }
        // MiniMax Code's npm package `cli.js` (the `mcode` link, also the installer's copy under `~/.minimax-code`);
        // a source checkout's `dist/cli.js` is not the agent.
        if script.contains("/@minimax-ai/code/") { return .minimaxCode }
        // Alma's backend and its Node child of the same name; the app's window (`Alma`) makes no model requests.
        if name == "alma-server" { return .alma }
        // Only the embedded CodeBuddy Code CLI is the agent; the app, its helpers and its daemon are not.
        if let edition = workbuddyEdition(executable: executable, bundleIdentifier: bundleIdentifier),
           (arguments() ?? []).dropFirst().contains(where: { platform.normalize($0).contains(Self.workbuddyCLI) }) {
            return edition
        }
        return nil
    }

    /// PI-Desktop's two agent processes (METRICS 10.5): the one that sends the model requests, which runs the sidecar script
    /// on the app's own executable or, for the headless runtime, on a script host inside a `pi-host…` folder; and the Rust
    /// host, whose children are the sessions' tools. The app's main process, windows and helpers never count.
    private func isPiDesktop(executable: String, name: String, arguments: () -> [String]?) -> Bool {
        if name == "pi-desktop-host-core" { return true }
        let isApp = name == piDesktopExecutable
        guard isApp || isScriptHost(executable) else { return false }
        return (arguments() ?? []).dropFirst().contains { argument in
            let script = platform.normalize(argument)
            guard script.hasSuffix(Self.piDesktopSidecar) else { return false }
            return isApp || script.dropLast(Self.piDesktopSidecar.count).contains("/pi-host")
        }
    }

    /// Qianwen Go's dedicated agent host (METRICS 10.5). The browser, its helpers and its proxy also serve ordinary Qianwen
    /// chats and never count. macOS: `agent_host` in the framework's versioned `Helpers`, or through its `Helpers` link,
    /// wherever the app is; Windows: `agent_host` or `agent_node_launcher` in the app's versioned `agent_host` folder.
    func isQianwenGoHost(_ executable: String, name: String) -> Bool {
        let path = platform.normalize(executable)
        if platform.isWindows {
            guard name == "agent_host" || name == "agent_node_launcher" else { return false }
            return path.contains("/qianwenapp/") && path.hasSuffix("/agent_host/\(name).exe")
        }
        let tail = "/Helpers/agent_host.app/Contents/MacOS/agent_host"
        let framework = "/Qianwen Framework.framework"
        guard name == "agent_host", path.hasSuffix(tail) else { return false }
        let helpers = path.dropLast(tail.count)
        if helpers.hasSuffix(framework) { return true }
        guard let slash = helpers.lastIndex(of: "/") else { return false }
        let version = helpers[helpers.index(after: slash)...]
        return !version.isEmpty && helpers[..<slash].hasSuffix(framework + "/Versions")
    }

    /// A normalized path that ends in `/resources/bin/<folder>/<name>`, compared case-insensitively.
    static func isQoderCore(_ normalized: String) -> Bool {
        let parts = normalized.lowercased().split(separator: "/", omittingEmptySubsequences: false)
        guard parts.count >= 5 else { return false }
        let count = parts.count
        return parts[count - 4] == "resources" && parts[count - 3] == "bin" && !parts[count - 2].isEmpty
            && !parts[count - 1].isEmpty
    }

    private static func containsAny(_ text: String, _ needles: [String]) -> Bool {
        needles.contains { text.contains($0) }
    }
}
