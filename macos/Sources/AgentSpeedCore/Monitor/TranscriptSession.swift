import Foundation
import os

/// Statistics of the startup backlog read.
public struct SeedSummary: Equatable, Sendable {
    public var filesDiscovered = 0
    public var filesRead = 0
    public var bytesRead: Int64 = 0
    public var durationMs: Double = 0
    public var partialHistory = false

    public init() {}
}

/// A live whole-file read (compressed Codex session or legacy Gemini document), prepared on the session queue and
/// performed elsewhere so live updates never pause (METRICS 5.3).
struct WholeFileRead: Sendable {
    let path: String
    let family: TranscriptFamily
    let fileID: FileID
    let reader: TranscriptReader

    func perform() -> WholeFileResult {
        var reader = self.reader
        let output = TranscriptDecoder.decode(family, reader: &reader, tools: true)
        return WholeFileResult(path: path, fileID: fileID, reader: reader, lines: output.lines, read: output.read,
                               tools: output.tools)
    }
}

/// A response or a tool result of a whole-file read, in the order the parser produced them.
private enum WholeFileCompletion {
    case upsert(ResponseUpsert)
    case tool(ToolCompletion)
}

struct WholeFileResult: Sendable {
    let path: String
    let fileID: FileID
    let reader: TranscriptReader
    let lines: DecodedLines
    let read: FileTailer.ReadResult
    /// Each line's tool events (METRICS 6.10).
    var tools: [[ToolEvent]] = []
}

/// Every transcript file of the enabled roots, the OpenCode database, their parsers, the shared dedupe set and the
/// engine.
///
/// Not thread-safe: one owner (a serial queue) drives it. Only seeding fans out, and it joins before returning.
final class TranscriptSession {
    /// Size rules of METRICS 4 and 5; tests shrink them.
    struct ReadingLimits: Sendable {
        var largeFileBytes = FileTailer.largeFileBytes
        var tailWindowBytes = FileTailer.tailWindowBytes
        var maxLineBytes = FileTailer.defaultMaxLineBytes

        static let standard = ReadingLimits()
    }

    struct Root: Sendable {
        var family: TranscriptFamily
        var path: String
        var canonicalPath: String
        /// The layout of its transcripts: its family's, or for Orca's session folder that of its slots (METRICS 4.8).
        var names: TranscriptNames
        var enabled: Bool
        var available: Bool
        /// False for roots that are never read (an Antigravity `*-backup` store).
        var readable = true
        /// A folder whose existence alone detects the source (WorkBuddy: the data folder that holds `projects`).
        var detectionPath: String?
        /// The root is available, or its detection folder exists (METRICS 2).
        var detected = false
    }

    static let startupLookbackMs: Int64 = 15 * 60_000
    static let hotWindowMs: Int64 = 120_000
    /// Rediscovery re-checks every file whose last observed change is this recent, and the older ones in turns, each
    /// once every `recheckTurns` rounds: FSEvents stays silent while a writer keeps its file open (METRICS 5).
    static let recheckWindowMs: Int64 = 24 * 3_600_000
    static let recheckTurns = 6
    static let maxDecodeWorkers = 8
    /// A changed Antigravity database is read at most this often; its WAL is written continuously (METRICS 5.4).
    static let databaseReadIntervalNs: UInt64 = 500_000_000
    /// Database connections unused this long are closed, and at most `maxOpenDatabases` stay open (METRICS 5.4).
    static let databaseIdleNs: UInt64 = 60_000_000_000
    /// Idle Antigravity databases untouched this long drop their in-memory step/generation dictionaries until next write.
    static let databaseHibernateNs: UInt64 = 300_000_000_000
    static let maxOpenDatabases = 16
    /// Deduplication owners of the database sources by list position (METRICS 2.1): OpenCode −1, −3, …, ZCode −2, −4,
    /// …; transcript files count up from 0, OpenClaw windows from `.min`.
    static func opencodeFileID(_ index: Int) -> FileID { -1 - 2 * FileID(index) }
    static func zcodeFileID(_ index: Int) -> FileID { -2 - 2 * FileID(index) }
    static let lowestDatabaseFileID: FileID = zcodeFileID(SourceLocations.maxEntries - 1)

    let enabledSources: Set<SourceKind>
    let limits: ReadingLimits
    private let configuration: MonitorConfiguration
    private(set) var roots: [Root]
    private var files: [String: TrackedFile] = [:]
    /// Paths of databases throttled with pending changes (`isDirty == true`).
    private var dirtyDatabasePaths: Set<String> = []
    /// Paths of databases whose SQLite connection is currently open.
    private var openDatabasePaths: Set<String> = []
    /// Paths of Antigravity databases currently holding live (non-hibernated) parser tables.
    private var activeAntigravityPaths: Set<String> = []
    /// Candidate hot paths polled by the 1-second fallback, avoiding full scans of all tracked files.
    private var hotFilePaths: Set<String> = []
    /// Cached summary over `files.values` so 500 ms `SnapshotContext` builds do not rescan thousands of files.
    private var fileSummaryDirty = true
    private var cachedFileCounts: [SourceKind: Int] = [:]
    private var cachedFileCountsDay: Int64 = .min
    private var cachedFileMalformedLines = 0
    private var cachedAntigravityUnsupported = false
    private var hibernatedSinceRelief = 0
    /// Incremental directory walks, by root path.
    private var indexes: [String: DirectoryIndex] = [:]
    private var deduper = Deduper()
    private var engine = SpeedEngine()
    /// The quota estimate (QUOTAS 10.3, 10.4): every response the engine prices and every Codex token count read.
    private let spendSink: (any QuotaSpendSink)?
    private var parentMembers: [String: AgentParents.Member] = [:]
    private var parentLinks: [String: String] = [:]
    private var parentLinksAreStale = false
    private var nextFileID: FileID = 0
    private var recheckTurn = 0
    private var pendingEvents: [SpeedEvent] = []
    private var unreadablePaths: Set<String> = []
    private var removedMalformedLines = 0
    private(set) var partialHistory = false
    /// Codex's homes, with the account limits of their rollouts (METRICS 4.2, QUOTAS 3); local files only.
    private var codex: CodexHomeState
    /// What the quota estimate was told of them.
    private var sentCodexHomes: QuotaCodexHomes?
    /// OpenCode's databases, when that source is enabled (METRICS 2.1, 4.5, 5.2).
    let opencode: OpencodeSourceSet?
    let zcode: ZcodeSourceSet?
    /// OpenClaw's agent databases, when that source is enabled (METRICS 4.14).
    let openclaw: OpenClawSource?
    private var openclawLinks: [String: String] = [:]
    /// Hermes Agent's log folders, when that source is enabled (METRICS 4.15).
    let hermes: HermesSource?
    /// Devin's CLI databases, when that source is enabled (METRICS 4.17).
    let devin: DevinSource?
    /// Qoder IDE's databases, when that source is enabled (METRICS 4.18).
    let qoder: QoderSource?
    private var qoderLinks: [String: String] = [:]
    /// OpenBitFun's ledgers and session folders, when that source is enabled (METRICS 4.21).
    let openbitfun: OpenBitFunSource?
    private var openbitfunLinks: [String: String] = [:]
    /// MiniMax Code's runtime databases, when that source is enabled (METRICS 4.24).
    let minimax: MinimaxSource?
    private var minimaxLinks: [String: String] = [:]
    /// Alma's databases, when that source is enabled (METRICS 4.25).
    let alma: AlmaSource?
    private var almaLinks: [String: String] = [:]
    /// Today's start of the last seed or rediscovery, for databases found while running.
    private var todayStartMs: Int64 = 0
    private var zcodeLinks: [String: String] = [:]
    private var opencodeLinks: [String: String] = [:]
    /// Configured values and session-current facts of transcript agents (EXECUTION-MODES, Current values), and the
    /// projects of PI-Desktop's sessions.
    private let modeContext: AgentModeContext
    /// Live reporting's watch epoch (METRICS 11.10 *Watch*); nil while it is off.
    private var reportWatch: Int?
    /// The remote hosts' part of the engine (REMOTE 7).
    private(set) var remote = RemoteIngest()
    /// The remote parent links changed since the engine last took the parents.
    private var remoteParentsChanged = false

    /// Wall-clock milliseconds, for the age rule of completion events (METRICS 6.4); tests pin it.
    private let clock: @Sendable () -> Int64
    /// When set, live whole-file reads are handed here instead of running on the session queue; the owner performs
    /// them and returns the result through `completeWholeFileRead`. Without it they run inline.
    var wholeFileReads: ((WholeFileRead) -> Void)?

