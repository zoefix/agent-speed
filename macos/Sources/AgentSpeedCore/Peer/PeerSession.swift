import Foundation

/// Who this Mac says it is in `hello`. The app passes its bundle version; `current` is only a fallback.
public struct PeerIdentity: Equatable, Sendable {
    public var version: String
    public var arch: String

    public init(version: String, arch: String) {
        self.version = version
        self.arch = arch
    }

    /// `arm64` is reported as `aarch64`, the same names the Linux relay uses.
    public static let machineArch: String = {
        #if arch(arm64)
        "aarch64"
        #elseif arch(x86_64)
        "x86_64"
        #else
        "unknown"
        #endif
    }()

    public static var current: PeerIdentity { PeerIdentity(version: "0.0.0", arch: machineArch) }
}

public enum PeerLimits {
    public static let startTimeoutMs: Int64 = 30_000
    public static let inputSilenceMs: Int64 = 150_000
    public static let agentIntervalMs: Int64 = 250
    public static let progressIntervalMs: Int64 = 250
    public static let statusIntervalMs: Int64 = 1_000
    public static let retentionMs: Int64 = 30 * 60_000
    public static let maxToolsPerFrame = 10_000
}

public enum PeerCloseReason: Equatable, Sendable {
    case badStart
    case silence
    case inputClosed
}

/// Bytes to write, plus the latest app config when it changed. Not safe to use from two queues.
public struct PeerTurn: Equatable, Sendable {
    public var lines: [Data]
    public var config: PeerRemoteConfig?
    public var closed: Bool
    public var reason: PeerCloseReason?

    public init(lines: [Data] = [], config: PeerRemoteConfig? = nil, closed: Bool = false, reason: PeerCloseReason? = nil) {
        self.lines = lines
        self.config = config
        self.closed = closed
        self.reason = reason
    }
}

/// One SSH connection's relay side. Call it on one queue. `nowMs` is the wall clock and must not go backwards.
public struct PeerSession {
    public var identity: PeerIdentity

    private var splitter = LineSplitter(maxLineBytes: PeerCommandDecoder.maxInputLineBytes)
    private var started = false
    private var didReady = false
    private var closed = false
    private var reason: PeerCloseReason?
    private var config: PeerRemoteConfig?
    private var watch = false
    private var openedMs: Int64?
    private var lastInputMs: Int64 = 0
    private var readyFrame: PeerLiveFrame?
    private var lastProgress: Double?
    private var lastProgressAt: Int64?
    private var agents: [String: SentAgent] = [:]
    private var sentParents: [String: String]?
    private var sentResponses: [String: PeerResponse] = [:]
    private var seenTools: Set<String> = []
    private var statusText: String?
    private var statusPending = false
    private var lastStatusMs: Int64 = .min
    private var localHistory = PeerLocalHistory.empty
    private var quotaReadings: [PeerQuotaReading] = []
    private var quotaBridge: PeerQuotaBridge?
    private var quotaSent: [SourceKind: String] = [:]
    private var quotaBridgeSent: String?

    private struct SentAgent {
        var sent: String?
        var sentAtMs: Int64 = 0
        var pending: String?
    }

    public init(identity: PeerIdentity = .current) {
        self.identity = identity
    }

    /// `HistoryService.localPeerHistory()`. Remote days are dropped again inside `PeerHistory.lines`.
    public mutating func noteHistory(_ history: PeerLocalHistory) {
        localHistory = history
    }

    /// Encodes whatever snapshots the app already has. Each client selects its own sources.
    public mutating func noteQuota(_ readings: [PeerQuotaReading], bridge: PeerQuotaBridge? = nil) -> PeerTurn {
        quotaReadings = readings
        quotaBridge = bridge
        guard started, !closed else { return PeerTurn() }
        var lines: [Data] = []
        appendQuota(&lines)
        return PeerTurn(lines: lines)
    }

    /// One line from `PeerSocketServer.onLine` (the newline is already removed). Empty lines are ignored.
    public mutating func receiveLine(_ line: Data, nowMs: Int64) -> PeerTurn {
        var data = line
        data.append(0x0A)
        return receive(data, nowMs: nowMs)
    }

