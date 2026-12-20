import Foundation

/// Reads local agent transcripts on a background queue and publishes snapshots to a `SpeedStore`.
@MainActor
public final class LiveMonitor {
    public private(set) var configuration: MonitorConfiguration
    /// Subsets whose measured peak each snapshot reports in `subsetPeaks` (METRICS 6.8).
    public private(set) var subsets: Set<SubsetKey> = []
    /// Prices every response (METRICS 9); nil leaves costs unknown.
    public let pricing: PriceBook?
    private let store: SpeedStore
    private var core: MonitorCore?
    private var mailbox: SnapshotMailbox?
    /// The stored performance history (METRICS 6.11), kept across restarts: the score card's baselines.
    public private(set) var perfHistory: [PerfDayRecord] = []
    /// Live reporting's watch epoch (METRICS 11.10), kept across restarts.
    public private(set) var reportWatch: Int?
    /// The remote hosts' received state, kept across restarts (REMOTE 7).
    let remoteFeed = RemoteFeed()
    /// Follows the enabled sources and the report watch.
    weak var remote: RemoteCoordinator?
    /// The quota estimate's live feed (QUOTAS 10.3); set before `start()`.
    public var spendSink: (any QuotaSpendSink)?
    /// Local frames for a connected Mac peer. Nil while sharing is off, so the monitor does not copy them.
    /// The closure runs on the monitor queue and must not call back into `LiveMonitor` synchronously.
    private var peerFeed: (@Sendable (PeerLiveFrame) -> Void)?

    public init(store: SpeedStore, configuration: MonitorConfiguration = MonitorConfiguration(), pricing: PriceBook? = nil) {
        self.store = store
        self.configuration = configuration
        self.pricing = pricing
    }

    /// True between `start()` and `stop()`.
    public var isRunning: Bool { core != nil }

    public func start() {
        guard core == nil else { return }
        let mailbox = SnapshotMailbox { [weak store] snapshot, events in
            store?.publishLive(snapshot, events: events)
        }
        let core = MonitorCore(configuration: configuration, mailbox: mailbox, subsets: subsets, pricing: pricing,
                               spendSink: spendSink, remoteFeed: remoteFeed)
        self.mailbox = mailbox
        self.core = core
        core.setPeerFeed(peerFeed)
        core.start()
        if !perfHistory.isEmpty { core.setPerfHistory(perfHistory) }
        if reportWatch != nil { core.setReportWatch(reportWatch) }
    }

    /// Live reporting's watch (METRICS 11.10 *Watch*): completions read from now on count in `epoch`; nil turns it
    /// off.
    public func setReportWatch(_ epoch: Int?) {
        guard epoch != reportWatch else { return }
        let wasOn = reportWatch != nil
        reportWatch = epoch
        core?.setReportWatch(epoch)
        if wasOn != (epoch != nil) { remote?.monitorSettingsChanged() }
    }

    /// The history store's performance records, as it last saved them (METRICS 6.11 *Baseline*).
    public func setPerfHistory(_ records: [PerfDayRecord]) {
        perfHistory = records
        core?.setPerfHistory(records)
    }

    /// Starts or stops the local-only peer feed. Set it only while `PeerSocketServer.shouldListen` is true.
    public func setPeerFeed(_ feed: (@Sendable (PeerLiveFrame) -> Void)?) {
        peerFeed = feed
        core?.setPeerFeed(feed)
    }

    public func stop() {
        mailbox?.close()
        core?.stop()
        mailbox = nil
        core = nil
    }

    /// Requests `SpeedSnapshot.subsetPeaks` for these subsets (one per floating orb or board that tracks a subset).
    /// Kept across restarts and configuration changes; a running monitor publishes a fresh snapshot promptly when they
    /// change.
    public func setSubsets(_ sets: Set<SubsetKey>) {
        subsets = sets
        core?.setSubsets(sets)
    }

    /// Applies new settings; transcripts are read again when the roots or the enabled sources change.
    public func update(configuration: MonitorConfiguration) {
        let needsRescan = configuration.requiresRescan(comparedTo: self.configuration)
        let sourcesChanged = configuration.enabledSources != self.configuration.enabledSources
        self.configuration = configuration
        if sourcesChanged { remote?.monitorSettingsChanged() }
        guard needsRescan, isRunning else { return }
        stop()
        start()
    }

    public nonisolated static var defaultCodexRoot: URL {
        TranscriptLocations.defaultCodexRoot
    }

