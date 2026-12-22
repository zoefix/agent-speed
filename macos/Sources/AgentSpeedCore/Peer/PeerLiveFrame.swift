import Foundation

/// One tool action as the peer sends it (METRICS 6.10). No tool input or output.
public struct PeerToolAction: Equatable, Sendable {
    public var tool: String
    public var digestHex: String
    public var callMs: Int64
    public var resultMs: Int64?
    public var failed: Bool?
    public var model: String?
    public var seeded: Bool

    public init(tool: String, digestHex: String, callMs: Int64, resultMs: Int64? = nil, failed: Bool? = nil,
                model: String? = nil, seeded: Bool = false) {
        self.tool = tool
        self.digestHex = digestHex
        self.callMs = callMs
        self.resultMs = resultMs
        self.failed = failed
        self.model = model
        self.seeded = seeded
    }
}

/// One local agent, already the engine's result. `host` is `local` for everything this peer may send.
public struct PeerAgent: Equatable, Sendable {
    public var id: String
    public var host: String
    public var source: SourceKind
    public var project: String?
    public var cwdPath: String?
    public var model: String?
    public var isSubagent: Bool
    public var phase: AgentPhase
    public var inFlightStartMs: Int64?
    public var lastLineMs: Int64?
    public var modes: ExecutionModes
    public var sessionModes: ExecutionModes
    public var configuredModes: ExecutionModes
    public var actions: [PeerToolAction]

    public init(id: String, host: String = RemoteHost.localId, source: SourceKind, project: String? = nil,
                cwdPath: String? = nil, model: String? = nil, isSubagent: Bool = false, phase: AgentPhase = .idle,
                inFlightStartMs: Int64? = nil, lastLineMs: Int64? = nil, modes: ExecutionModes = .empty,
                sessionModes: ExecutionModes = .empty, configuredModes: ExecutionModes = .empty,
                actions: [PeerToolAction] = []) {
        self.id = id
        self.host = host
        self.source = source
        self.project = project
        self.cwdPath = cwdPath
        self.model = model
        self.isSubagent = isSubagent
        self.phase = phase
        self.inFlightStartMs = inFlightStartMs
        self.lastLineMs = lastLineMs
        self.modes = modes
        self.sessionModes = sessionModes
        self.configuredModes = configuredModes
        self.actions = actions
    }
}

/// A response the engine already stored, plus the project name the relay would send with it.
public struct PeerResponse: Equatable, Sendable {
    public var record: ResponseRecord
    public var project: String

    public init(record: ResponseRecord, project: String) {
        self.record = record
        self.project = project
    }
}

/// One local source, for the `status` line. Counts are this computer only.
public struct PeerSourceState: Equatable, Sendable {
    public var source: SourceKind
    public var enabled: Bool
    public var available: Bool
    public var sessions: Int
    public var unsupported: Bool
    public var configuredModes: ExecutionModes

    public init(source: SourceKind, enabled: Bool, available: Bool, sessions: Int, unsupported: Bool,
                configuredModes: ExecutionModes = .empty) {
        self.source = source
        self.enabled = enabled
        self.available = available
        self.sessions = sessions
        self.unsupported = unsupported
        self.configuredModes = configuredModes
    }
}

/// A full local snapshot. Seeding frames carry only `progress`; their agent list is not the live set.
public struct PeerLiveFrame: Equatable, Sendable {
    public var nowMs: Int64
    public var seeding: Bool
    public var progress: Double
    public var agents: [PeerAgent]
    public var parents: [String: String]
    public var responses: [PeerResponse]
    public var sources: [PeerSourceState]
    public var malformed: Int
    public var unreadable: Int
    public var partialHistory: Bool

    public init(nowMs: Int64, seeding: Bool = false, progress: Double = 1, agents: [PeerAgent] = [],
                parents: [String: String] = [:], responses: [PeerResponse] = [], sources: [PeerSourceState] = [],
                malformed: Int = 0, unreadable: Int = 0, partialHistory: Bool = false) {
        self.nowMs = nowMs
        self.seeding = seeding
        self.progress = min(1, max(0, progress))
        self.agents = agents
        self.parents = parents
        self.responses = responses
        self.sources = sources
        self.malformed = malformed
        self.unreadable = unreadable
        self.partialHistory = partialHistory
    }

    public static func seeding(nowMs: Int64, progress: Double) -> PeerLiveFrame {
        PeerLiveFrame(nowMs: nowMs, seeding: true, progress: progress)
    }
}
