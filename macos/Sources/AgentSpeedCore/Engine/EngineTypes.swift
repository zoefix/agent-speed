import Foundation

/// The engine's view of one agent (one transcript file).
struct EngineAgent: Equatable, Sendable {
    var id: String
    /// `local`, or the remote host the agent runs on (REMOTE 2.2).
    var host = RemoteHost.localId
    var source: SourceKind
    var project: String
    /// The transcript's full working directory (METRICS 10.6); nil when it names none.
    var cwdPath: String?
    var model: String?
    var modes: ExecutionModes = .empty
    /// A session-current fact and configured values (EXECUTION-MODES, Current values).
    var sessionModes: ExecutionModes = .empty
    var configuredModes: ExecutionModes = .empty
    var isSubagent: Bool
    var phase: AgentPhase
    var inFlightStartMs: Int64?
    var lastLineMs: Int64?
    /// Resolved parent agent (METRICS 6.7), which may be outside the list.
    var parentId: String?
    /// Its stored tool calls (METRICS 6.10), oldest first.
    var actions: [ToolAction] = []

    init(
        id: String,
        source: SourceKind,
        project: String,
        model: String? = nil,
        isSubagent: Bool = false,
        phase: AgentPhase = .idle,
        inFlightStartMs: Int64? = nil,
        lastLineMs: Int64? = nil,
        parentId: String? = nil,
        cwdPath: String? = nil,
        modes: ExecutionModes = .empty
    ) {
        self.id = id
        self.source = source
        self.project = project
        self.cwdPath = cwdPath
        self.model = model
        self.modes = modes
        self.isSubagent = isSubagent
        self.phase = phase
        self.inFlightStartMs = inFlightStartMs
        self.lastLineMs = lastLineMs
        self.parentId = parentId
    }

    init(id: String, state: AgentState, parentId: String? = nil) {
        self.init(
            id: id,
            source: state.source,
            project: state.project ?? Self.fallbackProject(for: id),
            model: state.model,
            isSubagent: state.isSubagent,
            phase: state.phase,
            inFlightStartMs: state.inFlightStartMs,
            lastLineMs: state.lastLineMs,
            parentId: parentId,
            cwdPath: state.cwdPath,
            modes: state.modes
        )
        sessionModes = state.sessionModes
        configuredModes = state.configuredModes
        actions = state.actions.actions
    }

    /// Project name from the transcript location when the transcript never named a working directory. Gemini CLI
    /// sessions (`<project>/chats/[<dir>/]<file>`) use the project folder, Antigravity conversations without a
    /// workspace (`<store>/conversations/<id>.db`) their store, OpenClaw windows (`<…>/<agentId>/agent/
    /// openclaw-agent.sqlite#<session>`) their OpenClaw agent.
    static func fallbackProject(for path: String) -> String {
        if let database = OpenClawSource.databasePath(ofAgent: path) {
            let folder = (database as NSString).deletingLastPathComponent
            let name = (folder as NSString).lastPathComponent
            let agent = name == "agent" ? ((folder as NSString).deletingLastPathComponent as NSString).lastPathComponent : name
            if !agent.isEmpty { return agent }
        }
        if let project = GeminiProjects.projectDirectory(ofSessionAt: path) {
            let name = (project as NSString).lastPathComponent
            if !name.isEmpty { return name }
        }
        let parent = (path as NSString).deletingLastPathComponent
        if TranscriptNames.isConversationDatabase((path as NSString).lastPathComponent),
           (parent as NSString).lastPathComponent == "conversations" {
            let storePath = (parent as NSString).deletingLastPathComponent
            let store = (storePath as NSString).lastPathComponent
            if !store.isEmpty {
                let storeParent = (storePath as NSString).deletingLastPathComponent
                let storeParentName = (storeParent as NSString).lastPathComponent.lowercased()
                if storeParentName == "agy-sessions" { return "orca" }
                if storeParentName == "sessions",
                   (((storeParent as NSString).deletingLastPathComponent as NSString).lastPathComponent.lowercased() == ".gemini") {
                    return "orca"
                }
                return store
            }
        }
        let name = (parent as NSString).lastPathComponent
        return name.isEmpty ? (path as NSString).lastPathComponent : name
    }
}

/// One row of the agents list (METRICS 6.7).
struct EngineAgentStatus: Equatable, Sendable {
    var agent: EngineAgent
    /// Phase after the 300-second staleness rule.
    var phase: AgentPhase
    var live: Rate
    var recentSpeed: Double?
    /// The parent's id when the parent is listed too; nil for a root.
    var parentId: String?
    /// Its own thinking sums and performance score value (METRICS 6.9 *Values*, *Live thinking*).
    var intelligence: IntelligenceSums = .zero
    /// Its performance score with the facts of the score card (METRICS 6.9 *Facts*).
    var perf: PerfEvaluation?
    var signals: WorkSignals = .none
    /// The facts a character reacts to (CHARACTERS 5, Behavior): output since the in-flight request started, the
    /// newest end of its responses, and a live tool result that failed right after a failed one.
    var outputSinceInFlight = false
    var lastEndMs: Int64?
    var repeatFailureMs: Int64?
}

/// Everything the engine computes for one instant.
struct EngineOutput: Sendable {
    var nowMs: Int64
    var live: Rate
    var liveEstimatedShare: Double
    var sourceLive: [SourceKind: Rate]
    /// The estimated part of `sourceLive`.
    var sourceLiveEstimated: [SourceKind: Rate]
    /// The live cost rate (METRICS 9.5), in total and per source.
    var liveCost: LiveCost = .zero
    var sourceLiveCost: [SourceKind: LiveCost] = [:]
    /// The thinking sums and the highest performance score of the listed agents (METRICS 6.9), in total and per source.
    var intelligence: IntelligenceSums = .zero
    var sourceIntelligence: [SourceKind: IntelligenceSums] = [:]
    var agents: [EngineAgentStatus]
    var history: [HistoryPoint]
    var today: TokenTotals
    var todayBySource: [SourceKind: TokenTotals]
    var averageToday: Double?
    /// Today's responses whose final usage was never written.
    var unfinalizedToday: Int
    /// Today's cost (METRICS 9.6): in total, per source and per source and model.
    var todayCost: CostTally = .zero
    var todayCostBySource: [SourceKind: CostTally] = [:]
    var todayCostByModel: [SourceKind: [String: CostTally]] = [:]
    /// Today's unpriced facts per source (METRICS 9.6, 9.10 *Live*), in the fact order.
    var todayUnpricedFacts: [SourceKind: [UnpricedFact]] = [:]
    var peakToday: Rate
    var peakTodayAtMs: Int64?
    /// Today's measured output peak of every requested subset (METRICS 6.8).
    var subsetPeaks: [SubsetKey: Double]
    /// Live values and today's totals per (host, source) cell; empty unless the engine tracks cells (DESIGN 13).
    var cells: [HostSource: EngineCell] = [:]
    /// The local midnight the output's "today" starts at.
    var todayStartMs: Int64
    var lastResponse: ResponseSummary?
    var events: [SpeedEvent]
    /// Live reporting's view of this instant (METRICS 11.2, 11.4).
    var report: ReportLiveFacts = .empty
}
