import Foundation

/// Computes the daily history (METRICS 8): every transcript of the enabled sources (plus Codex `archived_sessions`,
/// every omp and Pi root, every Antigravity conversation database, every Hermes Agent log of every profile, every
/// Factory Droid session with its sidecar, every OpenBitFun ledger file, every MiniMax Code session and every date of
/// Alma's databases) and every OpenCode session, parsed completely with the live rules, in startup order,
/// incrementally against a `HistoryDatabase`.
///
/// Not thread-safe: one owner (a serial queue) drives it.
final class HistoryAnalyzer {
    /// Bumped whenever a parser change alters results; stored files of other versions are analysed again.
    /// 2: per-model measured output and time (METRICS 8). 3: cost (METRICS 9.7). 5: reasoning effort and speed.
    /// 6: the copied prefix of paginated Codex sub-agents (METRICS 3.5). 7: the unpriced facts (METRICS 9.10).
    /// 8: the task records of the retired task score. 9: the performance records (METRICS 6.11).
    /// 10: the effort and speed of omp, OpenClaw, Kimi, ZCode, Antigravity and Droid responses.
    /// 11: Grok Build reasoning counted apart from its output (METRICS 4.12).
    /// 12: the measured attempts of WorkBuddy calls (METRICS 4.9), which change their duration and `firstMs`.
    /// 13: PI-Desktop's transcripts (METRICS 4.13), stored empty where a user location already named them.
    static let analysisVersion: Int64 = 13
    /// The current price table (`PriceTable.identity`) of the last complete run; when it changes, files with unpriced
    /// responses are analysed again (METRICS 9.7).
    static let priceVersionKey = "priceTableVersion"
    static let opencodeFamily = "opencode"
    static let openclawFamily = "openclaw"
    /// Meta key prefix of an analysed OpenClaw database's identity.
    static let openclawMetaPrefix = "openclaw:"
    /// Meta key prefixes of an analysed OpenCode or ZCode database's identity, one per database (METRICS 2.1).
    static let opencodeMetaPrefix = "opencode:"
    static let zcodeMetaPrefix = "zcode:"
    static let hermesFamily = "hermes"
    static let devinFamily = "devin"
    static let qoderFamily = "qoder"
    static let openbitfunFamily = "openbitfun"
    static let minimaxFamily = "minimaxCode"
    static let almaFamily = "alma"
    static let maxWorkers = 4

    struct Options: Sendable {
        var timeZone: TimeZone
        var analysisVersion: Int64 = HistoryAnalyzer.analysisVersion
        var workers: Int = HistoryAnalyzer.defaultWorkers
        /// Contributions are written in batches at least this often.
        var saveIntervalMs: Int64 = 1500
        /// The analysis time; nil: the run's start. Tests pin it.
        var nowMs: Int64?

        init(timeZone: TimeZone = .current) {
            self.timeZone = timeZone
        }
    }

    struct Progress: Equatable, Sendable {
        var filesDone = 0
        var filesTotal = 0
        var bytesDone: Int64 = 0
        var bytesTotal: Int64 = 0

        var fraction: Double {
            if bytesTotal > 0 { return min(1, Double(bytesDone) / Double(bytesTotal)) }
            return filesTotal > 0 ? Double(filesDone) / Double(filesTotal) : 1
        }
    }

    struct Report: Equatable, Sendable {
        var filesDiscovered = 0
        var filesAnalyzed = 0
        var bytesAnalyzed: Int64 = 0
        var sessionsAnalyzed = 0
        var filesUnreadable = 0
        var durationMs: Double = 0
        var cancelled = false
    }

    static func clockMs() -> Int64 { Clock.milliseconds(Date()) }

    /// The quota estimate's share of the history (QUOTAS 10.3) after a complete run; nil before one.
    var estimateHistory: QuotaEstimateHistory? {
        lastCompleteRunStartMs.map {
            QuotaEstimateHistory(files: estimateFiles.filter { !$0.value.isEmpty },
                                 cutMs: QuotaEstimateHistory.cut(analysisStartMs: $0))
        }
    }

    /// An app that runs for weeks keeps the days that still count, not every day since its launch.
    private func pruneEstimates(nowMs: Int64) {
        let keep = nowMs - QuotaEstimateConstants.keepMs
        for (path, file) in estimateFiles
        where file.spend.contains(where: { $0.endMs < keep }) || file.lines.contains(where: { $0.ts < keep }) {
            estimateFiles[path] = file.compacted(keepMs: keep)
        }
    }

    /// Half the cores, at most four: the first analysis stays short without crowding the machine.
    static var defaultWorkers: Int {
        max(2, min(maxWorkers, ProcessInfo.processInfo.activeProcessorCount / 2))
    }

    let database: HistoryDatabase
    /// Shared with the live engine in the app, so today is priced alike (METRICS 9.6).
    let pricing: PriceBook
    private(set) var entries: [String: HistoryDatabase.Entry]
    private var peaks: [String: Double]
    private var indexes: [String: DirectoryIndex] = [:]
    /// One name for every Codex rollout that Orca links into several homes (METRICS 4.2 *Same file*).
    private var rolloutNames = RolloutNames()
    /// Factory Droid sessions' parent ids by transcript, read once per transcript identity (`DroidHistoryIdentity`).
    private var droidParents = DroidHistoryIdentity.ParentCache()
    /// The parent sidecar each Factory Droid session last found unreadable, carried from one analysis to the next
    /// (METRICS 4.16 Own counters); a relaunch starts without it.
    private var droidUnreadableParents: [String: DroidPaths.Signature] = [:]
    /// Devin's databases as last read by this analyser (METRICS 4.17 *History*).
    private let devinPlanner = DevinHistoryPlanner()
    /// Qoder IDE's databases as last read by this analyser (METRICS 4.18 *History*).
    private let qoderPlanner = QoderHistoryPlanner()
    /// OpenBitFun's ledgers and sessions as last read by this analyser (METRICS 4.21 *History*).
    private let openbitfunPlanner = OpenBitFunHistoryPlanner()
    /// MiniMax Code's databases as last read by this analyser (METRICS 4.24 *History*).
    private let minimaxPlanner = MinimaxHistoryPlanner()
    /// Alma's databases as last read by this analyser (METRICS 4.25 *History*).
    private let almaPlanner = AlmaHistoryPlanner()
    /// Bumped whenever performance records are written.
    private(set) var perfVersion = 0
    /// Every file's share of the quota estimate's ledger (QUOTAS 10.3), by path, with the version it was made with.
    private(set) var estimateFiles: [String: QuotaEstimateFile] = [:]
    private var estimateVersions: [String: Int64] = [:]
    /// When the last complete run started: the history holds the spend that ended two minutes before it.
    private(set) var lastCompleteRunStartMs: Int64?
    private lazy var estimateModels = QuotaModelIds(pricing: pricing)

