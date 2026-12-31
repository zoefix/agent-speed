import Foundation

public enum SourceKind: String, CaseIterable, Codable, Sendable, Identifiable {
    case codex
    case claudeCode
    case claudeDesktop
    case deepseek
    case opencode
    case gemini
    /// omp (oh-my-pi).
    case omp
    /// Google Antigravity (CLI, desktop app, IDE).
    case antigravity
    /// Tencent WorkBuddy, China edition (desktop app).
    case workbuddy
    /// WorkBuddy AI, international edition (desktop app).
    case workbuddyAi
    case zcode
    case kimi
    case grokBuild
    /// Pi (Pi Coding Agent), the upstream of omp.
    case pi
    /// OpenClaw, an agent gateway whose runtime grew out of Pi.
    case openclaw
    /// Hermes Agent (Nous Research), read from its `agent.log`.
    case hermes
    /// Factory Droid (CLI `droid` and Factory Desktop): session transcripts with their settings files.
    case droid
    /// Devin CLI (`devin`, Cognition): its session database.
    case devin
    /// Qoder IDE (Alibaba): the chat database of the editor's agent core.
    case qoder
    /// Qoder CLI (`qodercli`): Claude Code's transcript format in its own folder.
    case qoderCli
    /// CodeBuddy Code (`codebuddy`, Tencent): the WorkBuddy format in the standalone CLI's own folder.
    case codebuddyCode
    /// OpenBitFun (desktop app and `openbitfun`): its usage ledger, timed by its session folders.
    case openbitfun
    /// Command Code (`cmd`, Langbase): one transcript per session, from its CLI and its VS Code extension.
    case commandCode
    /// Qianwen Go (千问 Go!): the local agent tasks of the Qianwen desktop app, one thread log per session.
    case qianwenGo
    /// MiniMax Code (`mcode` and the desktop app's local mode): its runtime database, one agent per session.
    case minimaxCode
    /// Alma (the desktop app and its server): its chat database, one agent per thread and per sub-agent run.
    case alma

    public var id: String { rawValue }
}

public enum AgentPhase: String, Codable, Sendable {
    case generating
    case tools
    case idle
}

public enum SpeedMetric: String, CaseIterable, Codable, Sendable {
    case output
    case total
}

public struct TokenTotals: Codable, Equatable, Sendable {
    public var requests: Int
    public var input: Int
    public var cachedInput: Int
    public var cacheWriteInput: Int
    public var output: Int
    public var reasoning: Int

    public var total: Int { input + output }

    public init(
        requests: Int = 0,
        input: Int = 0,
        cachedInput: Int = 0,
        cacheWriteInput: Int = 0,
        output: Int = 0,
        reasoning: Int = 0
    ) {
        self.requests = requests
        self.input = input
        self.cachedInput = cachedInput
        self.cacheWriteInput = cacheWriteInput
        self.output = output
        self.reasoning = reasoning
    }

    public static let zero = TokenTotals()
}

public struct Rate: Equatable, Sendable {
    public var output: Double
    public var total: Double

    public init(output: Double = 0, total: Double = 0) {
        self.output = output
        self.total = total
    }

    public func value(for metric: SpeedMetric) -> Double {
        metric == .output ? output : total
    }

    public static let zero = Rate()
}

public struct HistoryPoint: Equatable, Sendable {
    /// Start of the one-second bucket.
    public var time: Date
    public var measured: Rate
    public var estimated: Rate

    public init(time: Date, measured: Rate, estimated: Rate) {
        self.time = time
        self.measured = measured
        self.estimated = estimated
    }
}

