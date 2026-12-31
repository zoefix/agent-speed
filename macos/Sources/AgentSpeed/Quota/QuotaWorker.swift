import AgentSpeedCore
import Foundation

/// The quota readers' file work, off the main thread (QUOTAS 4–6): the Claude Desktop cache, the Claude CLI's quota
/// file joined with Claude Code's usage cache (5.6), Qianwen Go's points cache (9.11), the bridge's status, the
/// signed-in markers and the light process listing. One serial queue runs it.
final class QuotaWorker: @unchecked Sendable {
    /// What one round should look at.
    struct Request: Sendable {
        var nowMs: Int64
        var desktop: Bool
        var desktopRunning: Bool
        var desktopStarted: Bool
        /// Qianwen Go's source is enabled and its switch on; off forgets the cache's listing and value.
        var qianwen = false
        var cli: Bool
        var bridgeStatus: Bool
        /// Each marker only for an enabled source with its quota on (QUOTAS 9.1).
        var codexSignIn: Bool
        var claudeSignIn: Bool
        var scanProcesses: Bool
    }

    /// What it found; nil fields were not looked at.
    struct Result: Sendable {
        var desktop: QuotaSnapshot??
        var qianwen: QuotaSnapshot??
        var cli: QuotaSnapshot??
        var cliReceivedMs: Int64??
        var bridgeStatus: StatusLineSettings.Status?
        var signedIn: Set<SourceKind>?
        var apps: QuotaApps?
        /// The estimate's account keys (QUOTAS 10.1): the ids were turned into keys here.
        var desktopOrgKey: String?
        var codexKey: (key: String, at: Int64)?
        /// The keys of the accounts signed in to Orca's Codex homes, by home; nil when they were not looked at.
        var codexHomeKeys: [String: String]?
        var claudeProfile: QuotaClaudeProfile?
    }

    let queue = DispatchQueue(label: "AgentSpeed.quota", qos: .utility)
    let bridge: ClaudeStatusLineBridge
    private let desktopReader: DesktopQuotaReader
    private var qianwenReader: QianwenGoQuotaReader
    private var qianwenCheckedMs: Int64?
    private var cliReader: ClaudeCliQuotaReader
    private var usageCache: ClaudeCodeUsageCache
    private var codexSignIn: QuotaSignIn
    private let orcaHomes: @Sendable () -> [String]
    /// The sign-in of each of Orca's account homes (QUOTAS 6).
    private var orcaSignIns: [String: QuotaSignIn] = [:]
    private var claudeSignIn: QuotaSignIn
    private lazy var processes = QuotaProcessScan()
    /// The estimate's keys (QUOTAS 10.1); nil leaves the ids unused.
    private var keys: QuotaAccountKeys?

    /// Qianwen's cache is looked at no more often than this (QUOTAS 9.11).
    static let qianwenIntervalMs: Int64 = 30_000

    /// `orcaHomes`: the Codex homes of Orca's accounts, looked for whenever the sign-ins are.
    init(bridge: ClaudeStatusLineBridge, desktopFolder: URL = DesktopQuotaReader.defaultFolder,
         qianwenFolder: URL = QianwenGoQuotaReader.defaultFolder(home: FileManager.default.homeDirectoryForCurrentUser),
         signInFiles: (codex: URL, claude: URL) = (QuotaSignIn.codexFile, QuotaSignIn.claudeFile),
         orcaHomes: @escaping @Sendable () -> [String] = { [] }) {
        self.bridge = bridge
        self.orcaHomes = orcaHomes
        codexSignIn = QuotaSignIn(.codex, file: signInFiles.codex)
        claudeSignIn = QuotaSignIn(.claudeCode, file: signInFiles.claude)
        usageCache = ClaudeCodeUsageCache(file: signInFiles.claude)
        desktopReader = DesktopQuotaReader(folder: desktopFolder)
        qianwenReader = QianwenGoQuotaReader(folder: qianwenFolder)
        cliReader = ClaudeCliQuotaReader(file: bridge.quotaFile)
    }