    init(database: HistoryDatabase, pricing: PriceBook = PriceBook()) throws {
        self.database = database
        self.pricing = pricing
        entries = try database.loadEntries()
        peaks = try database.peaks()
        let keep = Self.clockMs() - QuotaEstimateConstants.keepMs
        for (path, stored) in (try? database.estimateFiles(keepMs: keep)) ?? [:] {
            estimateFiles[path] = stored.file
            estimateVersions[path] = stored.version
        }
        let repaired = pricing.restore(bindings: try database.priceBindings(), tables: try database.priceTables())
        if !repaired.isEmpty {
            PricingLog.logger.notice("Price bindings without a valid table rebound to the current table: \(repaired.count, privacy: .public)")
        }
        try saveBindings()
    }

    /// Stores the dates bound since the last save, with a copy of each referenced table.
    func saveBindings() throws {
        let bindings = pricing.takeNewBindings()
        guard !bindings.isEmpty else { return }
        let pricing = self.pricing
        try database.savePriceBindings(bindings) { pricing.table(version: $0)?.data }
    }

    // MARK: - Planning

    private struct PlannedFile {
        var path: String
        var family: TranscriptFamily
        var root: String
        /// For an Antigravity database, the `.db` with its `-wal` folded in.
        var stat: FileStat
        var previous: HistoryDatabase.Entry?
        /// A Factory Droid session's stored identity: its transcript with its sidecar and its parent's sidecar.
        var droidIdentity: DroidHistoryIdentity?
    }

    private struct PlannedSession {
        var info: OpencodeSessionInfo
        var identity: (rows: Int64, modified: Int64)
        var previous: HistoryDatabase.Entry?
    }

    private struct PlannedZcodeSession {
        var path: String
        var records: [ResponseRecord]
        var modified: Int64
        var previous: HistoryDatabase.Entry?
        /// The dedupe owner of its database (METRICS 2.1).
        var fileID: FileID
    }

    /// One OpenCode database with its sessions to analyse again.
    private struct PlannedOpencodeDatabase {
        var database: OpencodeDatabase
        var sessions: [PlannedSession]
        var metaKey: String
        var identity: String
        var fileID: FileID
    }

    /// A database of the source's list (OpenCode, ZCode) and whether it is unchanged since the last complete run.
    private struct ListedDatabase {
        var position: Int
        var path: String
        var stat: FileStat
        var metaKey: String
        var identity: String
        var unchanged: Bool
    }

    /// One OpenClaw transcript window to analyse again (METRICS 4.14): its responses were read during planning.
    private struct PlannedOpenClawWindow {
        var agentId: String
        var records: [ResponseRecord]
        var keys: [String]
        var identity: (rows: Int64, modified: Int64)
        var previous: HistoryDatabase.Entry?
        /// Its completions in order (METRICS 6.11); calls of an entry another window owns are dropped in `run`, where
        /// the dedupe set knows the windows read before it.
        var completions: [OpenClawCompletion] = []
    }

    /// A planned OpenClaw window's completion, with the key of the entry that issued a call.
    private enum OpenClawCompletion {
        case response(String)
        case call(ToolCompletion, entryKey: String?)
    }

    private struct PlannedOpenClawDatabase {
        var path: String
        var identity: String
        var windows: [PlannedOpenClawWindow] = []
    }

    /// One Hermes Agent log file to analyse again, stored under its identity so a rotation keeps its contributions.
    private struct PlannedHermesFile {
        var entryKey: String
        var path: String
        var folder: String
        var stat: FileStat
        var previous: HistoryDatabase.Entry?
    }

    private struct Plan {
        var files: [PlannedFile] = []
        var discovered = 0
        var opencode: [PlannedOpencodeDatabase] = []
        var zcode: [PlannedZcodeSession] = []
        /// Meta key → identity of every ZCode database read this run.
        var zcodeIdentities: [String: String] = [:]
        var openclaw: [PlannedOpenClawDatabase] = []
        var hermes: [PlannedHermesFile] = []
        var devin: [(entry: DevinHistoryEntry, previous: HistoryDatabase.Entry?)] = []
        var qoder: [(entry: DevinHistoryEntry, previous: HistoryDatabase.Entry?)] = []
        var openbitfun: [(entry: OpenBitFunHistoryEntry, previous: HistoryDatabase.Entry?)] = []
        var minimax: [MinimaxHistoryDatabase] = []
        var alma: [(entry: DevinHistoryEntry, previous: HistoryDatabase.Entry?)] = []

        var minimaxSessions: Int { minimax.reduce(0) { $0 + $1.sessions.count } }

        var openclawWindows: Int { openclaw.reduce(0) { $0 + $1.windows.count } }

        var bytes: Int64 { files.reduce(0) { $0 + $1.stat.size } + hermes.reduce(0) { $0 + $1.stat.size } }
    }