    init(
        configuration: MonitorConfiguration,
        limits: ReadingLimits = .standard,
        pricing: PriceBook? = nil,
        spendSink: (any QuotaSpendSink)? = nil,
        clock: @escaping @Sendable () -> Int64 = { Clock.milliseconds(Date()) }
    ) {
        enabledSources = configuration.enabledSources
        self.configuration = configuration
        self.limits = limits
        self.clock = clock
        self.spendSink = spendSink
        engine = SpeedEngine(pricing: pricing)
        engine.spendSink = spendSink
        let orca: OrcaCodexHomes = configuration.reads(.codex) ? configuration.orcaCodexHomes : .none
        codex = CodexHomeState(orca)
        roots = configuration.allRoots(orca: orca).map { family, path, readable in
            TranscriptSession.root(path, family: family, readable: readable, enabled: configuration.reads(family))
        }
        opencode = configuration.readsOpencode ? OpencodeSourceSet(roots: configuration.resolvedOpencodeRoots) : nil
        zcode = configuration.readsZcode ? ZcodeSourceSet(roots: configuration.resolvedZcodeRoots) : nil
        openclaw = configuration.readsOpenclaw
            ? OpenClawSource(roots: configuration.resolvedOpenclawRoots, maxLineBytes: limits.maxLineBytes) : nil
        hermes = configuration.readsHermes
            ? HermesSource(roots: configuration.resolvedHermesRoots, timeZone: configuration.resolvedHermesTimeZone,
                           limits: limits) : nil
        devin = configuration.readsDevin ? DevinSource(roots: configuration.resolvedDevinRoots) : nil
        qoder = configuration.readsQoder ? QoderSource(roots: configuration.resolvedQoderRoots) : nil
        openbitfun = configuration.readsOpenbitfun
            ? OpenBitFunSource(roots: configuration.resolvedOpenbitfunRoots, clock: clock) : nil
        minimax = configuration.readsMinimax ? MinimaxSource(roots: configuration.resolvedMinimaxRoots) : nil
        alma = configuration.readsAlma ? AlmaSource(roots: configuration.resolvedAlmaRoots) : nil
        modeContext = AgentModeContext(roots: roots.filter { $0.enabled && $0.readable }.map { ($0.family, $0.path) },
                                       geminiSettings: configuration.resolvedGeminiSettings)
        refreshAvailability()
    }

    // MARK: - Roots

    var hasAvailableRoot: Bool {
        roots.contains { $0.enabled && $0.detected } || opencode?.isReady == true || zcode?.isReady == true
            || openclaw?.detected == true || hermes?.detected == true || devin?.detected == true || qoder?.detected == true
            || openbitfun?.detected == true || minimax?.detected == true || alma?.detected == true
    }

    /// The available roots and the databases' folders. The homes of all accounts in a `codex-accounts` folder of Orca
    /// share that folder (METRICS 4.2 *While running*), so another account changes nothing here.
    var watchedPaths: [String] {
        var paths: [String] = []
        for root in roots where root.enabled && root.available {
            guard root.family == .codex, let folder = codex.watchedFolder(ofRoot: root.path) else {
                paths.append(root.canonicalPath)
                continue
            }
            if !paths.contains(folder) { paths.append(folder) }
        }
        for directory in opencode?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in zcode?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in openclaw?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in hermes?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in devin?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in qoder?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in openbitfun?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        for directory in minimax?.watchedDirectories ?? [] where !paths.contains(directory) { paths.append(directory) }
        return paths
    }

    /// The OpenClaw row's path (the first state folder found) and whether the source is detected (METRICS 2).
    var openclawLocation: (path: String, available: Bool) {
        (openclaw?.displayRoot ?? configuration.resolvedOpenclawRoots.first ?? "", openclaw?.detected ?? false)
    }

    /// The ZCode row's path (the first root whose database exists) and whether any database exists (METRICS 2.1).
    var zcodeLocation: (path: String, available: Bool) {
        (zcode?.displayRoot ?? configuration.resolvedZcodeRoots.first ?? "", zcode?.exists ?? false)
    }

    /// The Hermes Agent row's path (the first home or user location that exists) and whether one exists (METRICS 2).
    var hermesLocation: (path: String, available: Bool) {
        (hermes?.displayRoot ?? configuration.resolvedHermesRoots.first?.path ?? "", hermes?.detected ?? false)
    }

    /// The Devin row's path (the first root that names something that exists) and whether one does (METRICS 2.1).
    var devinLocation: (path: String, available: Bool) {
        let root = devin?.displayRoot ?? ""
        return (root.isEmpty ? configuration.resolvedDevinRoots.first?.displayFolder ?? "" : root, devin?.detected ?? false)
    }

    /// The Qoder IDE row's path (the first root that names a database that exists) and whether one does (METRICS 2.1).
    var qoderLocation: (path: String, available: Bool) {
        let root = qoder?.displayRoot ?? ""
        return (root.isEmpty ? configuration.resolvedQoderRoots.first?.displayFolder ?? "" : root, qoder?.detected ?? false)
    }

    /// The OpenBitFun row's path (the first root that names a ledger or a home now) and whether one does (METRICS 2.1).
    var openbitfunLocation: (path: String, available: Bool) {
        let root = openbitfun?.displayRoot ?? ""
        return (root.isEmpty ? configuration.resolvedOpenbitfunRoots.first?.displayFolder ?? "" : root,
                openbitfun?.detected ?? false)
    }

    /// The MiniMax Code row's path (the first root that names a database now) and whether one does (METRICS 2.1).
    var minimaxLocation: (path: String, available: Bool) {
        let root = minimax?.displayRoot ?? ""
        return (root.isEmpty ? configuration.resolvedMinimaxRoots.first?.displayFolder ?? "" : root,
                minimax?.detected ?? false)
    }

    /// The Alma row's path (the first data folder that has a database) and whether one has (METRICS 2.1).
    var almaLocation: (path: String, available: Bool) {
        (alma?.displayRoot ?? configuration.resolvedAlmaRoots.first ?? "", alma?.detected ?? false)
    }

    /// The OpenCode row's path (the first folder whose `opencode.db` exists) and whether any database exists.
    var opencodeLocation: (path: String, available: Bool) {
        (opencode?.displayRoot ?? configuration.resolvedOpencodeRoots.first ?? "", opencode?.exists ?? false)
    }

    /// Re-checks which roots exist. Returns true when availability changed.
    @discardableResult
    func refreshAvailability() -> Bool {
        followOrcaHomes()
        var changed = false
        if opencode?.refreshAvailability() == true { changed = true }
        if zcode?.refreshAvailability() == true { changed = true }
        var resolvedRoots: Set<String> = []
        for index in roots.indices {
            var available = roots[index].readable && TranscriptDiscovery.isAvailable(root: roots[index].path)
            let detected = available || roots[index].detectionPath.map(TranscriptDiscovery.isAvailable(root:)) == true
            if available, let resolved = realpath(roots[index].path, nil) {
                roots[index].canonicalPath = String(cString: resolved)
                free(resolved)
            }
            // A root that resolves to the folder of an earlier root of its family is that root: read once (METRICS 2.1).
            if available, !resolvedRoots.insert(roots[index].family.rawValue + "/" + roots[index].canonicalPath).inserted {
                available = false
            }
            if available != roots[index].available || detected != roots[index].detected { changed = true }
            roots[index].available = available
            roots[index].detected = detected
        }
        codex.rootCount = roots.count { $0.family == .codex && $0.enabled && $0.available }
        return changed
    }

    /// The transcripts of every available root, `bounded` to the most recent ones where there are too many. A rollout that
    /// Orca links into several Codex homes comes once, under the name in use (METRICS 4.2 *Same file*).
    private func candidates(bounded: Bool) -> [(root: Root, paths: [String])] {
        var found = roots.filter { $0.enabled && $0.available }.map { (root: $0, paths: bounded ? boundedCandidates($0) : scan($0)) }
        let rollouts = codex.rootCount > 1 ? found.filter { $0.root.family == .codex }.map(\.paths) : []
        codex.names.update(rollouts) { path, identity in files[path]?.lastStat.identity == identity }
        guard !codex.names.aliases.isEmpty else { return found }
        for index in found.indices where found[index].root.family == .codex {
            found[index].paths.removeAll { codex.names.aliases[$0] != nil }
        }
        return found
    }

    /// Pi's automatic roots follow Pi's settings, whose custom session folder may change while the app runs, and
    /// PI-Desktop's relocation pointer (METRICS 4.13): true when they no longer match the roots this session reads. Both
    /// files are read, never written.
    var piRootsChanged: Bool {
        configuration.resolvedRoots(for: .pi) != roots.filter { $0.family == .pi }.map(\.path)
    }