    public mutating func receive(_ data: Data, nowMs: Int64) -> PeerTurn {
        if closed { return PeerTurn(closed: true, reason: reason) }
        if openedMs == nil { openedMs = nowMs }
        var rawLines: [Data] = []
        var splitter = splitter
        data.withUnsafeBytes { bytes in
            splitter.consume(bytes) { rawLines.append(Data($0)) }
        }
        self.splitter = splitter
        var lines: [Data] = []
        var configOut: PeerRemoteConfig?
        var seedNow = false
        for raw in rawLines {
            var line = raw
            if line.last == 0x0D { line.removeLast() }
            guard !line.isEmpty else { continue }
            lastInputMs = nowMs
            guard let command = PeerCommandDecoder.decode(line) else { continue }
            switch command {
            case .ping(let id):
                if let clock = PeerOutbound.clock(id: id, nowMs: nowMs) { lines.append(clock) }
            case .start(let start):
                guard !started else { continue }
                started = true
                config = start
                configOut = start
                if let hello = PeerOutbound.hello(version: identity.version, arch: identity.arch, nowMs: nowMs) {
                    lines.append(hello)
                }
                guard start.protocolVersion == RemoteProtocol.version else {
                    return finish(.badStart, "unsupported protocol", lines)
                }
                seedNow = true
            case .today(let today):
                guard started, var config else { continue }
                config.todayStartMs = today
                self.config = config
                configOut = config
            case .prices(let prices):
                guard started, var config else { continue }
                config.pricesJSON = prices
                self.config = config
                configOut = config
            case .zone(let id, let tzif):
                guard started, var config else { continue }
                config.zoneID = id
                config.zoneTZifBase64 = tzif
                self.config = config
                configOut = config
            case .history(let digests):
                guard started else { continue }
                lines.append(contentsOf: historyAnswer(digests))
            case .watch(let on):
                guard started else { continue }
                watch = on
            case .quota(let quota):
                guard started, var config else { continue }
                config.quota = quota
                self.config = config
                appendQuota(&lines)
                configOut = config
            }
        }
        if seedNow {
            if let frame = readyFrame, !frame.seeding {
                apply(frame, nowMs: nowMs, lines: &lines)
            } else if let lastProgress, let line = PeerOutbound.progress(lastProgress) {
                lines.append(line)
                lastProgressAt = nowMs
            }
            appendQuota(&lines)
        }
        return PeerTurn(lines: lines, config: configOut)
    }

    public mutating func note(_ frame: PeerLiveFrame, nowMs: Int64) -> PeerTurn {
        if closed { return PeerTurn(closed: true, reason: reason) }
        if frame.seeding {
            lastProgress = frame.progress
            guard started, !didReady else { return PeerTurn() }
            guard lastProgressAt == nil || nowMs - (lastProgressAt ?? 0) >= PeerLimits.progressIntervalMs else {
                return PeerTurn()
            }
            lastProgressAt = nowMs
            return PeerTurn(lines: PeerOutbound.progress(frame.progress).map { [$0] } ?? [])
        }
        readyFrame = frame
        guard started else { return PeerTurn() }
        var lines: [Data] = []
        apply(frame, nowMs: nowMs, lines: &lines)
        return PeerTurn(lines: lines)
    }

    public mutating func tick(nowMs: Int64) -> PeerTurn {
        if closed { return PeerTurn(closed: true, reason: reason) }
        if openedMs == nil { openedMs = nowMs }
        if !started {
            if nowMs - (openedMs ?? nowMs) >= PeerLimits.startTimeoutMs {
                return finish(.badStart, "no valid start line within 30 seconds", [])
            }
            return PeerTurn()
        }
        if nowMs - lastInputMs >= PeerLimits.inputSilenceMs {
            return finish(.silence, "no line from the app in time", [])
        }
        var lines: [Data] = []
        flushAgents(nowMs: nowMs, force: false, lines: &lines)
        flushStatus(nowMs: nowMs, force: false, lines: &lines)
        return PeerTurn(lines: lines)
    }

    public mutating func inputClosed() -> PeerTurn {
        guard !closed else { return PeerTurn(closed: true, reason: reason) }
        closed = true
        reason = .inputClosed
        return PeerTurn(closed: true, reason: .inputClosed)
    }

    /// History or quota lines produced off the read queue. Anything else, and any line that contains the salt, is dropped.
    public mutating func acceptSupplementLines(_ produced: [Data]) -> PeerTurn {
        guard started, !closed else { return PeerTurn() }
        return PeerTurn(lines: accept(produced))
    }

