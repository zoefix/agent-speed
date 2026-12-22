import Foundation

/// Copies the monitor's current local engine state. Remote hosts are left out, and nothing is read from disk.
enum PeerLiveCapture {
    static func frame(session: TranscriptSession, context: SnapshotContext, nowMs: Int64) -> PeerLiveFrame {
        let perf = session.perfAgents()
        let local = perf.agents.filter { $0.host == RemoteHost.localId && !$0.id.hasPrefix("ssh://") }
        let ids = Set(local.map(\.id))
        var parents: [String: String] = [:]
        for (child, parent) in perf.parents where ids.contains(child) && !parent.hasPrefix("ssh://") {
            parents[child] = parent
        }
        let projects = Dictionary(uniqueKeysWithValues: local.map { ($0.id, $0.project) })
        let responses = perf.responses.compactMap { record -> PeerResponse? in
            guard record.host == RemoteHost.localId, !record.agentId.hasPrefix("ssh://") else { return nil }
            return PeerResponse(record: record, project: projects[record.agentId] ?? "")
        }
        var malformed = 0
        var unreadable = 0
        var partial = false
        var unsupported: Set<SourceKind> = []
        for warning in context.warnings {
            switch warning {
            case .partialHistory: partial = true
            case .unreadableFiles(let count): unreadable = count
            case .malformedLines(let count): malformed = count
            case .unsupportedFormat(let source): unsupported.insert(source)
            case .unfinalizedUsage: break
            }
        }
        let sources = SourceKind.allCases.map { kind in
            let info = context.localSources[kind]
            return PeerSourceState(
                source: kind,
                enabled: info?.enabled ?? false,
                available: info?.available ?? false,
                sessions: info?.sessionCount ?? 0,
                unsupported: unsupported.contains(kind),
                configuredModes: info?.configuredModes ?? .empty
            )
        }
        return PeerLiveFrame(
            nowMs: nowMs,
            agents: local.map(peerAgent),
            parents: parents,
            responses: responses,
            sources: sources,
            malformed: malformed,
            unreadable: unreadable,
            partialHistory: partial
        )
    }

    private static func peerAgent(_ agent: EngineAgent) -> PeerAgent {
        PeerAgent(
            id: agent.id,
            host: agent.host,
            source: agent.source,
            project: agent.project,
            cwdPath: agent.cwdPath,
            model: agent.model,
            isSubagent: agent.isSubagent,
            phase: agent.phase,
            inFlightStartMs: agent.inFlightStartMs,
            lastLineMs: agent.lastLineMs,
            modes: agent.modes,
            sessionModes: agent.sessionModes,
            configuredModes: agent.configuredModes,
            actions: agent.actions.suffix(RemoteLimits.actionsPerAgent).map { action in
                PeerToolAction(tool: action.tool, digestHex: action.call.digest.hex, callMs: action.callMs,
                                resultMs: action.resultMs, failed: action.failed, model: action.model, seeded: action.seeded)
            }
        )
    }
}
