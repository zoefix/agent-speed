import Foundation

/// Facts about the roots and files that the engine does not know.
struct SnapshotContext: Sendable {
    struct SourceInfo: Sendable {
        var enabled: Bool
        var rootPath: String
        var available: Bool
        var sessionCount: Int
        var configuredModes: ExecutionModes = .empty
    }

    /// Over every host: a source is available when it is on this computer or on a connected host (DESIGN 13).
    var sources: [SourceKind: SourceInfo]
    /// This computer's part of `sources`.
    var localSources: [SourceKind: SourceInfo]
    var warnings: [MonitorWarning]
    var todayStartMs: Int64
    var remote = RemoteIngest()
    /// Display only: never reported, sent to the local network or to remote hosts (QUOTAS 1).
    var codexQuota: QuotaSnapshot?

    init(sources: [SourceKind: SourceInfo], warnings: [MonitorWarning] = [], todayStartMs: Int64) {
        self.sources = sources
        localSources = sources
        self.warnings = warnings
        self.todayStartMs = todayStartMs
    }

    init(session: TranscriptSession, todayStartMs: Int64) {
        let counts = session.sessionCounts(todayStartMs: todayStartMs)
        var sources: [SourceKind: SourceInfo] = [:]
        for kind in SourceKind.allCases {
            let enabled = session.enabledSources.contains(kind)
            if let family = TranscriptFamily(kind) {
                let root = session.root(for: family)
                sources[kind] = SourceInfo(enabled: enabled, rootPath: root.path, available: root.detected, sessionCount: counts[kind] ?? 0)
            } else if kind == .opencode {
                let location = session.opencodeLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind == .zcode {
                let location = session.zcodeLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind == .openclaw {
                let location = session.openclawLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind == .devin {
                let location = session.devinLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind == .qoder {
                let location = session.qoderLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind == .openbitfun {
                let location = session.openbitfunLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind == .minimaxCode {
                let location = session.minimaxLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else if kind.transcriptFolder == .alma {
                let location = session.alma?.location
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location?.path ?? "", available: location?.available ?? false,
                                           sessionCount: counts[kind] ?? 0)
            } else if kind == .hermes {
                let location = session.hermesLocation
                sources[kind] = SourceInfo(enabled: enabled, rootPath: location.path, available: location.available, sessionCount: counts[kind] ?? 0)
            } else {
                sources[kind] = SourceInfo(enabled: enabled, rootPath: "", available: false, sessionCount: 0)
            }
            sources[kind]?.configuredModes = session.configuredModes(of: kind)
        }
        localSources = sources
        remote = session.remote
        codexQuota = session.codexQuota
        for host in remote.hosts where remote.isConnected(host.id) {
            for state in remote.reports[host.id]?.sources ?? [] where sources[state.source]?.enabled == true {
                if state.available { sources[state.source]?.available = true }
                sources[state.source]?.sessionCount += state.sessions
            }
        }
        self.sources = sources
        var warnings: [MonitorWarning] = []
        if session.partialHistory { warnings.append(.partialHistory) }
        for source in session.unsupportedSources { warnings.append(.unsupportedFormat(source)) }
        if session.unreadableFileCount > 0 { warnings.append(.unreadableFiles(session.unreadableFileCount)) }
        let malformed = session.malformedLines
        if malformed > 0 { warnings.append(.malformedLines(malformed)) }
        self.warnings = warnings
        self.todayStartMs = todayStartMs
    }

    /// Warnings that depend on the engine's view of today.
    func warnings(for output: EngineOutput) -> [MonitorWarning] {
        output.unfinalizedToday > 0 ? warnings + [.unfinalizedUsage(output.unfinalizedToday)] : warnings
    }
}

/// Maps engine output onto the public `SpeedSnapshot`.
enum SnapshotBuilder {
    private static func agentStatus(from row: EngineAgentStatus) -> AgentStatus {
        var agent = AgentStatus(
            id: row.agent.id,
            source: row.agent.source,
            project: row.agent.project,
            model: row.agent.model,
            phase: row.phase,
            isSubagent: row.agent.isSubagent,
            live: row.live,
            recentSpeed: row.recentSpeed,
            lastActivity: date(row.agent.lastLineMs ?? 0),
            parentId: row.parentId,
            cwdPath: row.agent.cwdPath,
            modes: row.agent.modes,
            intelligence: row.intelligence,
            perf: row.perf,
            signals: row.signals,
            host: row.agent.host
        )
        agent.sessionModes = row.agent.sessionModes
        agent.configuredModes = row.agent.configuredModes
        agent.inFlightSince = row.phase == .generating ? row.agent.inFlightStartMs.map(date) : nil
        agent.outputSinceInFlight = row.outputSinceInFlight
        agent.lastResponseEnd = row.lastEndMs.map(date)
        agent.repeatFailureAt = row.repeatFailureMs.map(date)
        return agent
    }

    static func running(_ output: EngineOutput, context: SnapshotContext) -> SpeedSnapshot {
        let agents = output.agents.map(agentStatus(from:))
        let restingAgents = output.restingAgents.map(agentStatus(from:))
        let sources = SourceKind.allCases.map { kind in
            let info = context.sources[kind]
            return SourceStatus(
                kind: kind,
                enabled: info?.enabled ?? false,
                rootPath: info?.rootPath ?? "",
                available: info?.available ?? false,
                sessionCount: info?.sessionCount ?? 0,
                live: output.sourceLive[kind] ?? .zero,
                today: output.todayBySource[kind] ?? TokenTotals(),
                activeAgents: agents.filter { $0.source == kind && $0.phase == .generating }.count,
                liveEstimated: output.sourceLiveEstimated[kind] ?? .zero,
                liveCost: output.sourceLiveCost[kind] ?? .zero,
                todayCost: output.todayCostBySource[kind] ?? .zero,
                unpricedModels: unpricedModels(output.todayCostByModel[kind]),
                configuredModes: info?.configuredModes ?? .empty,
                intelligence: output.sourceIntelligence[kind] ?? .zero,
                unpricedFacts: output.todayUnpricedFacts[kind] ?? []
            )
        }
        var snapshot = SpeedSnapshot(
            timestamp: date(output.nowMs),
            state: .running,
            live: output.live,
            liveEstimatedShare: output.liveEstimatedShare,
            peakToday: output.peakToday,
            peakTodayAt: output.peakTodayAtMs.map(date),
            averageToday: output.averageToday,
            today: output.today,
            sources: sources,
            agents: agents,
            generatingCount: agents.filter { $0.phase == .generating }.count,
            toolsCount: agents.filter { $0.phase == .tools }.count,
            history: output.history,
            lastResponse: output.lastResponse,
            warnings: context.warnings(for: output),
            subsetPeaks: output.subsetPeaks,
            dayStart: date(output.todayStartMs),
            liveCost: output.liveCost,
            todayCost: output.todayCost,
            intelligence: output.intelligence,
            report: output.report
        )
        if !context.remote.hosts.isEmpty {
            (snapshot.hosts, snapshot.hostSources) = hosts(output, context: context)
        }
        snapshot.restingAgents = restingAgents
        snapshot.codexQuota = context.codexQuota
        return snapshot
    }

    /// Models with unpriced responses, most first, then by name.
    static func unpricedModels(_ models: [String: CostTally]?) -> [String] {
        (models ?? [:])
            .filter { $0.value.unpricedRequests > 0 && !$0.key.isEmpty }
            .sorted { $0.value.unpricedRequests != $1.value.unpricedRequests ? $0.value.unpricedRequests > $1.value.unpricedRequests : $0.key < $1.key }
            .map(\.key)
    }

    /// A snapshot without data, for `.starting` and `.noSources`.
    static func placeholder(state: MonitorState, context: SnapshotContext, now: Date) -> SpeedSnapshot {
        var snapshot = SpeedSnapshot.empty
        snapshot.timestamp = now
        snapshot.state = state
        snapshot.sources = SourceKind.allCases.map { kind in
            let info = context.sources[kind]
            return SourceStatus(
                kind: kind,
                enabled: info?.enabled ?? false,
                rootPath: info?.rootPath ?? "",
                available: info?.available ?? false,
                sessionCount: 0,
                live: .zero,
                today: TokenTotals(),
                activeAgents: 0,
                configuredModes: info?.configuredModes ?? .empty
            )
        }
        snapshot.warnings = context.warnings
        snapshot.dayStart = date(context.todayStartMs)
        snapshot.codexQuota = context.codexQuota
        return snapshot
    }

    private static func date(_ ms: Int64) -> Date {
        Date(timeIntervalSince1970: TimeInterval(ms) / 1000)
    }
}