    /// The work a run would do: discovered files whose identity or analysis version changed, and changed OpenCode
    /// sessions; after a price table change also those with unpriced responses. Cheap when nothing changed.
    private func plan(configuration: MonitorConfiguration, options: Options, zoneChanged: Bool, repricing: Bool) throws -> Plan {
        var plan = Plan()
        var seen: Set<String> = []
        let found = candidates(configuration), otherNames = rolloutNames.aliases
        for (family, root, paths) in found {
            for path in paths where (otherNames.isEmpty || otherNames[path] == nil) && seen.insert(path).inserted {
                guard let stat = family.stat(path) else { continue }
                plan.discovered += 1
                let previous = entries[path]
                let droidIdentity = family == .droid ? DroidHistoryIdentity(path: path, stat: stat, parents: &droidParents) : nil
                let size = droidIdentity?.size ?? stat.size
                let modified = droidIdentity?.modified ?? stat.modifiedNs
                let estimateMissing = estimateVersions[path] != QuotaEstimateFile.version
                    && modified / 1_000_000 >= (options.nowMs ?? Self.clockMs()) - QuotaEstimateConstants.keepMs
                if let previous, !zoneChanged, previous.version == options.analysisVersion,
                   previous.family == family.rawValue, previous.size == size, previous.modified == modified,
                   !(repricing && previous.hasUnpriced), !estimateMissing {
                    continue
                }
                plan.files.append(PlannedFile(path: path, family: family, root: root, stat: stat, previous: previous,
                                              droidIdentity: droidIdentity))
            }
        }
        plan.files.sort { lhs, rhs in
            TranscriptDiscovery.startupOrder(DiscoveredFile(path: lhs.path, stat: lhs.stat), DiscoveredFile(path: rhs.path, stat: rhs.stat))
        }
        if configuration.readsOpencode {
            try planOpencode(configuration: configuration, options: options, zoneChanged: zoneChanged, repricing: repricing, into: &plan)
        }
        if configuration.readsZcode {
            try planZcode(configuration: configuration, options: options, zoneChanged: zoneChanged, repricing: repricing, into: &plan)
        }
        if configuration.readsOpenclaw {
            try planOpenclaw(configuration: configuration, options: options, zoneChanged: zoneChanged, repricing: repricing, into: &plan)
        }
        if configuration.readsHermes {
            planHermes(configuration: configuration, options: options, zoneChanged: zoneChanged, repricing: repricing, into: &plan)
        }
        if configuration.readsDevin {
            let version = options.analysisVersion
            let reprices = repricing && entries.values.contains { $0.family == Self.devinFamily && $0.hasUnpriced }
            let planned = devinPlanner.plan(roots: configuration.resolvedDevinRoots) { key, size, modified in
                guard let previous = entries[key], !zoneChanged, !reprices else { return false }
                return previous.family == Self.devinFamily && previous.version == version && previous.size == size
                    && previous.modified == modified
            }
            plan.discovered += devinPlanner.discovered
            plan.devin = planned.map { ($0, entries[$0.key]) }
        }
        if configuration.readsQoder {
            let version = options.analysisVersion
            let reprices = repricing && entries.values.contains { $0.family == Self.qoderFamily && $0.hasUnpriced }
            let planned = qoderPlanner.plan(roots: configuration.resolvedQoderRoots) { key, size, modified in
                guard let previous = entries[key], !zoneChanged, !reprices else { return false }
                return previous.family == Self.qoderFamily && previous.version == version && previous.size == size
                    && previous.modified == modified
            }
            plan.discovered += qoderPlanner.discovered
            plan.qoder = planned.map { ($0, entries[$0.key]) }
        }
        if configuration.readsOpenbitfun {
            let version = options.analysisVersion
            let reprices = repricing && entries.values.contains { $0.family == Self.openbitfunFamily && $0.hasUnpriced }
            let planned = openbitfunPlanner.plan(roots: configuration.resolvedOpenbitfunRoots) { key, size, modified in
                guard let previous = entries[key], !zoneChanged, !reprices else { return false }
                return previous.family == Self.openbitfunFamily && previous.version == version && previous.size == size
                    && previous.modified == modified
            }
            plan.discovered += openbitfunPlanner.discovered
            plan.openbitfun = planned.map { ($0, entries[$0.key]) }
        }
        if configuration.readsMinimax {
            let version = options.analysisVersion
            let reprices = repricing && entries.values.contains { $0.family == Self.minimaxFamily && $0.hasUnpriced }
            plan.minimax = minimaxPlanner.plan(roots: configuration.resolvedMinimaxRoots) { key, size, modified in
                guard let previous = entries[key], !zoneChanged, !reprices else { return false }
                return previous.family == Self.minimaxFamily && previous.version == version && previous.size == size
                    && previous.modified == modified
            }
            plan.discovered += minimaxPlanner.discovered
        }
        if configuration.readsAlma {
            let version = options.analysisVersion
            let reprices = repricing && entries.values.contains { $0.family == Self.almaFamily && $0.hasUnpriced }
            let planned = almaPlanner.plan(roots: configuration.resolvedAlmaRoots) { key, size, modified in
                guard let previous = entries[key], previous.family == Self.almaFamily else { return false }
                // Alma deletes old steps: a date with fewer rows than before keeps what was read from them.
                if size < previous.size { return true }
                return !zoneChanged && !reprices && previous.version == version && previous.size == size
                    && previous.modified == modified
            }
            plan.discovered += almaPlanner.discovered
            plan.alma = planned.map { ($0, entries[$0.key]) }
        }
        return plan
    }

    /// The transcripts of every root that exists. With several Codex homes `rolloutNames` tells which names stand for a
    /// rollout found under another one; the name that has stored contributions stays in use.
    private func candidates(_ configuration: MonitorConfiguration) -> [(family: TranscriptFamily, root: String, paths: [String])] {
        var found: [(family: TranscriptFamily, root: String, paths: [String])] = []
        for (family, root) in Self.roots(configuration) where TranscriptDiscovery.isAvailable(root: root) {
            // The daily history has no file-count limit (METRICS 8).
            var index = indexes[root] ?? DirectoryIndex(root: root, names: family.names(ofRoot: root), maxCandidates: .max)
            found.append((family, root, index.scan()))
            indexes[root] = index
        }
        let codex = found.filter { $0.family == .codex }
        let archives = Set(codex.map { MonitorConfiguration.codexArchiveRoot(of: $0.root) })
        let homes = codex.count { !archives.contains($0.root) }
        rolloutNames.update(homes > 1 ? codex.map(\.paths) : []) { path, _ in entries[path] != nil }
        return found
    }

    /// Hermes Agent's log files (METRICS 4.15, 8): per log folder in startup order, each stored under its identity
    /// (device and inode), so a renamed (rotated) file is unchanged and the deleted oldest keeps its contributions.
    private func planHermes(configuration: MonitorConfiguration, options: Options, zoneChanged: Bool,
                            repricing: Bool, into plan: inout Plan) {
        var seen: Set<String> = []
        for folder in configuration.resolvedHermesFolders {
            for file in HermesSource.discover(folder).sorted(by: TranscriptDiscovery.startupOrder) {
                let key = Self.hermesEntryKey(file.stat.identity)
                guard seen.insert(key).inserted else { continue }
                plan.discovered += 1
                let previous = entries[key]
                if let previous, !zoneChanged, previous.version == options.analysisVersion, previous.family == Self.hermesFamily,
                   previous.size == file.stat.size, previous.modified == file.stat.modifiedNs,
                   !(repricing && previous.hasUnpriced) {
                    continue
                }
                plan.hermes.append(PlannedHermesFile(entryKey: key, path: file.path, folder: folder, stat: file.stat,
                                                     previous: previous))
            }
        }
    }

    /// The store key of a Hermes Agent log: its identity, not its path.
    static func hermesEntryKey(_ identity: FileIdentity) -> String {
        "hermes:\(identity.device):\(identity.inode)"
    }