    /// The `codex-accounts` folders of Orca that hold an account's Codex home: the automatic entry of Codex's location
    /// list reads all accounts in them (METRICS 4.2).
    public nonisolated static var orcaCodexAccountFolders: [URL] {
        OrcaCodexHomes.current.accountFolders.map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    public nonisolated static var defaultClaudeRoot: URL {
        TranscriptLocations.defaultClaudeRoot
    }

    public nonisolated static var defaultZcodeRoot: URL { TranscriptLocations.defaultZcodeRoot }
    public nonisolated static var defaultKimiRoot: URL { TranscriptLocations.defaultKimiRoot }
    public nonisolated static var defaultGrokBuildRoot: URL { TranscriptLocations.defaultGrokBuildRoot }

    /// Pi's automatic roots: `<agent dir>/sessions`, Pi's own custom session folder when one is set, and PI-Desktop's
    /// `sessions` folder (the automatic entry of Pi's location list).
    public nonisolated static var defaultPiRoots: [URL] { TranscriptLocations.defaultPiRoots }

    /// PI-Desktop's `sessions` folder, one of `defaultPiRoots`.
    public nonisolated static var defaultPiDesktopRoot: URL { PiHome.current.desktopRoot }

    /// OpenClaw's automatic roots: `$OPENCLAW_STATE_DIR`, else `~/.openclaw` and every `~/.openclaw-<profile>` folder
    /// (the automatic entry of OpenClaw's location list).
    public nonisolated static var defaultOpenclawRoots: [URL] { TranscriptLocations.defaultOpenclawRoots }

    /// The Hermes Agent home: `$HERMES_HOME` (the home of the profile it names), else `~/.hermes` (the automatic entry
    /// of its location list).
    public nonisolated static var defaultHermesHome: URL { TranscriptLocations.defaultHermesHome }

    /// Factory Droid's sessions folder, `~/.factory/sessions` (the automatic entry of its location list).
    public nonisolated static var defaultDroidRoot: URL { TranscriptLocations.defaultDroidRoot }

    /// The Devin CLI's folder that holds `sessions.db`: `$CHISEL_SESSION_DB`'s folder, else the XDG data folder's
    /// `devin/cli` (the automatic entry of its location list).
    public nonisolated static var defaultDevinRoot: URL {
        URL(fileURLWithPath: TranscriptLocations.defaultDevinRoots[0].displayFolder, isDirectory: true)
    }

    /// Whether a folder holds a Devin CLI database now: `sessions.db` in it or in its `cli` folder, or the automatic
    /// entry's database of any name in it (`$CHISEL_SESSION_DB`, METRICS 4.17).
    public nonisolated static func devinLocationExists(_ url: URL) -> Bool {
        let folder = TranscriptDiscovery.normalizedRoot(url.path)
        if DevinPaths.database(ofLocation: folder) != nil { return true }
        return TranscriptLocations.defaultDevinRoots.contains { $0.displayFolder == folder && $0.database != nil }
    }

    /// The folders that hold Qoder IDE's databases: `SharedClientCache/cache/db` of the international and the China
    /// edition (the automatic entry of its location list).
    public nonisolated static var defaultQoderRoots: [URL] {
        TranscriptLocations.defaultQoderRoots.map { URL(fileURLWithPath: $0.displayFolder, isDirectory: true) }
    }

    /// Whether a folder names a Qoder IDE database now: `local.db` in it, in its `cache/db` or in its
    /// `SharedClientCache/cache/db` folder (METRICS 4.18).
    public nonisolated static func qoderLocationExists(_ url: URL) -> Bool {
        QoderPaths.database(ofLocation: TranscriptDiscovery.normalizedRoot(url.path)) != nil
    }

    /// OpenBitFun's ledger (`<user data folder>/data/token_usage/records`) and its home (`~/.openbitfun`): the
    /// automatic entry of its location list (METRICS 4.21).
    public nonisolated static var defaultOpenbitfunRoots: [URL] {
        TranscriptLocations.defaultOpenbitfunRoots.map { URL(fileURLWithPath: $0.displayFolder, isDirectory: true) }
    }

    /// Whether a folder names an OpenBitFun ledger or home now: a user data folder, its `data/token_usage` folder, a
    /// home, or the automatic entry's ledger or home (METRICS 4.21).
    public nonisolated static func openbitfunLocationExists(_ url: URL) -> Bool {
        let folder = TranscriptDiscovery.normalizedRoot(url.path)
        let (ledger, home) = OpenBitFunPaths.resolve(location: folder)
        if ledger != nil || home != nil { return true }
        return TranscriptLocations.defaultOpenbitfunRoots.contains { $0.path == folder && OpenBitFunPaths.isDirectory(folder) }
    }

    /// MiniMax Code's data folders: `$MINIMAX_DATA_DIR`, `$MAVIS_DATA_DIR` or `~/.minimax`, then every profile folder
    /// `~/.minimax-<profile>` (the automatic entry of its location list, METRICS 4.24).
    public nonisolated static var defaultMinimaxRoots: [URL] {
        TranscriptLocations.defaultMinimaxRoots.map { URL(fileURLWithPath: $0.displayFolder, isDirectory: true) }
    }

    /// Whether a folder names a MiniMax Code database now: a data folder, its `v2` folder or its `v2/sqlite` folder.
    public nonisolated static func minimaxLocationExists(_ url: URL) -> Bool {
        MinimaxRoot.location(TranscriptDiscovery.normalizedRoot(url.path)).database != nil
    }

    /// Alma's data folder: `$ALMA_DATA_DIR`, else `~/Library/Application Support/alma` (the automatic entry of its
    /// location list, METRICS 4.25).
    public nonisolated static var defaultAlmaRoot: URL {
        URL(fileURLWithPath: TranscriptLocations.defaultAlmaRoots[0], isDirectory: true)
    }

    /// Whether a folder has an Alma database now.
    public nonisolated static func almaLocationExists(_ url: URL) -> Bool {
        AlmaPaths.database(in: TranscriptDiscovery.normalizedRoot(url.path)) != nil
    }

    /// Qoder CLI's `projects` folders: `$QODER_CONFIG_DIR` or `~/.qoder`, then `$QODERCN_CONFIG_DIR` or `~/.qoder-cn`
    /// (the automatic entry of its location list).
    public nonisolated static var defaultQoderCliRoots: [URL] { TranscriptLocations.defaultQoderCliRoots }

    /// CodeBuddy Code's `projects` folder: `$CODEBUDDY_CONFIG_DIR` or `~/.codebuddy` (the automatic entry, METRICS 4.20).
    public nonisolated static var defaultCodebuddyCodeRoot: URL {
        TranscriptLocations.defaultRoots(for: .codebuddyCode)[0]
    }

    /// Command Code's `projects` folder: `<home>/.commandcode/projects`, `<home>` being `$HOME` (the automatic entry,
    /// METRICS 4.22).
    public nonisolated static var defaultCommandCodeRoot: URL { TranscriptLocations.defaultCommandCodeRoot }

    /// Qianwen Go's data root: `~/Library/Application Support/Qianwen/qwen-agent` (the automatic entry, METRICS 4.23).
    public nonisolated static var defaultQianwenGoRoot: URL { TranscriptLocations.defaultQianwenGoRoot }

    /// The sessions folder a configured Factory Droid folder names: its `sessions` folder when it has one (a `.factory`
    /// folder), else the folder itself (METRICS 4.16).
    public nonisolated static func droidSessionsFolder(_ url: URL) -> URL { DroidPaths.sessionsFolder(url) }

    /// The agent databases a configured OpenClaw folder or file names (empty when it names none).
    public nonisolated static func openclawDatabases(in url: URL) -> [String] {
        OpenClawHome.databases(in: TranscriptDiscovery.normalizedRoot(url.path))
    }

    public nonisolated static var defaultDshRoot: URL {
        TranscriptLocations.defaultDshRoot
    }

    /// Gemini CLI's default `tmp` folders (both are the automatic entry of its location list).
    public nonisolated static var defaultGeminiRoots: [URL] {
        TranscriptLocations.defaultGeminiRoots
    }

    /// The folder that contains OpenCode's `opencode.db`.
    public nonisolated static var defaultOpencodeRoot: URL {
        TranscriptLocations.defaultOpencodeRoot
    }

    /// omp's automatic `sessions` roots: the default root first, then one per named profile (the automatic entry of
    /// its location list).
    public nonisolated static var defaultOmpRoots: [URL] {
        TranscriptLocations.defaultOmpRoots
    }

    /// omp's default `sessions` root (the first of `defaultOmpRoots`).
    public nonisolated static var defaultOmpRoot: URL {
        TranscriptLocations.defaultOmpRoots[0]
    }

    /// Antigravity's store folders, each containing `conversations`, then Orca's session folder (the automatic entry of
    /// its location list).
    public nonisolated static var defaultAntigravityStores: [URL] {
        TranscriptLocations.defaultAntigravityStores
    }

    /// WorkBuddy's data folder (`~/.workbuddy`, China edition); its `projects` folder holds the sessions.
    public nonisolated static var defaultWorkBuddyDataFolder: URL {
        TranscriptLocations.defaultWorkBuddyDataFolder
    }

    /// WorkBuddy AI's data folder (`~/.workbuddy-ai`, international edition).
    public nonisolated static var defaultWorkBuddyAiDataFolder: URL {
        TranscriptLocations.defaultWorkBuddyAiDataFolder
    }

    /// The `projects` folder a WorkBuddy folder setting reads: the folder itself when it is called `projects`.
    public nonisolated static func workbuddyProjectsFolder(_ folder: URL) -> URL {
        TranscriptLocations.workbuddyProjects(folder)
    }

    /// False for a `*-backup` store (or its `conversations` folder), which is never read.
    /// Whether an automatic Antigravity folder is Orca's session folder rather than a store (METRICS 4.8).
    public nonisolated static func isOrcaSessionFolder(_ folder: URL) -> Bool {
        TranscriptLocations.isOrcaSessions(folder.path)
    }

    public nonisolated static func isReadableAntigravityStore(_ folder: URL) -> Bool {
        TranscriptLocations.isReadableAntigravityRoot(TranscriptLocations.antigravityConversations(folder).path)
    }
}