    /// OpenClaw's state folders and the Codex homes next to its agent databases change while the app runs (a new
    /// profile, a new agent, METRICS 2): true when they no longer match what this session reads. Orca's homes are not
    /// compared, since `followOrcaHomes` takes them in without a restart.
    var openclawRootsChanged: Bool {
        if let openclaw, openclaw.roots != configuration.resolvedOpenclawRoots { return true }
        return configuration.resolvedRoots(for: .codex, orca: codex.orca) != roots.filter { $0.family == .codex }.map(\.path)
    }

    private static func root(_ path: String, family: TranscriptFamily, readable: Bool, enabled: Bool) -> Root {
        Root(family: family, path: path, canonicalPath: path, names: family.names(ofRoot: path), enabled: enabled,
             available: false, readable: readable,
             detectionPath: family.isWorkBuddy ? TranscriptLocations.workbuddyDataFolder(ofRoot: path) : nil)
    }

    /// The family's first detected root, else its first root (Gemini CLI, omp, Antigravity and Pi can have several).
    func root(for family: TranscriptFamily) -> Root {
        roots.first { $0.family == family && $0.detected } ?? roots.first { $0.family == family }!
    }

    // MARK: - Codex's homes (METRICS 4.2, QUOTAS 3)

    /// Orca's accounts come and go while the app runs (METRICS 4.2): their homes join and leave Codex's roots in place, so
    /// every other file stays as it is.
    private func followOrcaHomes() {
        guard configuration.reads(.codex), codex.follow(configuration.orcaCodexHomes) else { return }
        let paths = configuration.resolvedRoots(for: .codex, orca: codex.orca)
        let known = roots.filter { $0.family == .codex }
        guard paths != known.map(\.path) else { return }
        let at = roots.firstIndex { $0.family == .codex } ?? 0
        roots.removeAll { $0.family == .codex }
        roots.insert(contentsOf: paths.map { path in
            known.first { $0.path == path } ?? Self.root(path, family: .codex, readable: true, enabled: true)
        }, at: at)
        for root in known where !paths.contains(root.path) { indexes[root.path] = nil }
        modeContext.setCodexRoots(paths)
    }

    /// The rollout read under another name than `path` (METRICS 4.2 *Same file*), also when that name is new. Nil for
    /// every other path, and once the name in use no longer names the file.
    private func linkedRollout(_ path: String) -> TrackedFile? {
        guard codex.rootCount > 1, let identity = FileStat.lstat(path)?.identity, identity.inode != 0 else { return nil }
        let name = RolloutNames.fileName(path)
        let named = codex.names.aliases[path].flatMap { files[$0] } ?? files.values.first { file in
            file.family == .codex && file.lastStat.identity == identity && RolloutNames.fileName(file.path) == name
        }
        guard let file = named, FileStat.lstat(file.path)?.identity == identity else { return nil }
        codex.names.add(path, of: file.path)
        return file
    }

    /// A newly found transcript is read whole; a rollout by its age while Codex has several homes, as at startup: Orca
    /// moves long histories between them (METRICS 4.2 *While running*).
    private func start(ofNew file: DiscoveredFile, family: TranscriptFamily) -> FileTailer.Start {
        family == .codex && codex.hasSeveralHomes && file.stat.modifiedMs < todayStartMs - Self.startupLookbackMs
            ? .end(file.stat.size) : .beginning
    }

    /// The limits shown at `nowMs`.
    func codexQuota(nowMs: Int64) -> QuotaSnapshot? {
        codex.quota(nowMs: nowMs)
    }

    /// Tells the quota estimate what changed about the homes.
    private func sendCodexHomes() {
        guard let spendSink, enabledSources.contains(.codex) else { return }
        let homes = codex.estimate
        guard homes != sentCodexHomes else { return }
        sentCodexHomes = homes
        spendSink.codexHomes(homes)
    }

    // MARK: - Seeding

    /// Reads the startup backlog (METRICS 5). Responses are seeded: they never produce live events.
    func seed(
        todayStartMs: Int64,
        progress: @Sendable (Double) -> Void = { _ in },
        isCancelled: @Sendable () -> Bool = { false }
    ) -> SeedSummary {
        let started = DispatchTime.now().uptimeNanoseconds
        var summary = SeedSummary()
        self.todayStartMs = todayStartMs
        refreshAvailability()
        _ = modeContext.refresh()

        var backlog: [(file: DiscoveredFile, tracked: TrackedFile, start: FileTailer.Start)] = []
        var droidBaselines: [TrackedFile] = []
        let threshold = todayStartMs - Self.startupLookbackMs
        for (root, paths) in candidates(bounded: false) {
            let discovered = TranscriptDiscovery.files(at: paths, family: root.family)
            for file in TranscriptDiscovery.mostRecent(discovered) where files[file.path] == nil {
                summary.filesDiscovered += 1
                var readsBacklog = file.stat.modifiedMs >= threshold
                let start: FileTailer.Start
                if !readsBacklog {
                    start = .end(file.stat.size)
                } else if root.family.isDatabase {
                    // A conversation database is read completely; the size rules of section 5 do not apply.
                    start = .beginning
                } else if TranscriptReader.isDocument(file.path), file.stat.size > DocumentReader.defaultMaxBytes {
                    // Whole-document sessions this large are not read at all (METRICS 4.6).
                    partialHistory = true
                    start = .end(file.stat.size)
                    readsBacklog = false
                } else if file.stat.size > limits.largeFileBytes, !TranscriptReader.isCompressedStream(file.path) {
                    // Compressed sessions are always read whole (METRICS 5.3).
                    partialHistory = true
                    if TranscriptReader.isFrameStream(file.path) {
                        // A frame stream cannot be entered in the middle, so it is not seeded at all (METRICS 5.1).
                        start = .end(file.stat.size)
                        readsBacklog = false
                    } else {
                        start = .tail(limits.tailWindowBytes)
                    }
                } else {
                    start = .beginning
                }
                let tracked = track(file, family: root.family, root: root.path, start: start)
                if readsBacklog {
                    backlog.append((file, tracked, start))
                } else if root.family == .droid {
                    droidBaselines.append(tracked)
                }
            }
        }
        sendCodexHomes()
        takeDroidBaselines(droidBaselines)
        backlog.sort { TranscriptDiscovery.startupOrder($0.file, $1.file) }
        let ordered = backlog.map(\.tracked)

        // Decoded on worker threads a bounded window ahead and consumed in startup order, so only that window of
        // decoded lines (and their tool events) is held at once, however large the backlog.
        let jobs = backlog.map { item in
            OrderedDecoder.Job(path: item.tracked.path, family: item.tracked.family,
                               size: Self.backlogBytes(item.start, size: item.file.stat.size),
                               reader: item.tracked.reader)
        }
        let totalBytes = max(1, jobs.reduce(Int64(0)) { $0 + $1.size })
        let decoder = OrderedDecoder(jobs: jobs, maxBytesAhead: Self.backlogBytesAhead)
        if !jobs.isEmpty {
            // At the caller's priority, as a concurrent loop on its queue would run.
            decoder.start(workers: min(jobs.count, max(1, min(ProcessInfo.processInfo.activeProcessorCount,
                                                                Self.maxDecodeWorkers))),
                          qos: Thread.current.qualityOfService)
        }
        var consumedBytes: Int64 = 0
        for (file, job) in zip(ordered, jobs) {
            if isCancelled() {
                decoder.cancel()
                break
            }
            guard let result = decoder.next() else { break }
            consumedBytes += job.size
            progress(min(1, Double(consumedBytes) / Double(totalBytes)))
            file.reader = result.reader
            if file.family.isDatabase { file.lastReadNs = DispatchTime.now().uptimeNanoseconds }
            summary.filesRead += 1
            summary.bytesRead += Int64(result.read.bytesRead)
            if result.read.didReset { file.resetParser() }
            var upserts: [ResponseUpsert] = []
            // Seeded actions count in the score, never in the work signals or live reporting (METRICS 6.10).
            file.parser.setSeeding(true)
            file.parser.consume(result.lines, tools: result.tools, deduper: &deduper) { upserts.append($0) }
            file.parser.setSeeding(false)
            if !result.read.failed { _ = file.parser.finishReadCycle { upserts.append($0) } }
            let project = projectName(of: file)
            for upsert in upserts { deliver(upsert, project: project, live: false, agent: agentState(of: file)) }
            finishRead(of: file, result: result.read)
        }
        decoder.cancel()
        decoder.waitForWorkers()
        let seededAt = DispatchTime.now().uptimeNanoseconds
        closeIdleDatabases(nowNs: seededAt)
        // The monitor returns the freed pages after seeding.
        let seededMs = clock()
        _ = hibernateIdleDatabases { seededMs - $0.lastStat.modifiedMs > Self.hotWindowMs }
        if let opencode, opencode.exists {
            summary.filesDiscovered += opencode.existingCount
            summary.filesRead += opencode.readyCount
            summary.bytesRead += opencode.databaseBytes
            apply(opencode.seed(todayStartMs: todayStartMs, deduper: &deduper), live: false)
        }
        if let zcode, zcode.exists {
            summary.filesDiscovered += zcode.existingCount
            summary.filesRead += zcode.readyCount
            summary.bytesRead += zcode.databaseBytes
            apply(zcode.seed(todayStartMs: todayStartMs, deduper: &deduper), live: false)
        }
        if let openclaw {
            apply(openclaw.seed(todayStartMs: todayStartMs, deduper: &deduper), live: false)
            summary.filesDiscovered += openclaw.databaseCount
            summary.filesRead += openclaw.readyDatabaseCount
            summary.bytesRead += openclaw.databaseBytes
        }
        if let hermes {
            apply(hermes.seed(todayStartMs: todayStartMs, deduper: &deduper), live: false)
            summary.filesDiscovered += hermes.filesDiscovered
            summary.filesRead += hermes.filesRead
            summary.bytesRead += hermes.bytesRead
        }
        if let devin {
            apply(devin.seed(todayStartMs: todayStartMs, deduper: &deduper), live: false)
            summary.filesDiscovered += devin.filesDiscovered
            summary.filesRead += devin.filesRead
            summary.bytesRead += devin.bytesRead
        }
        if let qoder {
            apply(qoder.seed(todayStartMs: todayStartMs, deduper: &deduper), source: .qoder, live: false)
            summary.filesDiscovered += qoder.filesDiscovered
            summary.filesRead += qoder.filesRead
            summary.bytesRead += qoder.bytesRead
        }
        if let openbitfun {
            apply(openbitfun.seed(todayStartMs: todayStartMs), source: .openbitfun, live: false)
            summary.filesDiscovered += openbitfun.filesDiscovered
            summary.filesRead += openbitfun.filesRead
            summary.bytesRead += openbitfun.bytesRead
        }
        if let minimax {
            apply(minimax.seed(todayStartMs: todayStartMs, deduper: &deduper), live: false)
            summary.filesDiscovered += minimax.filesDiscovered
            summary.filesRead += minimax.filesRead
            summary.bytesRead += minimax.bytesRead
        }
        if let alma {
            apply(alma.seed(todayStartMs: todayStartMs, deduper: &deduper), source: .alma, live: false)
            summary.filesDiscovered += alma.filesDiscovered
            summary.filesRead += alma.filesRead
            summary.bytesRead += alma.bytesRead
        }
        refreshModeContext()
        summary.partialHistory = partialHistory
        summary.durationMs = Double(DispatchTime.now().uptimeNanoseconds - started) / 1_000_000
        return summary
    }