    // MARK: Snapshot

    private mutating func apply(_ frame: PeerLiveFrame, nowMs: Int64, lines: inout [Data]) {
        let shared = sharedAgents(frame)
        let first = !didReady
        stageAgents(shared, lines: &lines)
        flushAgents(nowMs: nowMs, force: first, lines: &lines)
        stageParents(shared, frame: frame, lines: &lines)
        stageResponses(shared, frame: frame, nowMs: nowMs, lines: &lines)
        if first {
            if let ready = PeerOutbound.ready() { lines.append(ready) }
            didReady = true
            stageStatus(frame, lines: &lines)
            flushStatus(nowMs: nowMs, force: true, lines: &lines)
            observeTools(shared, emit: false, lines: &lines)
        } else {
            observeTools(shared, emit: true, lines: &lines)
            stageStatus(frame, lines: &lines)
            flushStatus(nowMs: nowMs, force: false, lines: &lines)
        }
    }

    private func sharedAgents(_ frame: PeerLiveFrame) -> [PeerAgent] {
        let allowed = config?.sources ?? []
        return frame.agents.filter { agent in
            agent.host == RemoteHost.localId && !agent.id.hasPrefix("ssh://") && allowed.contains(agent.source)
        }
    }

    private mutating func stageAgents(_ shared: [PeerAgent], lines: inout [Data]) {
        var live: Set<String> = []
        for agent in shared {
            guard let data = PeerOutbound.agent(agent), let text = json(data) else { continue }
            live.insert(agent.id)
            var slot = agents[agent.id] ?? SentAgent()
            if slot.sent == text {
                slot.pending = nil
            } else if slot.pending != text {
                slot.pending = text
            }
            agents[agent.id] = slot
        }
        for id in agents.keys where !live.contains(id) {
            if agents[id]?.sent != nil, let line = PeerOutbound.agentRemoved(id: id) { lines.append(line) }
            agents[id] = nil
        }
    }

    private mutating func flushAgents(nowMs: Int64, force: Bool, lines: inout [Data]) {
        for id in agents.keys.sorted() {
            guard var slot = agents[id], let pending = slot.pending else { continue }
            if !force, slot.sent != nil, nowMs - slot.sentAtMs < PeerLimits.agentIntervalMs { continue }
            guard let line = PeerJSON.line(pending) else { continue }
            lines.append(line)
            slot.sent = pending
            slot.sentAtMs = nowMs
            slot.pending = nil
            agents[id] = slot
        }
    }

    private mutating func stageParents(_ shared: [PeerAgent], frame: PeerLiveFrame, lines: inout [Data]) {
        let ids = Set(shared.map(\.id))
        var links: [String: String] = [:]
        for (child, parent) in frame.parents where ids.contains(child) && !parent.hasPrefix("ssh://") {
            links[child] = parent
        }
        guard sentParents != links else { return }
        let last = Dictionary(uniqueKeysWithValues: shared.map { ($0.id, $0.lastLineMs ?? 0) })
        guard let line = PeerOutbound.parents(PeerOutbound.links(from: links, lastLine: last)) else { return }
        sentParents = links
        lines.append(line)
    }

    private mutating func stageResponses(_ shared: [PeerAgent], frame: PeerLiveFrame, nowMs: Int64, lines: inout [Data]) {
        let allowed = config?.sources ?? []
        let today = config?.todayStartMs ?? nowMs
        let keepFrom = min(today, nowMs - PeerLimits.retentionMs)
        let projects = Dictionary(uniqueKeysWithValues: shared.map { ($0.id, $0.project ?? "") })
        let rows = frame.responses.filter { row in
            let record = row.record
            return record.host == RemoteHost.localId && !record.agentId.hasPrefix("ssh://")
                && allowed.contains(record.source) && record.endMs >= keepFrom
        }.sorted { ($0.record.endMs, $0.record.key) < ($1.record.endMs, $1.record.key) }
        for row in rows {
            var row = row
            if row.project.isEmpty { row.project = projects[row.record.agentId] ?? "" }
            if sentResponses[row.record.key] == row { continue }
            let completion = sentResponses[row.record.key] == nil
            guard let line = PeerOutbound.response(row, completion: completion) else { continue }
            sentResponses[row.record.key] = row
            lines.append(line)
        }
    }

