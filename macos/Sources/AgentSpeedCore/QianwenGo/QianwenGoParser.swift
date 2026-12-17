import Foundation

/// Per-file Qianwen Go state machine (METRICS 4.23). One prompt runs many model calls with parallel tools between them;
/// a call's usage is written when it completes, so a call starts at the prompt or at the last result of the tools
/// before it.
struct QianwenGoParser: Sendable {
    private struct PartsKey: Hashable, Sendable {
        var turn: String?
        var callId: String
    }

    let agentId: String
    let fileID: FileID
    private(set) var state: AgentState

    /// Original tool calls of the open turn without a result.
    private var pendingTools: Set<String> = []
    /// Call ids whose usage was read in this file.
    private var seenCalls: Set<String> = []
    private var parts: [PartsKey: QianwenGoParts] = [:]
    private var openTurn: String?
    private var pendingStartMs: Int64?

    init(agentId: String, fileID: FileID) {
        self.agentId = agentId
        self.fileID = fileID
        state = AgentState(source: .qianwenGo)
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
        _ extraction: LineExtraction<QianwenGoLine>,
        tools: [ToolEvent] = [],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        switch extraction {
        case .blank:
            return
        case .malformed:
            state.malformedLines += 1
        case .line(.skipped):
            return
        case .line(.event(let timeMs, let turn, let event)):
            state.noteLine(at: timeMs)
            consume(event, at: timeMs, turn: turn, tools: tools, deduper: &deduper, emit: emit)
        }
    }

    private mutating func consume(
        _ event: QianwenGoEvent,
        at timeMs: Int64,
        turn: String?,
        tools: [ToolEvent],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        switch event {
        case .session(let model, let cwd, let effort):
            if let cwd {
                if let project = OmpParser.basename(cwd) { state.project = project }
                state.cwdPath = cwd
            }
            if let model, model != "default" { state.model = model }
            state.modes = ExecutionModes(
                [ExecutionModeAdapters.effort(effort, evidence: .selected, scope: .session)].compactMap { $0 }
            )
        case .start(let model):
            parts.removeAll()
            pendingTools.removeAll()
            openTurn = turn
            if let model, model != "default" { state.model = model }
            pendingStartMs = timeMs
            state.setPhase(.generating, at: timeMs, inFlightStartMs: timeMs)
        case .end:
            guard openTurn == nil || turn == openTurn else { return }
            parts.removeAll()
            pendingTools.removeAll()
            openTurn = nil
            pendingStartMs = nil
            state.setPhase(.idle, at: timeMs)
        case .part(let part):
            add(part, turn: turn)
        case .toolCall(let id, let part):
            // Approval updates repeat a pending call; its usage comes after it (METRICS 4.23, 6.10).
            guard pendingTools.insert(id).inserted else { return }
            add(part, turn: turn)
            state.actions.recordCalls(tools.filter { if case .call(id, _) = $0 { true } else { false } },
                                      at: timeMs, model: state.model)
        case .toolResult(let id):
            state.actions.recordResults(tools, at: timeMs)
            guard pendingTools.remove(id) != nil, pendingTools.isEmpty else { return }
            // The last result of a parallel batch: the next call starts now.
            openTurn = turn
            pendingStartMs = timeMs
            state.setPhase(.generating, at: timeMs, inFlightStartMs: timeMs)
        case .usage(let usage):
            consume(usage, at: timeMs, turn: turn, deduper: &deduper, emit: emit)
        }
    }

    private mutating func add(_ part: QianwenGoPart, turn: String?) {
        guard part.weight > 0, let callId = part.callId, !seenCalls.contains(callId) else { return }
        parts[PartsKey(turn: turn, callId: callId), default: QianwenGoParts()].add(part)
    }

    private mutating func consume(
        _ usage: QianwenGoUsage,
        at endMs: Int64,
        turn: String?,
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        // The engine repeats usage rows: a call id counts once per file.
        guard let callId = usage.callId, seenCalls.insert(callId).inserted else { return }
        let callParts = parts.removeValue(forKey: PartsKey(turn: turn, callId: callId))
        let key = "qianwenGo:" + callId
        guard !deduper.isOwnedByOtherFile(key, for: fileID) else { return }
        let claim = deduper.claim(key, for: fileID)
        let startMs = turn == openTurn ? pendingStartMs.flatMap { $0 < endMs ? $0 : nil } : nil
        pendingStartMs = nil
        openTurn = turn
        if let model = usage.model { state.model = model }
        if usage.tokens.input > 0 || usage.tokens.output > 0 {
            var tokens = usage.tokens
            if let count = usage.reasoningCount {
                tokens.reasoning = Int(min(count, Int64(tokens.output)))
            } else {
                tokens.reasoning = callParts?.estimate(output: tokens.output) ?? 0
            }
            let firstMs = startMs.flatMap { start in
                usage.firstContentMs.flatMap { $0 <= endMs - start ? start + $0 : nil }
            }
            let record = ResponseRecord(
                key: key, source: .qianwenGo, agentId: agentId, model: usage.model ?? state.model, startMs: startMs,
                endMs: endMs, usage: tokens, modes: state.modes, firstMs: firstMs,
                estimatedReasoning: tokens.reasoning > 0 && usage.reasoningCount == nil
            )
            emit(ResponseUpsert(record: record, isCompletion: claim == .new))
        }
        state.setPhase(usage.usesTools || !pendingTools.isEmpty ? .tools : .idle, at: endMs)
    }
}