    /// OpenClaw's agent databases in startup order (METRICS 4.14, 8). A database whose files did not change is not
    /// opened; otherwise every window whose highest `seq` or `transcript_updated_at` changed is parsed completely.
    /// Responses are read here and claimed in `run`, in this order, with the shared dedupe set.
    private func planOpenclaw(configuration: MonitorConfiguration, options: Options, zoneChanged: Bool,
                              repricing: Bool, into plan: inout Plan) throws {
        var seen: Set<String> = []
        let paths = configuration.resolvedOpenclawRoots.flatMap(OpenClawHome.databases(in:)).filter { seen.insert($0).inserted }
        let reprices = repricing && entries.values.contains { $0.family == Self.openclawFamily && $0.hasUnpriced }
        for path in OpenClawSource.startupOrder(paths) {
            guard let stat = FileStat.lstat(path), stat.isRegularFile else { continue }
            plan.discovered += 1
            let wal = FileStat.lstat(path + "-wal")
            let identity = [path, "\(stat.identity.device):\(stat.identity.inode)", "\(stat.size):\(stat.modifiedNs)",
                            wal.map { "\($0.size):\($0.modifiedNs)" } ?? "-", "v\(options.analysisVersion)"].joined(separator: "|")
            if !zoneChanged, !reprices, try database.meta(Self.openclawMetaPrefix + path) == identity { continue }
            var planned = PlannedOpenClawDatabase(path: path, identity: identity)
            let source: OpenClawDatabase
            do {
                source = try OpenClawDatabase(path: path)
            } catch .unsupported {
                // No session tables (2026.7 and older): opened again only once its files change.
                plan.openclaw.append(planned)
                continue
            } catch {
                // A busy or unreadable database is tried again on the next run.
                continue
            }
            do {
                try source.read {
                    for window in try source.windows() {
                        let agentId = OpenClawSource.agentId(path, window.sessionId)
                        // A trace row can arrive after the transcript rows it covers.
                        let rows = try (source.maxSeq(session: window.sessionId) ?? 0) &+ source.maxTrajectorySeq(session: window.sessionId)
                        let previous = entries[agentId]
                        if let previous, !zoneChanged, previous.version == options.analysisVersion, previous.size == rows,
                           previous.modified == window.activityMs, !(repricing && previous.hasUnpriced) {
                            continue
                        }
                        // The window's own dedupe set orders its keys; ownership across windows is decided in `run`.
                        var local = Deduper(capacity: .max)
                        var parser = OpenClawParser(agentId: agentId, fileID: 0, window: window)
                        parser.keepCompletionsOnly()
                        var latest: [String: ResponseRecord] = [:]
                        var order: [String] = []
                        var measured: Set<String> = []
                        var completions: [OpenClawCompletion] = []
                        var traces: [OpenClawTrace] = []
                        try source.traces(session: window.sessionId, after: -1) { _, trace in
                            if let trace { traces.append(trace) }
                        }
                        parser.addTraces(traces) { _ in }
                        try source.rows(session: window.sessionId, after: .min, maxLineBytes: FileTailer.defaultMaxLineBytes,
                                        tools: .unhashed) { row in
                            guard let entry = row.entry else { return }
                            parser.consume(entry, tools: row.tools, deduper: &local) { upsert in
                                if latest[upsert.record.key] == nil { order.append(upsert.record.key) }
                                latest[upsert.record.key] = upsert.record
                                if upsert.record.isMeasured, measured.insert(upsert.record.key).inserted {
                                    completions.append(.response(upsert.record.key))
                                }
                            }
                            let calls = parser.takeToolCompletions()
                            guard !calls.isEmpty else { return }
                            let key = OpenClawParser.entryKey(entry)
                            completions += calls.map { .call($0, entryKey: key) }
                        }
                        planned.windows.append(PlannedOpenClawWindow(
                            agentId: agentId, records: order.compactMap { latest[$0] }, keys: order,
                            identity: (rows, window.activityMs), previous: previous, completions: completions))
                    }
                }
            } catch {
                continue
            }
            plan.openclaw.append(planned)
        }
    }

    /// The databases of OpenCode's or ZCode's list that exist, with their identities (METRICS 2.1, 8).
    private func listedDatabases(_ paths: [String], metaPrefix: String, options: Options, zoneChanged: Bool,
                                 reprices: Bool) throws -> [ListedDatabase] {
        var listed: [ListedDatabase] = []
        for (position, path) in paths.enumerated() {
            guard let stat = FileStat.stat(path), stat.isRegularFile else { continue }
            let wal = FileStat.stat(path + "-wal")
            let identity = [path, "\(stat.identity.device):\(stat.identity.inode)", "\(stat.size):\(stat.modifiedNs)",
                            wal.map { "\($0.size):\($0.modifiedNs)" } ?? "-", "v\(options.analysisVersion)"].joined(separator: "|")
            let metaKey = metaPrefix + path
            let stored = try database.meta(metaKey)
            let unchanged = !zoneChanged && !reprices && stored == identity
            listed.append(ListedDatabase(position: position, path: path, stat: stat, metaKey: metaKey, identity: identity,
                                         unchanged: unchanged))
        }
        return listed
    }

    /// ZCode's databases in list order. A changed database is read whole; a session an earlier database of the list
    /// provides is left out (METRICS 2.1). An unchanged database is not opened: its sessions are the stored ones.
    private func planZcode(configuration: MonitorConfiguration, options: Options, zoneChanged: Bool,
                           repricing: Bool, into plan: inout Plan) throws {
        let reprices = repricing && entries.values.contains { $0.family == "zcode" && $0.hasUnpriced }
        let paths = configuration.resolvedZcodeRoots.map(ZcodeDatabase.databasePath(forRoot:))
        var seen: Set<String> = []
        for listed in try listedDatabases(paths, metaPrefix: Self.zcodeMetaPrefix, options: options,
                                          zoneChanged: zoneChanged, reprices: reprices) {
            plan.discovered += 1
            let prefix = listed.path + "#"
            if listed.unchanged {
                seen.formUnion(entries.keys.filter { $0.hasPrefix(prefix) }.map { String($0.dropFirst(prefix.count)) })
                continue
            }
            guard let source = try? ZcodeDatabase(path: listed.path), let batch = try? source.read() else { continue }
            plan.zcodeIdentities[listed.metaKey] = listed.identity
            let wal = FileStat.stat(listed.path + "-wal")
            let grouped = Dictionary(grouping: batch.rows, by: \.sessionId)
            for session in batch.sessions.sorted(by: { $0.id < $1.id }) where seen.insert(session.id).inserted {
                let key = source.agentId(session.id)
                let records = (grouped[session.id] ?? []).compactMap(source.record)
                plan.zcode.append(PlannedZcodeSession(path: key, records: records,
                                                      modified: max(listed.stat.modifiedNs, wal?.modifiedNs ?? 0),
                                                      previous: entries[key],
                                                      fileID: TranscriptSession.zcodeFileID(listed.position)))
            }
        }
    }

    /// OpenCode's databases in list order (METRICS 2.1, 8): changed sessions of changed databases; a session an earlier
    /// database of the list provides is left out. An unchanged database is opened only when a later one changed, to
    /// learn its sessions.
    private func planOpencode(
        configuration: MonitorConfiguration,
        options: Options,
        zoneChanged: Bool,
        repricing: Bool,
        into plan: inout Plan
    ) throws {
        let reprices = repricing && entries.contains { $0.value.family == Self.opencodeFamily && $0.value.hasUnpriced }
        let paths = configuration.resolvedOpencodeRoots.map(OpencodeDatabase.databasePath(forRoot:))
        let listed = try listedDatabases(paths, metaPrefix: Self.opencodeMetaPrefix, options: options,
                                         zoneChanged: zoneChanged, reprices: reprices)
        plan.discovered += listed.count
        let lastChanged = listed.lastIndex { !$0.unchanged }
        var seen: Set<String> = []
        for (index, database) in listed.enumerated() {
            guard let lastChanged, index <= lastChanged else { break }
            // A busy, unreadable or unsupported database is tried again on the next run.
            guard let opencode = try? OpencodeDatabase(path: database.path), let infos = try? opencode.sessions() else { continue }
            let earlier = seen
            seen.formUnion(infos.map(\.id))
            if database.unchanged { continue }
            guard let activity = try? opencode.sessionActivity() else { continue }
            var sessions: [PlannedSession] = []
            for info in infos.sorted(by: { $0.id < $1.id }) where !earlier.contains(info.id) {
                let rows = activity[info.id]
                let modified = max(info.updatedMs, rows?.lastUpdatedMs ?? 0)
                let previous = entries[OpencodeRules.agentId(session: info.id)]
                let count = rows?.rows ?? 0
                if let previous, !zoneChanged, previous.version == options.analysisVersion,
                   previous.size == count, previous.modified == modified, !(repricing && previous.hasUnpriced) {
                    continue
                }
                sessions.append(PlannedSession(info: info, identity: (count, modified), previous: previous))
            }
            plan.opencode.append(PlannedOpencodeDatabase(database: opencode, sessions: sessions, metaKey: database.metaKey,
                                                         identity: database.identity,
                                                         fileID: TranscriptSession.opencodeFileID(database.position)))
        }
    }