    /// Factory Droid sessions older than the startup window start at their end and take their sidecar's counters as
    /// the baseline, so only later growth counts (METRICS 4.16). Sidecars are read concurrently.
    private func takeDroidBaselines(_ files: [TrackedFile]) {
        guard !files.isEmpty else { return }
        let paths = files.map { DroidPaths.sidecarPath(ofTranscript: $0.path) }
        let snapshots = OSAllocatedUnfairLock(initialState: [DroidSidecar.Snapshot?](repeating: nil, count: paths.count))
        let workers = min(paths.count, max(1, min(ProcessInfo.processInfo.activeProcessorCount, Self.maxDecodeWorkers)))
        DispatchQueue.concurrentPerform(iterations: workers) { worker in
            for index in stride(from: worker, to: paths.count, by: workers) {
                let snapshot = DroidSidecar.snapshot(paths[index])
                snapshots.withLock { $0[index] = snapshot }
            }
        }
        for (file, snapshot) in zip(files, snapshots.withLock { $0 }) {
            if let snapshot { file.parser.takeBaseline(snapshot) }
        }
    }

    /// The input the startup backlog may decode ahead of its consumer (a smaller window starves the consumer behind
    /// large files).
    static let backlogBytesAhead: Int64 = 256 << 20

    /// The bytes a backlog read covers: a tail window, or the whole file.
    private static func backlogBytes(_ start: FileTailer.Start, size: Int64) -> Int64 {
        switch start {
        case .tail(let window): min(window, size)
        case .end: 0
        case .beginning: size
        }
    }

    // MARK: - Live reading

    /// Reads files reported by the watcher. Unknown transcript paths under a root become new agents.
    @discardableResult
    func handleChanges(atCanonicalPaths reported: Set<String>) -> Bool {
        let paths = codex.orca.accountFolders.isEmpty ? reported : reported.filter(codex.concerns)
        var changed = false
        if let update = opencode?.handleChanges(atCanonicalPaths: paths, deduper: &deduper) {
            changed = apply(update, live: true)
        }
        if let zcode { changed = apply(zcode.handleChanges(atCanonicalPaths: paths, deduper: &deduper), live: true) || changed }
        if let openclaw {
            changed = apply(openclaw.handleChanges(atCanonicalPaths: paths, todayStartMs: todayStartMs, deduper: &deduper), live: true)
                || changed
        }
        if let hermes { changed = apply(hermes.handleChanges(atCanonicalPaths: paths, deduper: &deduper), live: true) || changed }
        if let devin { changed = apply(devin.handleChanges(atCanonicalPaths: paths, deduper: &deduper), live: true) || changed }
        if let qoder {
            changed = apply(qoder.handleChanges(atCanonicalPaths: paths, deduper: &deduper), source: .qoder, live: true)
                || changed
        }
        if let openbitfun {
            changed = apply(openbitfun.handleChanges(atCanonicalPaths: paths), source: .openbitfun, live: true) || changed
        }
        if let minimax {
            changed = apply(minimax.handleChanges(atCanonicalPaths: paths, deduper: &deduper), live: true) || changed
        }
        var handled: Set<String> = []
        for path in paths.sorted() {
            guard let (localPath, root) = localPath(forCanonical: path), handled.insert(localPath).inserted else { continue }
            if let file = files[localPath] ?? (root.family == .codex ? linkedRollout(localPath) : nil) {
                changed = read(file, live: true) || changed
            } else if let stat = root.family.stat(localPath) {
                changed = add(DiscoveredFile(path: localPath, stat: stat), root: root) || changed
            }
        }
        return changed
    }

    /// Tracks a transcript found while running and reads what counts of it.
    private func add(_ found: DiscoveredFile, root: Root) -> Bool {
        let position = start(ofNew: found, family: root.family)
        let file = track(found, family: root.family, root: root.path, start: position)
        if case .end = position { return false }
        return read(file, live: true)
    }

    /// Reads the databases whose changes arrived while their reads were throttled (METRICS 5.4).
    @discardableResult
    func readDirtyDatabases() -> Bool {
        guard !dirtyDatabasePaths.isEmpty else { return false }
        let now = DispatchTime.now().uptimeNanoseconds
        var changed = false
        for path in dirtyDatabasePaths.sorted() {
            guard let file = files[path], file.isDirty else {
                dirtyDatabasePaths.remove(path)
                continue
            }
            if now &- file.lastReadNs >= Self.databaseReadIntervalNs {
                changed = read(file, live: true) || changed
            }
        }
        return changed
    }

    /// Closes database connections idle for a minute, then the least recently changed beyond the limit.
    private func closeIdleDatabases(nowNs: UInt64) {
        guard !openDatabasePaths.isEmpty else { return }
        var open: [TrackedFile] = []
        open.reserveCapacity(openDatabasePaths.count)
        for path in Array(openDatabasePaths) {
            guard let file = files[path], file.family.isDatabase, file.reader.hasOpenConnection else {
                openDatabasePaths.remove(path)
                continue
            }
            if !file.wholeReadInFlight { open.append(file) }
        }
        guard !open.isEmpty else { return }
        for file in open where nowNs &- file.lastReadNs >= Self.databaseIdleNs {
            file.reader.closeConnection()
            openDatabasePaths.remove(file.path)
        }
        open = open.filter { $0.reader.hasOpenConnection }
        guard open.count > Self.maxOpenDatabases else { return }
        open.sort { $0.lastStat.modifiedNs != $1.lastStat.modifiedNs ? $0.lastStat.modifiedNs < $1.lastStat.modifiedNs : $0.path < $1.path }
        for file in open.prefix(open.count - Self.maxOpenDatabases) {
            file.reader.closeConnection()
            openDatabasePaths.remove(file.path)
        }
    }