public struct AgentStatus: Identifiable, Equatable, Sendable {
    /// Absolute transcript path.
    public var id: String
    public var source: SourceKind
    public var project: String
    public var model: String?
    /// The agent's own facts (EXECUTION-MODES, Native rules).
    public var modes: ExecutionModes
    /// A session-current fact, held apart from the agent's own facts.
    public var sessionModes: ExecutionModes = .empty
    /// Values only a config file holds.
    public var configuredModes: ExecutionModes = .empty
    public var phase: AgentPhase
    public var isSubagent: Bool
    public var live: Rate
    /// Output tok/s of the agent's recent responses (METRICS 6.2).
    public var recentSpeed: Double?
    public var lastActivity: Date
    /// The parent agent's id when the parent is also in the list (METRICS 6.7).
    public var parentId: String?
    /// The full working directory the transcript names (METRICS 10.6); nil when it names none.
    public var cwdPath: String?
    /// Its own thinking sums and performance score value (METRICS 6.9 *Values*, *Live thinking*): `intelligence.score`
    /// is the agent's value, live or resting by its phase.
    public var intelligence: IntelligenceSums
    /// Its performance score with the facts of the score card (METRICS 6.9 *Facts*); nil when not evaluated.
    public var perf: PerfEvaluation?
    /// What its recent tool calls say (METRICS 6.10).
    public var signals: WorkSignals
    /// `local`, or the remote host the agent runs on (REMOTE 2.2).
    public var host: String
    /// While generating: when its in-flight request started (METRICS 3.3), and whether output came since then (a
    /// response of it ended at or after that time).
    public var inFlightSince: Date?
    public var outputSinceInFlight = false
    /// The newest end of its responses.
    public var lastResponseEnd: Date?
    /// The result time of its newest tool result when that result, read live, failed right after its previous result
    /// failed too (CHARACTERS 5, Behavior, `trouble`); nil otherwise.
    public var repeatFailureAt: Date?

    public init(
        id: String,
        source: SourceKind,
        project: String,
        model: String?,
        phase: AgentPhase,
        isSubagent: Bool,
        live: Rate,
        recentSpeed: Double?,
        lastActivity: Date,
        parentId: String? = nil,
        cwdPath: String? = nil,
        modes: ExecutionModes = .empty,
        intelligence: IntelligenceSums = .zero,
        perf: PerfEvaluation? = nil,
        signals: WorkSignals = .none,
        host: String = RemoteHost.localId
    ) {
        self.id = id
        self.host = host
        self.source = source
        self.project = project
        self.model = model
        self.modes = modes
        self.phase = phase
        self.isSubagent = isSubagent
        self.live = live
        self.recentSpeed = recentSpeed
        self.lastActivity = lastActivity
        self.parentId = parentId
        self.cwdPath = cwdPath
        self.intelligence = intelligence
        self.perf = perf
        self.signals = signals
    }

    /// The current reasoning effort and speed (EXECUTION-MODES, Current values).
    public var current: EffortAndSpeed {
        EffortAndSpeed(facts: modes, session: sessionModes, configured: configuredModes)
    }

    /// Live, resting or none (METRICS 6.9 *Values*).
    public var intelligenceForm: AgentIntelligence { AgentIntelligence(intelligence.score) }

    /// The agent runs on this computer.
    public var isLocal: Bool { host == RemoteHost.localId }
}

public struct SourceStatus: Identifiable, Equatable, Sendable {
    public var id: SourceKind { kind }
    public var kind: SourceKind
    public var configuredModes: ExecutionModes = .empty
    public var enabled: Bool
    public var rootPath: String
    /// The source is detected: its root folder (WorkBuddy: the data folder) exists and is readable (METRICS 2), on this
    /// computer or on a connected remote host (DESIGN 13).
    public var available: Bool
    /// Today's sessions on this computer and on every connected remote host.
    public var sessionCount: Int
    public var live: Rate
    public var today: TokenTotals
    public var activeAgents: Int
    /// The estimated part of `live` (unmeasured responses and in-flight requests, METRICS 6.3), in the same units.
    public var liveEstimated: Rate
    /// The live cost rate (METRICS 9.5).
    public var liveCost: LiveCost
    /// Today's cost (METRICS 9.6).
    public var todayCost: CostTally
    /// Models of today's responses without a known price, most unpriced requests first.
    public var unpricedModels: [String]
    /// Today's unpriced facts (METRICS 9.6, 9.10 *Live*), in the fact order.
    public var unpricedFacts: [UnpricedFact]
    /// The thinking sums and the highest performance score of the source's listed agents (METRICS 6.9).
    public var intelligence: IntelligenceSums