    /// Transcript roots of the enabled sources (both Gemini CLI roots, every omp root that is not Pi's, every readable
    /// Antigravity store and Orca's session folder, every Pi root); Codex also contributes its `archived_sessions`
    /// sibling.
    static func roots(_ configuration: MonitorConfiguration) -> [(TranscriptFamily, String)] {
        var roots: [(TranscriptFamily, String)] = []
        for root in configuration.allRoots() where configuration.reads(root.family) {
            if root.readable { roots.append((root.family, root.path)) }
            if root.family == .codex { roots.append((root.family, MonitorConfiguration.codexArchiveRoot(of: root.path))) }
        }
        return roots
    }

    // MARK: - Running

    /// Analyses what changed and stores it. `progress` is called after every file with the work done so far.
    @discardableResult
    func run(
        configuration: MonitorConfiguration,
        options: Options = Options(),
        isCancelled: () -> Bool = { false },
        progress: (Progress) -> Void = { _ in }
    ) throws -> Report {
        let started = DispatchTime.now().uptimeNanoseconds
        let startedMs = options.nowMs ?? Self.clockMs()
        var report = Report()
        defer {
            if !report.cancelled {
                lastCompleteRunStartMs = startedMs
                pruneEstimates(nowMs: startedMs)
            }
        }
        let zone = options.timeZone.identifier
        let storedZone = try database.meta("timeZone")
        let zoneChanged = !entries.isEmpty && storedZone != zone
        let priceVersion = pricing.current.identity
        let storedPriceVersion = try database.meta(Self.priceVersionKey)
        let repricing = !entries.isEmpty && storedPriceVersion != priceVersion
        let plan = try plan(configuration: configuration, options: options, zoneChanged: zoneChanged, repricing: repricing)
        report.filesDiscovered = plan.discovered
        let sessions = plan.opencode.flatMap(\.sessions)
        var state = Progress(filesTotal: plan.files.count + sessions.count + plan.zcode.count + plan.openclawWindows
                                + plan.hermes.count + plan.devin.count + plan.qoder.count + plan.openbitfun.count
                                + plan.minimaxSessions + plan.alma.count,
                             bytesTotal: plan.bytes)
        progress(state)
        func elapsedMs() -> Double { Double(DispatchTime.now().uptimeNanoseconds - started) / 1_000_000 }

        if plan.files.isEmpty && sessions.isEmpty && plan.zcode.isEmpty && plan.openclaw.isEmpty && plan.hermes.isEmpty
            && plan.devin.isEmpty && plan.qoder.isEmpty && plan.openbitfun.isEmpty && plan.minimax.isEmpty
            && plan.alma.isEmpty {
            try finish(plan: plan, zone: zone, priceVersion: priceVersion)
            report.durationMs = elapsedMs()
            return report
        }

        var deduper = Deduper.hashed()
        let replaced = Set(plan.files.compactMap(\.previous?.id) + sessions.compactMap(\.previous?.id) + plan.zcode.compactMap(\.previous?.id)
            + plan.openclaw.flatMap { $0.windows.compactMap(\.previous?.id) } + plan.hermes.compactMap(\.previous?.id)
            + plan.devin.compactMap(\.previous?.id) + plan.qoder.compactMap(\.previous?.id)
            + plan.openbitfun.compactMap(\.previous?.id) + plan.alma.compactMap(\.previous?.id)
            + plan.minimax.flatMap { database in database.sessions.compactMap { entries[database.path + "#" + $0.id]?.id } })
        try database.loadKeys(excluding: replaced, into: &deduper)
        var labeler = DayLabeler(timeZone: options.timeZone)
        var pending: [(path: String, entry: HistoryDatabase.Entry, keys: [UInt64])] = []
        var pendingPerf: [String: [PerfDayRecord]] = [:]
        var pendingEstimates: [String: QuotaEstimateFile] = [:]
        var lastSave = DispatchTime.now().uptimeNanoseconds
        func noteEstimate(_ path: String, _ records: some Sequence<ResponseRecord>, lines: [QuotaCodexLine] = []) {
            let file = QuotaEstimateFile.make(records: records, lines: lines, pricing: pricing, models: estimateModels,
                                              labeler: &labeler, nowMs: startedMs)
            pendingEstimates[path] = file
            estimateFiles[path] = file
            estimateVersions[path] = QuotaEstimateFile.version
        }

        func flush(force: Bool) throws {
            let now = DispatchTime.now().uptimeNanoseconds
            guard !pending.isEmpty, force || Int64(now - lastSave) / 1_000_000 >= options.saveIntervalMs else { return }
            let ids = try database.save(pending, perfRecords: pendingPerf, estimates: pendingEstimates)
            for (path, id) in ids { entries[path]?.id = id }
            try saveBindings()
            pending.removeAll(keepingCapacity: true)
            pendingPerf.removeAll(keepingCapacity: true)
            pendingEstimates.removeAll(keepingCapacity: true)
            lastSave = now
            perfVersion += 1
        }

        if !plan.files.isEmpty {
            let jobs = plan.files.map { OrderedDecoder.Job(path: $0.path, family: $0.family, size: $0.stat.size) }
            let decoder = OrderedDecoder(jobs: jobs)
            decoder.start(workers: options.workers)
            defer {
                decoder.cancel()
                decoder.waitForWorkers()
            }
            for (index, file) in plan.files.enumerated() {
                if isCancelled() {
                    report.cancelled = true
                    break
                }
                guard let output = decoder.next() else { break }
                state.filesDone += 1
                state.bytesDone += file.stat.size
                if output.read.failed {
                    // Unreadable or vanished: keep what was stored, including its key ownership.
                    report.filesUnreadable += 1
                    if let id = file.previous?.id { deduper.insertSettled(try database.keys(ofFile: id)) }
                    progress(state)
                    continue
                }
                // Parsers bridge paths through NSString; drain those per file on this long-running thread.
                let (days, keys, unknown, perf, estimate) = autoreleasepool {
                    () -> ([UsageKey: DayAggregate], [UInt64], Bool, [PerfDayRecord], QuotaEstimateFile?) in
                    var parser = TranscriptParser(
                        family: file.family, agentId: file.path, fileID: FileID(truncatingIfNeeded: index), root: file.root)
                    parser.keepCompletionsOnly()
                    parser.collectCodexQuotaLines()
                    if file.family == .droid { parser.droidUnreadableParent = droidUnreadableParents[file.path] }
                    var latest: [String: ResponseRecord] = [:]
                    var order = PerfCompletionOrder()
                    func take(_ upsert: ResponseUpsert) {
                        latest[upsert.record.key] = upsert.record
                        order.note(upsert.record)
                    }
                    parser.consume(output.lines, tools: output.tools, deduper: &deduper, emit: take,
                                   onToolResult: { order.note($0) })
                    // Factory Droid's history rule: the whole transcript, then one sidecar read (METRICS 4.16).
                    _ = parser.finishReadCycle(emit: take)
                    if file.family == .droid {
                        droidUnreadableParents[file.path] = parser.droidUnreadableParent
                        if parser.droidOwnCountersUnknown { return ([:], deduper.finishFile(), true, [], nil) }
                    }
                    parser.finishHistory(emit: take)
                    let source = parser.state.source
                    let days = DayAggregate.contributions(of: latest.values, source: source, labeler: &labeler, pricing: pricing)
                    // The performance records of the file read whole (METRICS 6.11 *Records*).
                    var recorder = PerfRecorder(timeZone: options.timeZone)
                    order.record(into: &recorder, latest: latest, agentId: file.path, source: source)
                    // The quota estimate's share: the same responses, each with the file's final source.
                    let estimate = QuotaEstimateFile.make(
                        records: latest.values.map { record -> ResponseRecord in
                            var record = record
                            record.source = source
                            return record
                        }, lines: parser.takeCodexQuotaLines(), creator: parser.codexCreator, pricing: pricing,
                        models: estimateModels, labeler: &labeler, nowMs: startedMs)
                    return (days, deduper.finishFile(), false, recorder.rows, estimate)
                }
                if unknown {
                    // A Factory Droid session whose parent sidecar could not be read: not stored, so the next analysis
                    // tries again (METRICS 4.16 Own counters).
                    progress(state)
                    continue
                }
                let stat = file.family == .grokBuild ? file.family.stat(file.path) ?? output.read.stat ?? file.stat
                    : output.read.stat ?? file.stat
                let entry = HistoryDatabase.Entry(
                    id: file.previous?.id,
                    family: file.family.rawValue,
                    size: file.droidIdentity?.size ?? stat.size,
                    modified: file.droidIdentity?.modified ?? stat.modifiedNs,
                    version: options.analysisVersion,
                    days: days
                )
                entries[file.path] = entry
                pending.append((file.path, entry, keys))
                pendingPerf[file.path] = perf
                if let estimate {
                    pendingEstimates[file.path] = estimate
                    estimateFiles[file.path] = estimate
                    estimateVersions[file.path] = QuotaEstimateFile.version
                }
                report.filesAnalyzed += 1
                report.bytesAnalyzed += stat.size
                try flush(force: false)
                progress(state)
            }
        }

        var completeOpencode: Set<String> = []
        for opencode in plan.opencode where !report.cancelled {
            let fileID = opencode.fileID
            var database = opencode.database
            var unreadSessions = 0
            for session in opencode.sessions {
                // An immutable connection is only valid while OpenCode does not write (METRICS 4.5).
                if database.isStale, let reopened = try? OpencodeDatabase(path: database.path) { database = reopened }
                if isCancelled() {
                    report.cancelled = true
                    break
                }
                guard let rows = try? database.rows(session: session.info.id) else {
                    unreadSessions += 1
                    continue
                }
                var records: [ResponseRecord] = []
                for row in rows {
                    guard let record = OpencodeRules.response(for: row, session: session.info),
                          deduper.claim(row.id, for: fileID) != .otherFile else { continue }
                    records.append(record)
                }
                let keys = deduper.finishFile()
                let path = OpencodeRules.agentId(session: session.info.id)
                pendingPerf[path] = Self.perfRecords(responses: records, source: .opencode, timeZone: options.timeZone)
                let entry = HistoryDatabase.Entry(
                    id: session.previous?.id,
                    family: Self.opencodeFamily,
                    size: session.identity.rows,
                    modified: session.identity.modified,
                    version: options.analysisVersion,
                    days: DayAggregate.contributions(of: records, source: .opencode, labeler: &labeler, pricing: pricing)
                )
                entries[path] = entry
                pending.append((path, entry, keys))
                report.sessionsAnalyzed += 1
                state.filesDone += 1
                try flush(force: false)
                progress(state)
            }
            if unreadSessions == 0, !report.cancelled { completeOpencode.insert(opencode.metaKey) }
        }

        if !report.cancelled {
            for session in plan.zcode {
                if isCancelled() { report.cancelled = true; break }
                let records = session.records.filter { deduper.claim($0.key, for: session.fileID) != .otherFile }
                let keys = deduper.finishFile()
                pendingPerf[session.path] = Self.perfRecords(responses: records, source: .zcode, timeZone: options.timeZone)
                noteEstimate(session.path, records)
                let entry = HistoryDatabase.Entry(id: session.previous?.id, family: "zcode", size: Int64(records.count),
                                                  modified: session.modified, version: options.analysisVersion,
                                                  days: DayAggregate.contributions(of: records, source: .zcode, labeler: &labeler, pricing: pricing))
                entries[session.path] = entry
                pending.append((session.path, entry, keys))
                report.sessionsAnalyzed += 1
                state.filesDone += 1
                try flush(force: false)
                progress(state)
            }
        }

        if !report.cancelled {
            // Each window owns its keys like a file (METRICS 3.4, 8); window ids only need to differ from each other.
            var windowID = OpenClawSource.firstFileID
            for database in plan.openclaw {
                for window in database.windows {
                    if isCancelled() { report.cancelled = true; break }
                    let fileID = windowID
                    windowID &+= 1
                    // Before the window claims its keys: the calls of an entry another window owns are not actions
                    // (METRICS 6.10), and neither are that window's responses.
                    var recorder = PerfRecorder(timeZone: options.timeZone)
                    var latest: [String: ResponseRecord] = [:]
                    for record in window.records where !deduper.isOwnedByOtherFile(record.key, for: fileID) {
                        latest[record.key] = record
                    }
                    for completion in window.completions {
                        switch completion {
                        case .response(let key):
                            if let record = latest[key] { recorder.response(record, agentId: window.agentId, source: .openclaw) }
                        case .call(let call, let entryKey):
                            if let entryKey, deduper.isOwnedByOtherFile(entryKey, for: fileID) { continue }
                            recorder.call(call, agentId: window.agentId, source: .openclaw)
                        }
                    }
                    let records = window.records.filter { deduper.claim($0.key, for: fileID) != .otherFile }
                    let keys = deduper.finishFile()
                    let entry = HistoryDatabase.Entry(
                        id: window.previous?.id, family: Self.openclawFamily, size: window.identity.rows,
                        modified: window.identity.modified, version: options.analysisVersion,
                        days: DayAggregate.contributions(of: records, source: .openclaw, labeler: &labeler, pricing: pricing))
                    entries[window.agentId] = entry
                    pending.append((window.agentId, entry, keys))
                    pendingPerf[window.agentId] = recorder.rows
                    report.sessionsAnalyzed += 1
                    state.filesDone += 1
                    try flush(force: false)
                    progress(state)
                }
                if report.cancelled { break }
            }
        }

        if !report.cancelled {
            let zone = configuration.resolvedHermesTimeZone
            for (index, file) in plan.hermes.enumerated() {
                if isCancelled() { report.cancelled = true; break }
                state.filesDone += 1
                state.bytesDone += file.stat.size
                let fileID = HermesSource.firstFileID &+ FileID(truncatingIfNeeded: index)
                guard let (days, size, modified, perf) = analyseHermes(file, fileID: fileID, zone: zone,
                                                                       timeZone: options.timeZone, deduper: &deduper,
                                                                       labeler: &labeler) else {
                    // Unreadable, vanished or renamed meanwhile: keep what was stored, including its key ownership.
                    report.filesUnreadable += 1
                    if let id = file.previous?.id { deduper.insertSettled(try database.keys(ofFile: id)) }
                    progress(state)
                    continue
                }
                let entry = HistoryDatabase.Entry(id: file.previous?.id, family: Self.hermesFamily, size: size,
                                                  modified: modified, version: options.analysisVersion, days: days)
                entries[file.entryKey] = entry
                pending.append((file.entryKey, entry, deduper.finishFile()))
                pendingPerf[file.entryKey] = perf
                report.filesAnalyzed += 1
                report.bytesAnalyzed += size
                try flush(force: false)
                progress(state)
            }
        }

        // Devin and Qoder IDE: one entry per session of a database (METRICS 4.17, 4.18).
        for (source, family, sessions) in [(SourceKind.devin, Self.devinFamily, plan.devin), (.qoder, Self.qoderFamily, plan.qoder)]
        where !report.cancelled {
            for (planned, previous) in sessions {
                if isCancelled() { report.cancelled = true; break }
                let records = planned.records.filter { deduper.claim($0.key, for: planned.fileID) != .otherFile }
                let keys = deduper.finishFile()
                pendingPerf[planned.key] = Self.perfRecords(responses: records, source: source, timeZone: options.timeZone)
                noteEstimate(planned.key, records)
                let entry = HistoryDatabase.Entry(id: previous?.id, family: family, size: planned.size,
                                                  modified: planned.modified, version: options.analysisVersion,
                                                  days: DayAggregate.contributions(of: records, source: source,
                                                                                   labeler: &labeler, pricing: pricing))
                entries[planned.key] = entry
                pending.append((planned.key, entry, keys))
                report.sessionsAnalyzed += 1
                state.filesDone += 1
                try flush(force: false)
                progress(state)
            }
        }

        // MiniMax Code: one entry per session of a database (METRICS 4.24 *History*), databases in list order.
        for planned in plan.minimax where !report.cancelled {
            if isCancelled() { report.cancelled = true; break }
            guard let sessions = minimaxPlanner.read(planned, deduper: &deduper) else {
                // Unreadable meanwhile: keep what was stored, including its key ownership.
                report.filesUnreadable += 1
                for session in planned.sessions {
                    if let id = entries[planned.path + "#" + session.id]?.id { deduper.insertSettled(try database.keys(ofFile: id)) }
                }
                state.filesDone += planned.sessions.count
                progress(state)
                continue
            }
            for session in sessions {
                if isCancelled() { report.cancelled = true; break }
                let previous = entries[session.key]
                var recorder = PerfRecorder(timeZone: options.timeZone)
                var latest: [String: ResponseRecord] = [:]
                for record in session.records where !deduper.isOwnedByOtherFile(record.key, for: planned.fileID) {
                    latest[record.key] = record
                }
                for completion in session.completions {
                    switch completion {
                    case .response(let key):
                        if let record = latest[key] { recorder.response(record, agentId: session.key, source: .minimaxCode) }
                    case .call(let call, let key):
                        if deduper.isOwnedByOtherFile(key, for: planned.fileID) { continue }
                        recorder.call(call, agentId: session.key, source: .minimaxCode)
                    }
                }
                let records = session.records.filter { deduper.claim($0.key, for: planned.fileID) != .otherFile }
                let keys = deduper.finishFile()
                pendingPerf[session.key] = recorder.rows
                noteEstimate(session.key, records)
                let entry = HistoryDatabase.Entry(id: previous?.id, family: Self.minimaxFamily, size: session.size,
                                                  modified: session.modified, version: options.analysisVersion,
                                                  days: DayAggregate.contributions(of: records, source: .minimaxCode,
                                                                                   labeler: &labeler, pricing: pricing))
                entries[session.key] = entry
                pending.append((session.key, entry, keys))
                report.sessionsAnalyzed += 1
                state.filesDone += 1
                try flush(force: false)
                progress(state)
            }
        }

        // OpenBitFun: one entry per ledger date (METRICS 4.21 *History*); an agent counts once per day across dates.
        for (planned, previous) in plan.openbitfun where !report.cancelled {
            if isCancelled() { report.cancelled = true; break }
            let records = planned.records.filter { deduper.claim($0.key, for: planned.fileID) != .otherFile }
            var days = DayAggregate.contributions(of: records, source: .openbitfun, labeler: &labeler, pricing: pricing)
            let agents = Self.newAgents(in: records, marker: "openbitfun-agent-day:", fileID: planned.fileID, deduper: &deduper,
                                        labeler: &labeler)
            for key in days.keys { days[key]?.agents = agents[key.day] ?? 0 }
            let keys = deduper.finishFile()
            pendingPerf[planned.key] = Self.perfRecords(responses: records, source: .openbitfun, timeZone: options.timeZone)
            noteEstimate(planned.key, records)
            let entry = HistoryDatabase.Entry(id: previous?.id, family: Self.openbitfunFamily, size: planned.size,
                                              modified: planned.modified, version: options.analysisVersion, days: days)
            entries[planned.key] = entry
            pending.append((planned.key, entry, keys))
            report.filesAnalyzed += 1
            report.bytesAnalyzed += planned.size
            state.filesDone += 1
            try flush(force: false)
            progress(state)
        }

        // Alma: one entry per UTC date of a database (METRICS 4.25 *History*); an agent counts once per day across dates.
        for (planned, previous) in plan.alma where !report.cancelled {
            if isCancelled() { report.cancelled = true; break }
            let records = planned.records.filter { deduper.claim($0.key, for: planned.fileID) != .otherFile }
            var days = DayAggregate.contributions(of: records, source: .alma, labeler: &labeler, pricing: pricing)
            let agents = Self.newAgents(in: records.filter(AlmaCalls.hasAgent), marker: "alma-agent-day:",
                                        fileID: planned.fileID, deduper: &deduper, labeler: &labeler)
            for key in days.keys { days[key]?.agents = agents[key.day] ?? 0 }
            let keys = deduper.finishFile()
            pendingPerf[planned.key] = Self.perfRecords(responses: records, source: .alma, timeZone: options.timeZone)
            noteEstimate(planned.key, records)
            let entry = HistoryDatabase.Entry(id: previous?.id, family: Self.almaFamily, size: planned.size,
                                              modified: planned.modified, version: options.analysisVersion, days: days)
            entries[planned.key] = entry
            pending.append((planned.key, entry, keys))
            report.sessionsAnalyzed += 1
            state.filesDone += 1
            try flush(force: false)
            progress(state)
        }

        try flush(force: true)
        try saveBindings()
        if !report.cancelled {
            try finish(plan: plan, zone: zone, priceVersion: priceVersion, completeOpencode: completeOpencode)
        }
        report.durationMs = elapsedMs()
        return report
    }