    private mutating func observeTools(_ shared: [PeerAgent], emit: Bool, lines: inout [Data]) {
        var emitted = 0
        for agent in shared {
            for action in agent.actions where action.resultMs != nil {
                let key = "\(agent.id)\n\(action.callMs)\n\(action.digestHex)"
                guard seenTools.insert(key).inserted else { continue }
                guard emit, watch, !action.seeded, emitted < PeerLimits.maxToolsPerFrame,
                      let line = PeerOutbound.tool(agentId: agent.id, source: agent.source, action: action) else { continue }
                lines.append(line)
                emitted += 1
            }
        }
    }

    private mutating func stageStatus(_ frame: PeerLiveFrame, lines: inout [Data]) {
        let allowed = config?.sources ?? []
        var rows: [PeerSourceState] = []
        for kind in SourceKind.allCases where allowed.contains(kind) {
            if let state = frame.sources.first(where: { $0.source == kind }), state.enabled {
                rows.append(state)
            } else {
                rows.append(PeerSourceState(source: kind, enabled: false, available: false, sessions: 0, unsupported: false))
            }
        }
        guard let data = PeerOutbound.status(sources: rows, malformed: frame.malformed, unreadable: frame.unreadable,
                                              partialHistory: frame.partialHistory),
              let text = json(data) else { return }
        guard text != statusText else { return }
        statusText = text
        statusPending = true
        _ = lines
    }

    private mutating func flushStatus(nowMs: Int64, force: Bool, lines: inout [Data]) {
        guard didReady, statusPending, force || nowMs - lastStatusMs >= PeerLimits.statusIntervalMs,
              let text = statusText, let line = PeerJSON.line(text) else { return }
        lines.append(line)
        statusPending = false
        lastStatusMs = nowMs
    }

    // MARK: History and quota

    private func historyAnswer(_ digests: [String: String]) -> [Data] {
        let sources = config?.sources ?? []
        return accept(PeerHistory.lines(usage: localHistory.days.filter { sources.contains($0.source) },
                                        perf: localHistory.perf.filter { sources.contains($0.source) },
                                        held: digests, analyzed: localHistory.analyzed))
    }

    private mutating func appendQuota(_ lines: inout [Data]) {
        guard started else { return }
        let requested = config?.quota?.requestedPeerSources ?? []
        let batch = PeerQuota.lines(readings: quotaReadings.filter { requested.contains($0.source) }, previous: quotaSent, bridge: quotaBridge,
                                     previousBridge: quotaBridgeSent)
        quotaSent = batch.sent
        quotaBridgeSent = batch.bridge
        lines.append(contentsOf: accept(batch.lines))
    }

    private func accept(_ produced: [Data]) -> [Data] {
        let salt = config?.quota?.salt
        var out: [Data] = []
        for data in produced {
            var line = data
            while line.last == 0x0A || line.last == 0x0D { line.removeLast() }
            guard !line.isEmpty else { continue }
            if let salt, !salt.isEmpty, String(decoding: line, as: UTF8.self).contains(salt) { continue }
            guard case .message(let message) = RelayLineDecoder(hostId: RemoteHost.localId, quotaSources: RemoteQuotaConfig.allPeerSources).decode(line),
                  Self.supplement(message) else { continue }
            out.append(line + Data([0x0A]))
        }
        return out
    }

    private static func supplement(_ message: RelayMessage) -> Bool {
        switch message {
        case .historyDay, .historyPerf, .historyDone, .historyProgress, .quota, .quotaRemoved, .quotaBridge:
            return true
        case .error(let error):
            return error.code == .historyFailed
        default:
            return false
        }
    }

    private mutating func finish(_ reason: PeerCloseReason, _ detail: String, _ lines: [Data]) -> PeerTurn {
        closed = true
        self.reason = reason
        let code = reason == .silence ? "silence" : "badStart"
        var lines = lines
        if let error = PeerOutbound.error(code: code, detail: detail) { lines.append(error) }
        return PeerTurn(lines: lines, closed: true, reason: reason)
    }

    private func json(_ data: Data) -> String? {
        var copy = data
        if copy.last == 0x0A { copy.removeLast() }
        return String(decoding: copy, as: UTF8.self)
    }
}
