import Foundation

/// Per-file state machine of a PI-Desktop transcript (METRICS 4.13 *PI-Desktop*).
struct PiDesktopParser: Sendable {
    /// The project of a session without one.
    static let noProject = "pi-desktop"
    private static let keyPrefix = "pi-desktop:"

    let agentId: String
    let fileID: FileID
    private(set) var state = AgentState(source: .pi)

    private var headerSeen = false
    private var headerMs: Int64?
    private var lanes = PiDesktopLanes()

    /// Takes over from the Pi parser of a file whose first line is PI-Desktop's header.
    init(replacing parser: PiParser) {
        agentId = parser.agentId
        fileID = parser.fileID
        state.project = Self.noProject
        state.actions = parser.state.actions
    }

    mutating func noteMalformedLine() {
        state.malformedLines += 1
    }

    mutating func takeToolCompletions() -> [ToolCompletion] {
        state.actions.takeCompletions()
    }

    mutating func setSeeding(_ seeding: Bool) {
        state.actions.marksSeeded = seeding
    }

    mutating func keepCompletionsOnly() {
        state.actions.storesActions = false
    }

    mutating func consume(
        _ extraction: LineExtraction<PiDesktopLine>,
        tools: [ToolEvent] = [],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        switch extraction {
        case .blank, .line(.ignored):
            return
        case .malformed:
            state.malformedLines += 1
        case .line(.header(let createdMs)):
            guard !headerSeen else { return }
            headerSeen = true
            headerMs = createdMs
            if let createdMs { state.noteLine(at: createdMs) }
        case .line(.row(let row)):
            if let headerMs, row.createdMs < headerMs - OmpParser.copiedHistoryMs { return }
            consume(row, tools: tools, deduper: &deduper, emit: emit)
        }
    }

    private mutating func consume(_ row: PiDesktopRow, tools: [ToolEvent], deduper: inout Deduper, emit: (ResponseUpsert) -> Void) {
        state.noteLine(at: row.createdMs)
        switch row.content {
        case .user:
            guard !row.isNested else { return }
            if row.taskId == nil { lanes.endSubagents() }
            lanes.set(row.taskId, .generating, since: row.createdMs)
        case .assistant(let assistant):
            consume(assistant, of: row, deduper: &deduper, emit: emit)
        case .tool(let tool):
            consume(tool, of: row, events: tools, deduper: &deduper, emit: emit)
        case .compaction(let usage, let modelId):
            if let usage { side(usage, key: row.id, at: row.createdMs, model: modelId, deduper: &deduper, emit: emit) }
            return
        case .other:
            return
        }
        lanes.apply(to: &state)
    }

    private mutating func consume(
        _ assistant: PiDesktopAssistant,
        of row: PiDesktopRow,
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        if assistant.isStreaming {
            if !row.isNested { lanes.set(row.taskId, .generating, since: row.createdMs) }
            return
        }
        // The row was created when its stream opened: the stream's length ends it, the request's own length starts it.
        // A rollup has one time for all its calls, which then get none.
        let single = assistant.calls.count == 1 ? assistant.calls[0] : nil
        let durationMs = single?.durationMs ?? assistant.responseDurationMs
        let endMs = Self.later(row.createdMs, by: [durationMs, assistant.streamDurationMs].compactMap { $0 }.min() ?? 0)
        let startMs = durationMs.map { Self.earlier(endMs, by: $0) }
        var firstMs: Int64?
        if let startMs, let measured = single?.durationMs, let token = single?.firstTokenMs, token <= measured {
            firstMs = startMs + token
        }
        state.noteLine(at: endMs)

        var isOwned = assistant.calls.isEmpty
        for call in assistant.calls {
            let key = call.operationId ?? row.id
            guard !deduper.isOwnedByOtherFile(Self.keyPrefix + key, for: fileID) else { continue }
            isOwned = true
            guard call.usage.hasUsage else { continue }
            let isTimed = single != nil && assistant.stop(of: call) != .failed
            let model = call.modelId ?? assistant.modelId
            record(key: key, startMs: isTimed ? startMs : nil, endMs: endMs, firstMs: isTimed ? firstMs : nil,
                   usage: call.usage, model: model, deduper: &deduper, emit: emit)
            if row.taskId == nil, let model { state.model = model }
        }
        guard isOwned, !row.isNested else { return }
        if assistant.stop(of: assistant.calls.last) == .toolUse {
            lanes.set(row.taskId, .tools, since: endMs)
        } else {
            lanes.end(row.taskId, at: endMs)
        }
    }