    /// Drops the step and generation tables of idle Antigravity databases that `isCold` accepts, keeping their state.
    /// Returns how many released tables.
    private func hibernateIdleDatabases(where isCold: (TrackedFile) -> Bool) -> Int {
        guard !activeAntigravityPaths.isEmpty else { return 0 }
        var released = 0
        for path in Array(activeAntigravityPaths) {
            guard let file = files[path], file.family.isDatabase else {
                activeAntigravityPaths.remove(path)
                continue
            }
            guard !file.wholeReadInFlight, !file.isDirty, file.state.phase == .idle, !file.reader.hasOpenDatabaseSteps,
                  isCold(file) else { continue }
            if file.hibernateDatabase() { released += 1 }
            openDatabasePaths.remove(path)
            activeAntigravityPaths.remove(path)
        }
        return released
    }

    /// The 1-second fallback: stat files modified in the last two minutes.
    @discardableResult
    func pollRecentFiles(nowMs: Int64) -> Bool {
        var changed = false
        if let update = opencode?.refreshIfChanged(deduper: &deduper) {
            changed = apply(update, live: true)
        }
        if let update = zcode?.refreshIfChanged(deduper: &deduper) { changed = apply(update, live: true) || changed }
        if let openclaw { changed = apply(openclaw.refreshIfChanged(deduper: &deduper), live: true) || changed }
        if let hermes { changed = apply(hermes.poll(nowMs: nowMs, deduper: &deduper), live: true) || changed }
        if let devin { changed = apply(devin.poll(deduper: &deduper), live: true) || changed }
        if let qoder { changed = apply(qoder.poll(deduper: &deduper), source: .qoder, live: true) || changed }
        if let openbitfun { changed = apply(openbitfun.poll(), source: .openbitfun, live: true) || changed }
        if let minimax { changed = apply(minimax.poll(deduper: &deduper), live: true) || changed }
        if let alma { changed = apply(alma.poll(deduper: &deduper), source: .alma, live: true) || changed }
        var hot: [TrackedFile] = []
        for path in Array(hotFilePaths) {
            guard let file = files[path] else {
                hotFilePaths.remove(path)
                continue
            }
            let age = nowMs - file.lastStat.modifiedMs
            if age <= Self.hotWindowMs {
                hot.append(file)
            } else {
                hotFilePaths.remove(path)
            }
        }
        for file in hot.sorted(by: { $0.path < $1.path }) {
            guard let stat = file.family.stat(file.path) else {
                untrack(file.path)
                changed = true
                continue
            }
            if file.hasChanged(comparedTo: stat) { changed = read(file, live: true) || changed }
        }
        changed = readDirtyDatabases() || changed
        let nowNs = DispatchTime.now().uptimeNanoseconds
        closeIdleDatabases(nowNs: nowNs)
        hibernatedSinceRelief += hibernateIdleDatabases {
            $0.lastReadNs != 0 && nowNs &- $0.lastReadNs >= Self.databaseHibernateNs
        }
        if hibernatedSinceRelief >= 8 {
            hibernatedSinceRelief = 0
            malloc_zone_pressure_relief(nil, 0)
        }
        return changed
    }

    /// Full rediscovery: new files are read from offset 0, vanished files are dropped, and tracked files are re-checked
    /// in case the watcher missed a change: recently changed ones every round, the others in turns (never by calendar
    /// day, so a session that resumes after midnight is noticed like any other).
    @discardableResult
    func rediscover(todayStartMs: Int64) -> Bool {
        self.todayStartMs = todayStartMs
        var changed = refreshAvailability()
        var seen: Set<String> = []
        var fresh: [(DiscoveredFile, Root)] = []
        let recentSince = clock() - Self.recheckWindowMs
        let turn = FileID(recheckTurn)
        recheckTurn = (recheckTurn + 1) % Self.recheckTurns
        for (root, paths) in candidates(bounded: true) {
            for path in paths where seen.insert(path).inserted {
                if let file = files[path] {
                    guard file.lastStat.modifiedMs >= recentSince || file.fileID % FileID(Self.recheckTurns) == turn,
                          let stat = root.family.stat(path) else { continue }
                    if file.hasChanged(comparedTo: stat) { changed = read(file, live: true) || changed }
                } else if let stat = root.family.stat(path) {
                    fresh.append((DiscoveredFile(path: path, stat: stat), root))
                }
            }
        }
        for path in files.keys where !seen.contains(path) {
            untrack(path)
            changed = true
        }
        fresh.sort { TranscriptDiscovery.startupOrder($0.0, $1.0) }
        for (discovered, root) in fresh { changed = add(discovered, root: root) || changed }
        for file in files.values where file.family == .grokBuild {
            var upserts: [ResponseUpsert] = []
            if file.parser.refreshMetadata(deduper: &deduper, emit: { upserts.append($0) }) {
                for upsert in upserts { deliver(upsert, project: projectName(of: file), live: true, agent: agentState(of: file)) }
                // The metadata can change `isSubagent`, which the session counts read.
                fileSummaryDirty = true
                syncAgent(file)
                changed = true
            }
        }
        if let opencode {
            // A database that appeared, vanished or was replaced is read like at startup; its responses are not live.
            let (seeded, live) = opencode.rediscover(nowMs: clock(), todayStartMs: todayStartMs, deduper: &deduper)
            if let seeded {
                apply(seeded, live: false)
                changed = true
            }
            changed = apply(live, live: true) || changed
        }
        if let zcode {
            let (seeded, live) = zcode.rediscover(todayStartMs: todayStartMs, deduper: &deduper)
            changed = apply(seeded, live: false) || changed
            if let live { changed = apply(live, live: true) || changed }
        }
        if let openclaw {
            changed = apply(openclaw.rediscover(todayStartMs: todayStartMs, deduper: &deduper), live: true) || changed
        }
        if let hermes { changed = apply(hermes.rediscover(deduper: &deduper), live: true) || changed }
        if let devin { changed = apply(devin.rediscover(todayStartMs: todayStartMs, deduper: &deduper), live: true) || changed }
        if let qoder {
            changed = apply(qoder.rediscover(todayStartMs: todayStartMs, deduper: &deduper), source: .qoder, live: true)
                || changed
        }
        if let openbitfun {
            changed = apply(openbitfun.rediscover(todayStartMs: todayStartMs), source: .openbitfun, live: true) || changed
        }
        if let minimax {
            changed = apply(minimax.rediscover(todayStartMs: todayStartMs, deduper: &deduper), live: true) || changed
        }
        if let alma {
            changed = apply(alma.rediscover(todayStartMs: todayStartMs, deduper: &deduper), source: .alma, live: true)
                || changed
        }
        sendCodexHomes()
        return refreshModeContext() || changed
    }

    /// Checks the config files, `workbuddy.db` and `pi.sqlite`; agents take what changed.
    @discardableResult
    private func refreshModeContext() -> Bool {
        var workBuddy: [String: Set<String>] = [:]
        var piDesktop: [String: Set<String>] = [:]
        for file in files.values {
            if file.family.isWorkBuddy {
                let state = file.state
                if state.lastLineMs != nil, !state.isSubagent { workBuddy[file.root, default: []].insert(Self.sessionId(of: file)) }
            } else if file.family == .pi, file.parser.isPiDesktop {
                piDesktop[PiDesktopSession.database(ofTranscript: file.path), default: []]
                    .insert(PiDesktopSession.id(ofTranscript: file.path))
            }
        }
        guard modeContext.refresh(workBuddySessions: workBuddy, piDesktopSessions: piDesktop) else { return false }
        for file in files.values { syncAgent(file) }
        return true
    }

    private static func sessionId(of file: TrackedFile) -> String {
        ((file.path as NSString).lastPathComponent as NSString).deletingPathExtension
    }

    /// A source's configured value, where it has one per source (not Gemini CLI's, which depends on the model).
    func configuredModes(of source: SourceKind) -> ExecutionModes {
        guard let family = TranscriptFamily(source) else { return .empty }
        return modeContext.sourceConfigured(root: roots.first { $0.family == family && $0.enabled && $0.detected }?.path)
    }

    /// The parser's state with what the session-current stores and config files say.
    private func agentState(of file: TrackedFile) -> AgentState {
        var state = file.state
        state.configuredModes = modeContext.configured(family: file.family, root: file.root, model: state.model)
        if file.family.isWorkBuddy { state.sessionModes = modeContext.session(root: file.root, sessionId: Self.sessionId(of: file)) }
        if let session = piDesktopSession(of: file) {
            state.sessionModes = session.modes
            state.project = session.project ?? state.project
        }
        return state
    }