    func setKeys(_ next: QuotaAccountKeys?) {
        queue.async { [self] in keys = next }
    }

    func run(_ request: Request, completion: @escaping @Sendable (Result) -> Void) {
        queue.async { [self] in completion(round(request)) }
    }

    /// Queue work that changes the bridge (turning it on or off), in order with the reads.
    func perform<T: Sendable>(_ body: @escaping @Sendable (ClaudeStatusLineBridge) -> T,
                              completion: @escaping @Sendable (T) -> Void) {
        queue.async { [self] in
            let value = body(bridge)
            cliReader = ClaudeCliQuotaReader(file: bridge.quotaFile)
            completion(value)
        }
    }

    private func round(_ request: Request) -> Result {
        var result = Result()
        if request.desktop {
            if request.desktopStarted { desktopReader.requestSearch() }
            result.desktop = .some(desktopReader.poll(nowMs: request.nowMs, desktopRunning: request.desktopRunning))
            if let keys, let organization = desktopReader.organization {
                result.desktopOrgKey = keys.desktop(organization: organization)
            }
        }
        if request.qianwen {
            if qianwenCheckedMs.map({ request.nowMs < $0 || request.nowMs - $0 >= Self.qianwenIntervalMs }) ?? true {
                qianwenCheckedMs = request.nowMs
                qianwenReader.refresh()
            }
            result.qianwen = .some(qianwenReader.snapshot)
        } else if qianwenCheckedMs != nil {
            qianwenReader.reset()
            qianwenCheckedMs = nil
        }
        if request.cli {
            cliReader.refresh()
            // The cache keeps the signed-in marker's cadence (QUOTAS 5.6).
            if request.claudeSignIn { usageCache.refresh(nowMs: request.nowMs) }
            result.cli = .some(ClaudeCodeQuota.join(bridge: cliReader.snapshot, cache: usageCache.snapshot))
            result.cliReceivedMs = .some(cliReader.receivedMs)
        } else {
            usageCache.reset()
        }
        if request.bridgeStatus { result.bridgeStatus = bridge.status() }
        if request.codexSignIn || request.claudeSignIn {
            var signedIn: Set<SourceKind> = []
            if request.codexSignIn {
                let hasDefault = codexSignIn.refresh(nowMs: request.nowMs), hasOrcas = refreshOrcaSignIns(nowMs: request.nowMs)
                if hasDefault || hasOrcas { signedIn.insert(.codex) }
            }
            if request.claudeSignIn, claudeSignIn.refresh(nowMs: request.nowMs) { signedIn.insert(.claudeCode) }
            result.signedIn = signedIn
            if let keys {
                if request.codexSignIn, let identity = codexSignIn.identity, let key = keys.codex(identity) {
                    result.codexKey = (key, codexSignIn.identityMs ?? request.nowMs)
                }
                if request.codexSignIn {
                    result.codexHomeKeys = orcaSignIns.compactMapValues { signIn in signIn.identity.flatMap { keys.codex($0) } }
                }
                if request.claudeSignIn, let identity = claudeSignIn.identity {
                    result.claudeProfile = keys.claude(identity, at: claudeSignIn.identityMs ?? request.nowMs)
                }
            }
        }
        if request.scanProcesses { result.apps = processes.scan(nowMs: request.nowMs) }
        return result
    }

    /// Whether anybody is signed in to one of Orca's Codex homes; each `auth.json` keeps the default one's cadence.
    private func refreshOrcaSignIns(nowMs: Int64) -> Bool {
        let homes = orcaHomes()
        orcaSignIns = orcaSignIns.filter { homes.contains($0.key) }
        for home in homes { orcaSignIns[home, default: QuotaSignIn(codexHome: home)].refresh(nowMs: nowMs) }
        return orcaSignIns.values.contains { $0.signedIn }
    }
}