    public init(
        kind: SourceKind,
        enabled: Bool,
        rootPath: String,
        available: Bool,
        sessionCount: Int,
        live: Rate,
        today: TokenTotals,
        activeAgents: Int,
        liveEstimated: Rate = .zero,
        liveCost: LiveCost = .zero,
        todayCost: CostTally = .zero,
        unpricedModels: [String] = [],
        configuredModes: ExecutionModes = .empty,
        intelligence: IntelligenceSums = .zero,
        unpricedFacts: [UnpricedFact] = []
    ) {
        self.kind = kind
        self.enabled = enabled
        self.rootPath = rootPath
        self.available = available
        self.sessionCount = sessionCount
        self.live = live
        self.today = today
        self.activeAgents = activeAgents
        self.liveEstimated = liveEstimated
        self.liveCost = liveCost
        self.todayCost = todayCost
        self.unpricedModels = unpricedModels
        self.unpricedFacts = unpricedFacts
        self.configuredModes = configuredModes
        self.intelligence = intelligence
    }

    /// Listed on the dashboard (DESIGN 4.3): the source produced output tokens today or is generating right now (its
    /// first response may still be in flight).
    public var producedToday: Bool { today.output > 0 || live.output > 0 }
}

public struct ResponseSummary: Equatable, Sendable {
    public var source: SourceKind
    public var project: String
    public var model: String?
    public var outputTokens: Int
    public var totalTokens: Int
    /// Nil when the request start is unknown.
    public var duration: TimeInterval?
    /// Output tok/s, nil when the duration is unknown.
    public var speed: Double?
    public var endedAt: Date
    /// `local`, or the remote host the response was read on.
    public var host: String

    public init(
        source: SourceKind,
        project: String,
        model: String?,
        outputTokens: Int,
        totalTokens: Int,
        duration: TimeInterval?,
        speed: Double?,
        endedAt: Date,
        host: String = RemoteHost.localId
    ) {
        self.host = host
        self.source = source
        self.project = project
        self.model = model
        self.outputTokens = outputTokens
        self.totalTokens = totalTokens
        self.duration = duration
        self.speed = speed
        self.endedAt = endedAt
    }
}

public enum MonitorState: Equatable, Sendable {
    case starting(progress: Double)
    case running
    case noSources
}

public enum MonitorWarning: Equatable, Sendable {
    case partialHistory
    case unreadableFiles(Int)
    case malformedLines(Int)
    /// Claude responses whose final usage was never written (METRICS 3.3); today's output is a lower bound.
    case unfinalizedUsage(Int)
    /// The source's data uses a format this version cannot read (METRICS 4.5, 4.8); it contributes nothing.
    case unsupportedFormat(SourceKind)
}