    private func piDesktopSession(of file: TrackedFile) -> PiDesktopSession? {
        file.family == .pi && file.parser.isPiDesktop ? modeContext.piDesktopSession(ofTranscript: file.path) : nil
    }

    /// Candidate paths of a root, limited to the most recently modified ones when there are too many.
    private func boundedCandidates(_ root: Root) -> [String] {
        let candidates = scan(root)
        guard candidates.count > TranscriptDiscovery.maxFiles else { return candidates }
        let ranked = candidates.compactMap { path -> DiscoveredFile? in
            if let file = files[path] { return DiscoveredFile(path: path, stat: file.lastStat) }
            guard let stat = root.family.stat(path) else { return nil }
            return DiscoveredFile(path: path, stat: stat)
        }
        return TranscriptDiscovery.mostRecent(ranked).map(\.path)
    }

    private func scan(_ root: Root) -> [String] {
        var index = indexes[root.path] ?? DirectoryIndex(root: root.path, names: root.names)
        let paths = index.scan()
        indexes[root.path] = index
        return paths
    }

    @discardableResult
    private func read(_ file: TrackedFile, live: Bool) -> Bool {
        if live, let schedule = wholeFileReads, file.reader.readsWholeFile {
            guard !file.wholeReadInFlight else {
                file.wholeReadAgain = true
                return false
            }
            file.wholeReadInFlight = true
            file.isDirty = false
            dirtyDatabasePaths.remove(file.path)
            if let stat = file.family.stat(file.path) { file.lastStat = stat }
            hotFilePaths.insert(file.path)
            schedule(WholeFileRead(path: file.path, family: file.family, fileID: file.fileID, reader: file.reader))
            return false
        }
        if file.family.isDatabase { return readDatabase(file, live: live) }
        var upserts: [ResponseUpsert] = []
        var completions: [ToolCompletion] = []
        let metadataChanged = file.parser.refreshMetadata(deduper: &deduper) { upserts.append($0) }
        for upsert in upserts { deliver(upsert, project: projectName(of: file), live: live, agent: agentState(of: file)) }
        upserts.removeAll(keepingCapacity: true)
        func consume(_ bytes: UnsafeRawBufferPointer, at offset: Int64) {
            file.parser.consume(rawLine: bytes, offset: offset, deduper: &deduper,
                                emit: { upserts.append($0) }, onToolResult: { completions.append($0) })
            if !upserts.isEmpty {
                let project = projectName(of: file)
                for upsert in upserts { deliver(upsert, project: project, live: live, agent: agentState(of: file)) }
                upserts.removeAll(keepingCapacity: true)
            }
            if !completions.isEmpty {
                for completion in completions { deliver(completion, agentId: file.path, source: file.state.source) }
                completions.removeAll(keepingCapacity: true)
            }
        }
        let result: FileTailer.ReadResult
        if file.family == .droid {
            // Byte offsets weigh each call's share of the sidecar's growth (METRICS 4.16).
            result = file.reader.read(onReset: { file.resetParser() }, onLineAt: consume)
        } else {
            result = file.reader.read(onReset: { file.resetParser() }, onMalformed: { file.parser.noteMalformedLine() }) { bytes in
                consume(bytes, at: 0)
            }
        }
        if result.failed, FileStat.lstat(file.path) == nil {
            untrack(file.path)
            return true
        }
        var cycleChanged = false
        if !result.failed {
            // Factory Droid: the transcript's new lines, then the sidecar, then the allocation (METRICS 4.16).
            file.parser.noteReadStart(result.startOffset)
            cycleChanged = file.parser.finishReadCycle { upserts.append($0) }
            let project = projectName(of: file)
            for upsert in upserts { deliver(upsert, project: project, live: live, agent: agentState(of: file)) }
        }
        finishRead(of: file, result: result)
        return metadataChanged || result.bytesRead > 0 || result.didReset || cycleChanged
    }

    /// One read of an Antigravity database, throttled while live (METRICS 5.4).
    private func readDatabase(_ file: TrackedFile, live: Bool) -> Bool {
        let now = DispatchTime.now().uptimeNanoseconds
        if live, file.lastReadNs != 0, now &- file.lastReadNs < Self.databaseReadIntervalNs {
            file.isDirty = true
            dirtyDatabasePaths.insert(file.path)
            return false
        }
        file.isDirty = false
        dirtyDatabasePaths.remove(file.path)
        file.lastReadNs = now
        let (batch, result) = file.reader.readDatabase()
        if result.failed, file.family.stat(file.path) == nil {
            untrack(file.path)
            return true
        }
        if result.didReset { file.resetParser() }
        var upserts: [ResponseUpsert] = []
        file.parser.consume(.antigravity(batch), deduper: &deduper) { upserts.append($0) }
        let project = projectName(of: file)
        for upsert in upserts { deliver(upsert, project: project, live: live, agent: agentState(of: file)) }
        finishRead(of: file, result: result)
        return result.bytesRead > 0 || result.didReset
    }

    /// Applies a whole-file read in one step. A key another file emitted first in the meantime stays that file's.
    /// Returns true when anything changed.
    @discardableResult
    func completeWholeFileRead(_ result: WholeFileResult) -> Bool {
        guard let file = files[result.path], file.fileID == result.fileID else { return false }
        file.wholeReadInFlight = false
        file.reader = result.reader
        if file.family.isDatabase { file.lastReadNs = DispatchTime.now().uptimeNanoseconds }
        if result.read.failed, file.family.stat(file.path) == nil {
            untrack(file.path)
            return true
        }
        if result.read.didReset { file.resetParser() }
        // Responses and tool results in the order they complete (METRICS 6.11 *Completion order*).
        var completed: [WholeFileCompletion] = []
        file.parser.consume(result.lines, tools: result.tools, deduper: &deduper,
                            emit: { completed.append(.upsert($0)) }, onToolResult: { completed.append(.tool($0)) })
        let project = projectName(of: file)
        for item in completed {
            switch item {
            case .upsert(let upsert): deliver(upsert, project: project, live: true, agent: agentState(of: file))
            case .tool(let completion): deliver(completion, agentId: file.path, source: file.state.source)
            }
        }
        finishRead(of: file, result: result.read)
        if file.wholeReadAgain {
            file.wholeReadAgain = false
            read(file, live: true)
        }
        return result.read.bytesRead > 0 || result.read.didReset
    }

    private func finishRead(of file: TrackedFile, result: FileTailer.ReadResult) {
        file.wasRead = true
        if let spendSink, file.collectsQuotaLines {
            let lines = file.parser.takeCodexQuotaLines()
            if !lines.isEmpty { spendSink.codexLines(lines, creator: file.parser.codexCreator) }
        }
        if file.family == .codex { codex.note(file.parser.codexQuota, file.parser.takeCodexQuotaNotes()) }
        if result.oversized || file.parser.hasPartialHistory { partialHistory = true }
        if result.failed {
            unreadablePaths.insert(file.path)
        } else {
            unreadablePaths.remove(file.path)
        }
        if file.family == .grokBuild, let stat = file.family.stat(file.path) {
            file.lastStat = stat
        } else if file.family == .droid, let stat = result.stat {
            // The transcript as it was read, with the sidecar's time folded in like `DroidPaths.stat`, so lines written
            // after this read still count as a change.
            file.lastStat = DroidPaths.folding(stat, ofTranscript: file.path)
        } else if let stat = result.stat {
            file.lastStat = stat
        }
        if file.family.isDatabase {
            if file.reader.hasOpenConnection {
                openDatabasePaths.insert(file.path)
            } else {
                openDatabasePaths.remove(file.path)
            }
            if !file.parser.isHibernated {
                activeAntigravityPaths.insert(file.path)
            }
        }
        hotFilePaths.insert(file.path)
        fileSummaryDirty = true
        syncAgent(file)
    }

    // MARK: - Engine

    /// Every agent the engine holds with its resolved parent and the responses the engine keeps (today's and the
    /// retention window): the probe's `perf` rows (METRICS 6.9 *Dumps*).
    func perfAgents() -> (agents: [EngineAgent], parents: [String: String], responses: [ResponseRecord]) {
        var parentLinks = self.parentLinks
        if parentLinksAreStale {
            let direct = opencodeLinks.merging(zcodeLinks) { first, _ in first }.merging(openclawLinks) { first, _ in first }
                .merging(qoderLinks) { first, _ in first }.merging(openbitfunLinks) { first, _ in first }
                .merging(minimaxLinks) { first, _ in first }.merging(almaLinks) { first, _ in first }
            parentLinks = AgentParents.resolve(Array(parentMembers.values), direct: direct)
        }
        var parents = parentLinks
        for (id, parent) in openclawLinks { parents[id] = parent }
        parents.merge(remote.parents) { local, _ in local }
        return (engine.agents.values.sorted { $0.id < $1.id }, parents, engine.storedResponses)
    }