    /// One Hermes Agent log read whole with the live rules. A session's day counts as one agent in the file that first
    /// claims it, so a session spread over rotated files is one agent of the day (METRICS 8). Nil when the file cannot
    /// be read or its path names another file now.
    private func analyseHermes(
        _ file: PlannedHermesFile,
        fileID: FileID,
        zone: TimeZone,
        timeZone: TimeZone,
        deduper: inout Deduper,
        labeler: inout DayLabeler
    ) -> (days: [UsageKey: DayAggregate], size: Int64, modified: Int64, perf: [PerfDayRecord])? {
        var parser = HermesLogSet(folder: file.folder, timeZone: zone, fileID: fileID)
        var tailer = FileTailer(path: file.path, start: .beginning)
        var records: [ResponseRecord] = []
        var latest: [String: ResponseRecord] = [:]
        var order = PerfCompletionOrder()
        let read = autoreleasepool {
            tailer.read(expecting: file.stat.identity) { line in
                parser.consume(line, deduper: &deduper) { upsert in
                    records.append(upsert.record)
                    latest[upsert.record.key] = upsert.record
                    order.note(upsert.record)
                }
            }
        }
        guard !read.failed, !read.otherFile, let stat = read.stat else {
            _ = deduper.finishFile()
            return nil
        }
        var days = DayAggregate.contributions(of: records, source: .hermes, labeler: &labeler, pricing: pricing)
        let agents = Self.newAgents(in: records, marker: "hermes-agent-day:", fileID: fileID, deduper: &deduper,
                                    labeler: &labeler)
        for key in days.keys { days[key]?.agents = agents[key.day] ?? 0 }
        // Each Hermes agent covers its own time (METRICS 6.11 *Online union rule*); the log adds up its agents.
        var recorder = PerfRecorder(timeZone: timeZone)
        order.record(into: &recorder, latest: latest)
        return (days, stat.size, stat.modifiedNs, recorder.rows)
    }