    private mutating func consume(
        _ tool: PiDesktopTool,
        of row: PiDesktopRow,
        events: [ToolEvent],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        let endMs = tool.completedMs ?? Self.later(row.createdMs, by: tool.durationMs ?? 0)
        state.noteLine(at: endMs)
        for call in tool.operations {
            guard let id = call.operationId else { continue }
            side(call.usage, key: id, at: endMs, model: call.modelId, deduper: &deduper, emit: emit)
        }
        guard !row.isNested else { return }
        if row.taskId == nil, let subagent = tool.subagent {
            if subagent.isRunning {
                lanes.set(subagent.callId, .generating, since: endMs)
            } else {
                lanes.settle(subagent.callId, at: endMs)
            }
        }
        lanes.set(row.taskId, .generating, since: endMs)
        // The row is written when the tool has ended: a call and its result in one.
        guard row.taskId == nil, tool.isCall else { return }
        state.actions.recordCalls(events, at: row.createdMs, model: state.model)
        state.actions.recordResults(events, at: endMs)
    }

    /// Side usage: no time, and never the agent's model.
    private func side(
        _ usage: PiUsage,
        key: String,
        at timestamp: Int64,
        model: String?,
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        guard usage.hasUsage, !deduper.isOwnedByOtherFile(Self.keyPrefix + key, for: fileID) else { return }
        record(key: key, startMs: nil, endMs: timestamp, firstMs: nil, usage: usage, model: model, deduper: &deduper, emit: emit)
    }

    private func record(
        key: String,
        startMs: Int64?,
        endMs: Int64,
        firstMs: Int64?,
        usage: PiUsage,
        model: String?,
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        let key = Self.keyPrefix + key
        let claim = deduper.claim(key, for: fileID)
        let record = ResponseRecord(key: key, source: .pi, agentId: agentId, model: model, startMs: startMs, endMs: endMs,
                                    usage: usage.tokens, firstMs: firstMs)
        // A transcript is replaced whenever an earlier row changes: its rows read again are updates (METRICS 4.4).
        emit(ResponseUpsert(record: record, isCompletion: claim == .new))
    }

    private static func later(_ timestamp: Int64, by duration: Int64) -> Int64 {
        let (sum, overflow) = timestamp.addingReportingOverflow(duration)
        return overflow ? .max : sum
    }

    private static func earlier(_ timestamp: Int64, by duration: Int64) -> Int64 {
        let (difference, overflow) = timestamp.subtractingReportingOverflow(duration)
        return overflow ? .min : difference
    }
}

extension PiDesktopAssistant {
    /// The call's own stop reason, else the row's status when it failed; nil: unknown.
    func stop(of call: PiDesktopCall?) -> PiDesktopStop? {
        call?.stop ?? (hasFailed ? .failed : nil)
    }
}

/// The work of a session and of its sub-agents, which share one transcript and are one agent (METRICS 4.13 *Work
/// state*). A lane is `generating` or `tools` since a time, or ended.
struct PiDesktopLanes: Equatable, Sendable {
    private struct Lane: Equatable, Sendable {
        var phase: AgentPhase
        var sinceMs: Int64
    }

    private var own: Lane?
    /// By the `Task` call that started the sub-agent.
    private var subagents: [String: Lane] = [:]
    /// Hashes of the `Task` calls whose sub-agent has ended for good.
    private var settled: Set<UInt64> = []
    private var endedMs: Int64?

    /// `lane`: a `Task` call; nil for the session's own.
    mutating func set(_ lane: String?, _ phase: AgentPhase, since timestamp: Int64) {
        guard let lane else {
            own = Lane(phase: phase, sinceMs: timestamp)
            return
        }
        if !isSettled(lane) { subagents[lane] = Lane(phase: phase, sinceMs: timestamp) }
    }

    mutating func end(_ lane: String?, at timestamp: Int64) {
        if let lane {
            guard !isSettled(lane) else { return }
            subagents[lane] = nil
        } else {
            own = nil
        }
        endedMs = max(endedMs ?? timestamp, timestamp)
    }

    /// Later rows of that sub-agent change nothing: a rewritten `Task` row stands before them.
    mutating func settle(_ lane: String, at timestamp: Int64) {
        end(lane, at: timestamp)
        settled.insert(KeyHash.fnv1a(lane))
    }

    mutating func endSubagents() {
        subagents.removeAll()
    }

    private func isSettled(_ lane: String) -> Bool {
        !settled.isEmpty && settled.contains(KeyHash.fnv1a(lane))
    }

    /// `generating` when a lane is, else `tools` when a lane is, since the latest start of those; else `idle` since the
    /// latest end.
    func apply(to state: inout AgentState) {
        let generating = latestStart(of: .generating)
        let tools = generating == nil ? latestStart(of: .tools) : nil
        state.phase = generating != nil ? .generating : tools != nil ? .tools : .idle
        state.phaseSinceMs = generating ?? tools ?? endedMs
        state.inFlightStartMs = generating
    }

    private func latestStart(of phase: AgentPhase) -> Int64? {
        var latest = own?.phase == phase ? own?.sinceMs : nil
        for lane in subagents.values where lane.phase == phase { latest = max(latest ?? lane.sinceMs, lane.sinceMs) }
        return latest
    }
}