    /// The stored performance history (METRICS 6.11): the baselines of the score card.
    func setPerfHistory(_ records: [PerfDayRecord]) {
        engine.setPerfHistory(records)
    }

    func advance(
        nowMs: Int64,
        todayStartMs: Int64,
        emitsEvents: Bool,
        subsets: Set<SubsetKey> = []
    ) -> (output: EngineOutput, events: [SpeedEvent]) {
        if parentLinksAreStale || remoteParentsChanged {
            if parentLinksAreStale {
                let direct = opencodeLinks.merging(zcodeLinks) { first, _ in first }.merging(openclawLinks) { first, _ in first }
                    .merging(qoderLinks) { first, _ in first }.merging(openbitfunLinks) { first, _ in first }
                .merging(minimaxLinks) { first, _ in first }.merging(almaLinks) { first, _ in first }
                parentLinks = AgentParents.resolve(Array(parentMembers.values), direct: direct)
            }
            engine.setParents(remote.hasHosts ? parentLinks.merging(remote.parents) { local, _ in local } : parentLinks)
            parentLinksAreStale = false
            remoteParentsChanged = false
        }
        let output = engine.advance(nowMs: nowMs, todayStartMs: todayStartMs, emitsEvents: emitsEvents, subsets: subsets)
        let events = pendingEvents + output.events
        pendingEvents.removeAll()
        return (output, events)
    }

    /// Responses currently held by the engine.
    var responses: [ResponseRecord] { engine.storedResponses }

    private func refreshFileSummary(todayStartMs: Int64) {
        guard fileSummaryDirty || cachedFileCountsDay != todayStartMs else { return }
        var counts: [SourceKind: Int] = [:]
        var malformed = 0
        var antigravityUnsupported = false
        let checkAntigravityUnsupported = enabledSources.contains(.antigravity)
        for file in files.values {
            let state = file.state
            malformed += state.malformedLines
            if checkAntigravityUnsupported, !antigravityUnsupported, file.family.isDatabase, file.parser.isUnsupported {
                antigravityUnsupported = true
            }
            guard let last = state.lastLineMs, last >= todayStartMs, enabledSources.contains(state.source) else { continue }
            if file.family.writesWorkBuddyFormat || [.kimi, .grokBuild, .pi, .droid, .qoderCli].contains(file.family),
               state.isSubagent {
                continue
            }
            counts[state.source, default: 0] += 1
        }
        cachedFileCounts = counts
        cachedFileCountsDay = todayStartMs
        cachedFileMalformedLines = malformed
        cachedAntigravityUnsupported = antigravityUnsupported
        fileSummaryDirty = false
    }

    var malformedLines: Int {
        refreshFileSummary(todayStartMs: todayStartMs)
        return removedMalformedLines + cachedFileMalformedLines + (opencode?.malformedRows ?? 0)
            + (openclaw?.malformedRows ?? 0) + (hermes?.malformedLines ?? 0) + (devin?.malformedLines ?? 0)
            + (qoder?.malformedLines ?? 0) + (openbitfun?.malformedLines ?? 0) + (minimax?.malformedLines ?? 0)
            + (alma?.malformedLines ?? 0)
    }

    var unreadableFileCount: Int {
        unreadablePaths.count + (opencode?.unreadableCount ?? 0) + (zcode?.unreadableCount ?? 0)
            + (openclaw?.unreadableDatabaseCount ?? 0) + (hermes?.unreadableFileCount ?? 0) + (devin?.unreadableCount ?? 0)
            + (qoder?.unreadableCount ?? 0) + (openbitfun?.unreadableCount ?? 0) + (minimax?.unreadableCount ?? 0)
            + (alma?.unreadableCount ?? 0)
    }

    /// Antigravity databases whose connection is open.
    var openDatabaseCount: Int {
        openDatabasePaths.count
    }

    /// Sources with data this version cannot read: OpenCode, or an Antigravity database without its tables.
    var unsupportedSources: [SourceKind] {
        refreshFileSummary(todayStartMs: todayStartMs)
        var sources: [SourceKind] = []
        if opencode?.hasUnsupported == true { sources.append(.opencode) }
        if zcode?.hasUnsupported == true { sources.append(.zcode) }
        if enabledSources.contains(.antigravity), cachedAntigravityUnsupported {
            sources.append(.antigravity)
        }
        if openclaw?.hasUnsupportedDatabase == true { sources.append(.openclaw) }
        if devin?.hasUnsupported == true { sources.append(.devin) }
        if qoder?.hasUnsupported == true { sources.append(.qoder) }
        if minimax?.hasUnsupported == true { sources.append(.minimaxCode) }
        if alma?.hasUnsupported == true { sources.append(.alma) }
        return sources
    }

    /// Agents of each source with at least one line today; WorkBuddy, Kimi Code CLI, Grok Build, Pi, Factory Droid,
    /// Qoder CLI and CodeBuddy Code count main sessions only (DESIGN 5).
    func sessionCounts(todayStartMs: Int64) -> [SourceKind: Int] {
        refreshFileSummary(todayStartMs: todayStartMs)
        var counts = cachedFileCounts
        if let opencode, enabledSources.contains(.opencode) {
            counts[.opencode] = opencode.activeSessionCount(todayStartMs: todayStartMs)
        }
        if let zcode { counts[.zcode] = zcode.activeSessionCount(todayStartMs: todayStartMs) }
        if let openclaw { counts[.openclaw] = openclaw.activeSessionCount(todayStartMs: todayStartMs) }
        if let hermes { counts[.hermes] = hermes.activeSessionCount(todayStartMs: todayStartMs) }
        if let devin { counts[.devin] = devin.activeSessionCount(todayStartMs: todayStartMs) }
        if let qoder { counts[.qoder] = qoder.activeSessionCount(todayStartMs: todayStartMs) }
        if let openbitfun { counts[.openbitfun] = openbitfun.activeSessionCount(todayStartMs: todayStartMs) }
        if let minimax { counts[.minimaxCode] = minimax.activeSessionCount(todayStartMs: todayStartMs) }
        if let alma { counts[.alma] = alma.activeSessionCount(todayStartMs: todayStartMs) }
        return counts
    }

    /// `agent`: the state of the agent the response belongs to, as read so far; nil falls back to what the engine holds.
    private func deliver(_ upsert: ResponseUpsert, project: String, live: Bool, agent: @autoclosure () -> AgentState?) {
        guard enabledSources.contains(upsert.record.source) else { return }
        let nowMs = live ? clock() : nil
        if let event = engine.upsert(upsert.record, project: project, isCompletion: upsert.isCompletion, emitsEvents: live,
                                     nowMs: nowMs, currentModes: agent().map {
                                         EffortAndSpeed(facts: $0.modes, session: $0.sessionModes, configured: $0.configuredModes)
                                     }) {
            pendingEvents.append(event)
        }
    }

    /// A tool call whose first result was read (METRICS 11.10 *Counting*): live reporting counts it while its watch is on.
    private func deliver(_ completion: ToolCompletion, agentId: String, source: SourceKind) {
        guard reportWatch != nil, enabledSources.contains(source) else { return }
        engine.recordToolCompletion(completion, agentId: agentId, source: source, nowMs: clock())
    }

    private func syncAgent(_ file: TrackedFile) {
        let state = file.state
        if state.lastLineMs != nil, enabledSources.contains(state.source) {
            let member = AgentParents.Member(id: file.path, family: file.family, thread: state.thread)
            if parentMembers.updateValue(member, forKey: file.path) != member { parentLinksAreStale = true }
            engine.setAgent(EngineAgent(id: file.path, state: agentState(of: file), parentId: parentLinks[file.path]))
        } else {
            removeAgent(file.path)
        }
    }

    private func removeAgent(_ path: String) {
        if parentMembers.removeValue(forKey: path) != nil { parentLinksAreStale = true }
        engine.removeAgent(id: path)
    }

    private func projectName(of file: TrackedFile) -> String {
        piDesktopSession(of: file)?.project ?? file.state.project ?? EngineAgent.fallbackProject(for: file.path)
    }

    // MARK: - OpenCode