public struct SpeedSnapshot: Equatable, Sendable {
    public var timestamp: Date
    public var state: MonitorState
    public var live: Rate
    /// Share of `live` (0...1) that is an in-flight estimate.
    public var liveEstimatedShare: Double
    public var peakToday: Rate
    public var peakTodayAt: Date?
    /// Output tok/s over today's valid responses.
    public var averageToday: Double?
    public var today: TokenTotals
    public var sources: [SourceStatus]
    public var agents: [AgentStatus]
    /// Boards' resting rows (DESIGN 2c): up to 5 root agents with a line today of each (host, source) cell without a
    /// listed agent, idle, latest line first, then id.
    public var restingAgents: [AgentStatus] = []
    public var generatingCount: Int
    public var toolsCount: Int
    /// Last 300 one-second buckets, oldest first.
    public var history: [HistoryPoint]
    public var lastResponse: ResponseSummary?
    public var warnings: [MonitorWarning]
    /// Today's measured output peak of every subset requested with `LiveMonitor.setSubsets` (METRICS 6.8): the
    /// maximum 3-bucket trailing average of the members' summed measured buckets, without the observed live part.
    public var subsetPeaks: [SubsetKey: Double]
    /// Local midnight at which this snapshot's "today" starts; `.distantPast` before the monitor reported one.
    public var dayStart: Date
    /// The live cost rate of every source (METRICS 9.5); subscription marks apply in the UI (9.4).
    public var liveCost: LiveCost
    /// Today's cost of every source (METRICS 9.6).
    public var todayCost: CostTally
    /// The thinking sums and the highest performance score of every listed agent (METRICS 6.9).
    public var intelligence: IntelligenceSums
    /// Live reporting's agent counts and cumulative ledger (METRICS 11.2, 11.4).
    public var report: ReportLiveFacts
    /// Monotonic ms (`CLOCK_MONOTONIC`) at which the earliest read that changed the engine since the previous snapshot
    /// began; nil when no read changed anything (METRICS 11.9, Observations).
    public var observedAtMs: Int64?
    /// This computer first, then every configured remote host in settings order (DESIGN 13); empty while no remote
    /// host is configured.
    public var hosts: [HostStatus] = []
    /// The (host, source) cells with something to show, in `hosts` order and then source order; empty while no remote
    /// host is configured. Per source they add up to `sources`.
    public var hostSources: [HostSourceStatus] = []
    /// The newest Codex account limits read from this computer's rollouts (QUOTAS 3); display only.
    public var codexQuota: QuotaSnapshot?

    public init(
        timestamp: Date,
        state: MonitorState,
        live: Rate,
        liveEstimatedShare: Double,
        peakToday: Rate,
        peakTodayAt: Date?,
        averageToday: Double?,
        today: TokenTotals,
        sources: [SourceStatus],
        agents: [AgentStatus],
        generatingCount: Int,
        toolsCount: Int,
        history: [HistoryPoint],
        lastResponse: ResponseSummary?,
        warnings: [MonitorWarning],
        subsetPeaks: [SubsetKey: Double] = [:],
        dayStart: Date = .distantPast,
        liveCost: LiveCost = .zero,
        todayCost: CostTally = .zero,
        intelligence: IntelligenceSums = .zero,
        report: ReportLiveFacts = .empty,
        observedAtMs: Int64? = nil
    ) {
        self.timestamp = timestamp
        self.state = state
        self.live = live
        self.liveEstimatedShare = liveEstimatedShare
        self.peakToday = peakToday
        self.peakTodayAt = peakTodayAt
        self.averageToday = averageToday
        self.today = today
        self.sources = sources
        self.agents = agents
        self.generatingCount = generatingCount
        self.toolsCount = toolsCount
        self.history = history
        self.lastResponse = lastResponse
        self.warnings = warnings
        self.subsetPeaks = subsetPeaks
        self.dayStart = dayStart
        self.liveCost = liveCost
        self.todayCost = todayCost
        self.intelligence = intelligence
        self.report = report
        self.observedAtMs = observedAtMs
    }

    public static let empty = SpeedSnapshot(
        timestamp: .distantPast,
        state: .starting(progress: 0),
        live: .zero,
        liveEstimatedShare: 0,
        peakToday: .zero,
        peakTodayAt: nil,
        averageToday: nil,
        today: .zero,
        sources: [],
        agents: [],
        generatingCount: 0,
        toolsCount: 0,
        history: [],
        lastResponse: nil,
        warnings: [],
        subsetPeaks: [:],
        dayStart: .distantPast
    )
}

public enum SpeedEvent: Equatable, Sendable {
    case responseCompleted(ResponseSummary)
    case newPeak(Double)
}