    /// The agents of each day that no other entry has claimed: one spread over several entries (rotated logs, the dates of
    /// a ledger or a database) is one agent of the day (METRICS 8).
    private static func newAgents(in records: [ResponseRecord], marker prefix: String, fileID: FileID,
                                  deduper: inout Deduper, labeler: inout DayLabeler) -> [String: Int] {
        var agents: [String: Int] = [:]
        var claimed: Set<String> = []
        for record in records where DayLabeler.hasDay(record.endMs) {
            let day = labeler.label(forMs: record.endMs)
            let marker = prefix + day + ":" + record.agentId
            guard claimed.insert(marker).inserted else { continue }
            if deduper.claim(marker, for: fileID) == .new { agents[day, default: 0] += 1 }
        }
        return agents
    }

    /// `completeOpencode`: the OpenCode databases whose every planned session was read; nil when the run had nothing to
    /// read, so every planned database is complete.
    private func finish(plan: Plan, zone: String, priceVersion: String, completeOpencode: Set<String>? = nil) throws {
        try database.setMeta("timeZone", zone)
        try database.setMeta(Self.priceVersionKey, priceVersion)
        for opencode in plan.opencode where completeOpencode?.contains(opencode.metaKey) ?? true {
            try database.setMeta(opencode.metaKey, opencode.identity)
        }
        for (key, identity) in plan.zcodeIdentities { try database.setMeta(key, identity) }
        for planned in plan.openclaw { try database.setMeta(Self.openclawMetaPrefix + planned.path, planned.identity) }
    }