    @discardableResult
    private func apply(_ update: OpencodeSource.Update, live: Bool) -> Bool {
        guard !update.isEmpty else { return false }
        for (upsert, project) in update.upserts {
            deliver(upsert, project: project, live: live, agent: update.agents[upsert.record.agentId])
        }
        for id in update.removedAgents { engine.removeAgent(id: id) }
        for (id, state) in update.agents {
            if state.lastLineMs != nil {
                engine.setAgent(EngineAgent(id: id, state: state, parentId: parentLinks[id]))
            } else {
                engine.removeAgent(id: id)
            }
        }
        let links = opencode?.parentLinks ?? [:]
        if links != opencodeLinks {
            opencodeLinks = links
            parentLinksAreStale = true
        }
        return true
    }

    @discardableResult
    private func apply(_ update: ZcodeSource.Update, live: Bool) -> Bool {
        for (upsert, project) in update.upserts {
            deliver(upsert, project: project, live: live, agent: update.agents[upsert.record.agentId])
        }
        for id in update.removedAgents { engine.removeAgent(id: id) }
        for (id, state) in update.agents {
            if state.lastLineMs != nil { engine.setAgent(EngineAgent(id: id, state: state, parentId: zcode?.parentLinks[id])) }
        }
        let links = zcode?.parentLinks ?? [:]
        if links != zcodeLinks {
            zcodeLinks = links
            parentLinksAreStale = true
        }
        return !update.isEmpty
    }

    @discardableResult
    private func apply(_ update: OpenClawSource.Update, live: Bool) -> Bool {
        guard !update.isEmpty else { return false }
        var tools = update.toolResults[...]
        for (index, (upsert, project)) in update.upserts.enumerated() {
            while let next = tools.first, next.afterUpserts <= index {
                deliver(next.completion, agentId: next.agentId, source: .openclaw)
                tools = tools.dropFirst()
            }
            deliver(upsert, project: project, live: live, agent: update.agents[upsert.record.agentId])
        }
        for next in tools { deliver(next.completion, agentId: next.agentId, source: .openclaw) }
        for id in update.removedAgents { engine.removeAgent(id: id) }
        let links = openclaw?.parentLinks ?? [:]
        if links != openclawLinks {
            openclawLinks = links
            parentLinksAreStale = true
        }
        for (id, state) in update.agents {
            if state.lastLineMs != nil, enabledSources.contains(.openclaw) {
                engine.setAgent(EngineAgent(id: id, state: state, parentId: parentLinks[id]))
            } else {
                engine.removeAgent(id: id)
            }
        }
        return true
    }

    @discardableResult
    private func apply(_ update: HermesSource.Update, live: Bool) -> Bool {
        if hermes?.partialHistory == true { partialHistory = true }
        guard !update.isEmpty else { return false }
        for (upsert, project) in update.upserts {
            deliver(upsert, project: project, live: live, agent: update.agents[upsert.record.agentId])
        }
        for id in update.removedAgents { engine.removeAgent(id: id) }
        for (id, state) in update.agents {
            if state.lastLineMs != nil, enabledSources.contains(.hermes) {
                var agent = EngineAgent(id: id, state: state)
                if let project = update.projects[id] { agent.project = project }
                engine.setAgent(agent)
            } else {
                engine.removeAgent(id: id)
            }
        }
        return true
    }

    /// Devin's, Qoder IDE's and Alma's databases and OpenBitFun's ledgers (METRICS 4.17, 4.18, 4.21, 4.25); all but
    /// Devin's name the parents of sub-agents.
    @discardableResult
    private func apply(_ update: DevinSource.Update, source: SourceKind = .devin, live: Bool) -> Bool {
        guard !update.isEmpty else { return false }
        if source == .qoder, let links = qoder?.parentLinks, links != qoderLinks {
            qoderLinks = links
            parentLinksAreStale = true
        }
        if source == .openbitfun, let links = openbitfun?.parentLinks, links != openbitfunLinks {
            openbitfunLinks = links
            parentLinksAreStale = true
        }
        if source == .alma, let links = alma?.parentLinks, links != almaLinks {
            almaLinks = links
            parentLinksAreStale = true
        }
        for entry in update.upserts {
            deliver(entry.upsert, project: entry.project, live: live && !entry.seeded,
                    agent: update.agents[entry.upsert.record.agentId])
        }
        for id in update.removedAgents { engine.removeAgent(id: id) }
        for (id, state) in update.agents {
            if state.lastLineMs != nil, enabledSources.contains(source) {
                engine.setAgent(EngineAgent(id: id, state: state, parentId: source == .devin ? nil : parentLinks[id]))
            } else {
                engine.removeAgent(id: id)
            }
        }
        return true
    }

    /// MiniMax Code's runtime databases (METRICS 4.24): sub-agent sessions name their parent, and a call's tool
    /// results count after the responses read before them.
    @discardableResult
    private func apply(_ update: MinimaxSource.Update, live: Bool) -> Bool {
        guard !update.isEmpty else { return false }
        if let links = minimax?.parentLinks, links != minimaxLinks {
            minimaxLinks = links
            parentLinksAreStale = true
        }
        var tools = update.toolResults[...]
        for (index, entry) in update.upserts.enumerated() {
            while let next = tools.first, next.afterUpserts <= index {
                deliver(next.completion, agentId: next.agentId, source: .minimaxCode)
                tools = tools.dropFirst()
            }
            deliver(entry.upsert, project: entry.project, live: live && !entry.seeded,
                    agent: update.agents[entry.upsert.record.agentId])
        }
        for next in tools { deliver(next.completion, agentId: next.agentId, source: .minimaxCode) }
        for id in update.removedAgents { engine.removeAgent(id: id) }
        for (id, state) in update.agents {
            if state.lastLineMs != nil, enabledSources.contains(.minimaxCode) {
                engine.setAgent(EngineAgent(id: id, state: state, parentId: parentLinks[id]))
            } else {
                engine.removeAgent(id: id)
            }
        }
        return true
    }

    // MARK: - Remote hosts (REMOTE 7)

    /// Applies the remote feed's changes; true when the engine changed. Live completions become pending events.
    @discardableResult
    func applyRemote(_ changes: [RemoteFeedChange]) -> Bool {
        guard !changes.isEmpty else { return false }
        let result = remote.apply(changes, to: &engine, enabledSources: enabledSources, watching: reportWatch != nil,
                                  nowMs: clock)
        pendingEvents += result.events
        if result.parentsChanged { remoteParentsChanged = true }
        return result.changed
    }

    // MARK: - Live reporting (METRICS 11.10)

    /// The report watch's epoch from the reporting side, nil while it is off: completions count in it from now on.
    func setReportWatch(_ epoch: Int?) {
        guard epoch != reportWatch else { return }
        reportWatch = epoch
        engine.setPerfWatch(epoch)
    }

    // MARK: - Tracking

    private func track(_ file: DiscoveredFile, family: TranscriptFamily, root: String, start: FileTailer.Start) -> TrackedFile {
        let tracked = TrackedFile(
            path: file.path, family: family, root: root, fileID: nextFileID, stat: file.stat, start: start,
            maxLineBytes: limits.maxLineBytes
        )
        nextFileID &+= 1
        if spendSink != nil, family == .codex { tracked.collectsQuotaLines = true }
        files[file.path] = tracked
        if file.stat.modifiedMs >= clock() - Self.hotWindowMs || start != .end(file.stat.size) {
            hotFilePaths.insert(file.path)
        }
        fileSummaryDirty = true
        return tracked
    }

    private func untrack(_ path: String) {
        guard let file = files.removeValue(forKey: path) else { return }
        dirtyDatabasePaths.remove(path)
        openDatabasePaths.remove(path)
        activeAntigravityPaths.remove(path)
        hotFilePaths.remove(path)
        fileSummaryDirty = true
        removedMalformedLines += file.state.malformedLines
        unreadablePaths.remove(path)
        removeAgent(path)
    }

    /// Maps an FSEvents (canonical) path to the configured-root path, if it names a candidate transcript (an
    /// Antigravity `-wal` names its database).
    private func localPath(forCanonical changed: String) -> (String, Root)? {
        for root in roots where root.enabled && root.available {
            let path = root.family.transcriptPath(forChanged: changed)
            guard root.names.matches((path as NSString).lastPathComponent) else { continue }
            let prefix = root.canonicalPath == "/" ? "/" : root.canonicalPath + "/"
            guard path.hasPrefix(prefix) else { continue }
            let relative = path.dropFirst(prefix.count)
            let components = relative.split(separator: "/", omittingEmptySubsequences: true)
            guard !components.isEmpty, root.names.accepts(relativeComponents: components),
                  !relative.contains("/../") else { return nil }
            let localPrefix = root.path == "/" ? "/" : root.path + "/"
            return (localPrefix + relative, root)
        }
        return nil
    }
}