public struct MonitorConfiguration: Equatable, Sendable {
    public var enabledSources: Set<SourceKind>
    /// Every source's location list (METRICS 2.1); a source without one reads its automatic roots.
    public var locations: SourceLocations
    /// Tests: replaces the automatic roots of a family that are otherwise derived from the environment and the home
    /// folder (omp `sessions` roots, Antigravity store folders and Orca's session folder, WorkBuddy data folders).
    var automaticRoots: [TranscriptFamily: [URL]] = [:]
    /// Tests: the environment and home folder Pi's automatic roots are derived from, instead of the process's own.
    var piHome: PiHome?
    /// Tests: the environment and home folder OpenClaw's state folders are derived from, instead of the process's own.
    var openclawHome: OpenClawHome?
    /// Tests: the home folder Orca's Codex homes are looked for in, instead of the user's. Without it, replaced
    /// automatic Codex roots have none.
    var orcaHome: URL?
    /// Tests: the environment and home folder the Hermes home is derived from, instead of the process's own.
    var hermesHome: HermesHome?
    /// Tests: the zone Hermes's wall-clock times are read in, instead of this computer's (METRICS 4.15).
    var hermesTimeZone: TimeZone?
    /// Tests: Devin's automatic root (its CLI database), instead of the process's own.
    var devinAutomaticRoots: [DevinRoot]?
    /// Tests: Qoder IDE's automatic roots (one database per edition), instead of the process's own.
    var qoderAutomaticRoots: [QoderRoot]?
    /// Tests: OpenBitFun's automatic roots (its ledger and its home), instead of the process's own.
    var openbitfunAutomaticRoots: [OpenBitFunRoot]?
    /// Tests: MiniMax Code's automatic roots (its data folder and profile folders), instead of the process's own.
    var minimaxAutomaticRoots: [MinimaxRoot]?
    /// Tests: Alma's automatic data folders, instead of the process's own.
    var almaAutomaticRoots: [String]?

    /// `locations`, with each named URL as that source's only user location (`[path]`, no automatic entry): the
    /// one-folder form tests and the probe use.
    public init(
        enabledSources: Set<SourceKind> = Set(SourceKind.allCases),
        locations: SourceLocations = SourceLocations(),
        codexRoot: URL? = nil,
        claudeRoot: URL? = nil,
        dshRoot: URL? = nil,
        opencodeRoot: URL? = nil,
        geminiRoot: URL? = nil,
        ompRoot: URL? = nil,
        antigravityRoot: URL? = nil,
        workbuddyRoot: URL? = nil,
        workbuddyAiRoot: URL? = nil,
        zcodeRoot: URL? = nil,
        kimiRoot: URL? = nil,
        grokBuildRoot: URL? = nil,
        piRoot: URL? = nil,
        openclawRoot: URL? = nil,
        hermesRoot: URL? = nil,
        droidRoot: URL? = nil,
        devinRoot: URL? = nil,
        qoderRoot: URL? = nil,
        qoderCliRoot: URL? = nil,
        codebuddyCodeRoot: URL? = nil,
        openbitfunRoot: URL? = nil,
        commandCodeRoot: URL? = nil,
        qianwenGoRoot: URL? = nil,
        minimaxCodeRoot: URL? = nil,
        almaRoot: URL? = nil
    ) {
        self.enabledSources = enabledSources
        self.locations = locations
        let single: [(TranscriptFolder, URL?)] = [
            (.codex, codexRoot), (.claude, claudeRoot), (.dsh, dshRoot), (.opencode, opencodeRoot), (.gemini, geminiRoot),
            (.omp, ompRoot), (.antigravity, antigravityRoot), (.workbuddy, workbuddyRoot), (.workbuddyAi, workbuddyAiRoot),
            (.zcode, zcodeRoot), (.kimi, kimiRoot), (.grokBuild, grokBuildRoot), (.pi, piRoot), (.openclaw, openclawRoot),
            (.hermes, hermesRoot), (.droid, droidRoot), (.devin, devinRoot), (.qoder, qoderRoot), (.qoderCli, qoderCliRoot),
            (.codebuddyCode, codebuddyCodeRoot), (.openbitfun, openbitfunRoot), (.commandCode, commandCodeRoot),
            (.qianwenGo, qianwenGoRoot), (.minimaxCode, minimaxCodeRoot), (.alma, almaRoot),
        ]
        for case let (folder, url?) in single { self.locations[folder] = [.path(url.path)] }
    }

    /// Replaces a source's list with one user location (tests, the probe).
    public mutating func setLocation(_ url: URL, for folder: TranscriptFolder) {
        locations[folder] = [.path(url.path)]
    }
}