    // MARK: - Results

    // MARK: - Performance records (METRICS 6.11)

    /// The records of a source whose agents only have responses, each completing in the order given.
    static func perfRecords(responses: [ResponseRecord], source: SourceKind, timeZone: TimeZone) -> [PerfDayRecord] {
        var recorder = PerfRecorder(timeZone: timeZone)
        for record in responses { recorder.response(record, agentId: record.agentId, source: source) }
        return recorder.rows
    }

    /// The stored records of every file, summed per day, source and model (METRICS 6.11 *Reading*).
    func perfRecords() throws -> [PerfDayRecord] {
        try database.perfRecords()
    }

    /// Daily totals: sums over files, for the given sources, sorted by day then source. Each contribution's
    /// unpriced facts are read on their own and then summed (METRICS 9.10 *Reading*).
    func days(sources: Set<SourceKind>) -> [DailyUsage] {
        var totals: [UsageKey: DayAggregate] = [:]
        var unpriced: [UsageKey: [UnpricedPart]] = [:]
        for entry in entries.values {
            for (key, day) in entry.days where sources.contains(key.source) {
                totals[key, default: DayAggregate()].merge(day)
                let reading = day.unpricedReading
                unpriced[key, default: []].append(UnpricedPart(
                    day: key.day, source: key.source, requests: reading.requests, noCostData: reading.noCostData,
                    derived: reading.derived, facts: reading.facts))
            }
        }
        return totals
            .sorted { lhs, rhs in
                lhs.key.day != rhs.key.day ? lhs.key.day < rhs.key.day : lhs.key.source.rawValue < rhs.key.source.rawValue
            }
            .map {
                let part = UnpricedPart.merged(unpriced[$0.key] ?? []).first
                return $0.value.usage(
                    day: $0.key.day, source: $0.key.source, peak: peaks[$0.key.day],
                    priceVersion: pricing.boundVersion(forDay: $0.key.day),
                    unpriced: UnpricedReading(requests: part?.requests ?? 0, noCostData: part?.noCostData ?? 0,
                                              facts: part?.facts ?? [], derived: part?.derived ?? 0))
            }
    }

    /// The day's stored live peak (all hosts and sources).
    func peak(forDay day: String) -> Double? {
        peaks[day]
    }

    /// Stores a day's live peak (all sources); returns true when it raised the stored value.
    @discardableResult
    func recordPeak(_ peak: Double, day: String) throws -> Bool {
        guard peak > (peaks[day] ?? 0) else { return false }
        try database.recordPeak(peak, day: day)
        peaks[day] = peak
        return true
    }
}
