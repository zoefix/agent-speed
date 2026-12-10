import Foundation

/// Per-file Command Code state machine (METRICS 4.22). Command Code appends a round's entries together after the
/// round's tools ran, so a request starts at its input: a prompt's `createdAt`, or the time the previous round's tool
/// results were written.
struct CommandCodeParser: Sendable {
    let agentId: String
    let fileID: FileID
    private(set) var state: AgentState

    private var headerSeen = false
    /// The header is version 3: only then does the file contribute.
    private var readsEntries = false
    private var headerMs: Int64?
    private var pendingStartMs: Int64?

    init(agentId: String, fileID: FileID) {
        self.agentId = agentId
        self.fileID = fileID
        state = AgentState(source: .commandCode)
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
        _ extraction: LineExtraction<CommandCodeLine>,
        tools: [ToolEvent] = [],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        switch extraction {
        case .blank:
            return
        case .malformed:
            state.malformedLines += 1
        case .line(let line):
            consume(line, tools: tools, deduper: &deduper, emit: emit)
        }
    }

    private mutating func consume(_ line: CommandCodeLine, tools: [ToolEvent], deduper: inout Deduper,
                                  emit: (ResponseUpsert) -> Void) {
        switch line {
        case .ignored:
            return
        case .header(let header):
            guard !headerSeen else { return }
            headerSeen = true
            readsEntries = header.isSupported
            guard readsEntries else { return }
            headerMs = header.timestampMs
            state.project = header.cwd.flatMap(OmpParser.basename)
            state.cwdPath = header.cwd.flatMap { $0.isEmpty ? nil : $0 }
            if let timestamp = header.timestampMs { state.noteLine(at: timestamp) }
        case .entry(let id, let timestamp, let record):
            guard readsEntries else { return }
            // Forks and clones copy entries with their own timestamps (METRICS 4.22 *Deduplication*).
            if let headerMs, timestamp < headerMs - OmpParser.copiedHistoryMs { return }
            state.noteLine(at: timestamp)
            state.actions.recordResults(tools, at: timestamp)
            consume(record, id: id, at: timestamp, tools: tools, deduper: &deduper, emit: emit)
        }
    }

    private mutating func consume(
        _ record: CommandCodeRecord,
        id: String,
        at timestamp: Int64,
        tools: [ToolEvent],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        switch record {
        case .response(let response):
            consume(response, id: id, at: timestamp, tools: tools, deduper: &deduper, emit: emit)
        case .toolResults:
            pendingStartMs = timestamp
            state.setPhase(.generating, at: timestamp, inFlightStartMs: timestamp)
        case .input(let createdMs):
            pendingStartMs = createdMs
            // The notice of a failed run has no `createdAt`: the run is over.
            if createdMs == nil { state.setPhase(.idle, at: timestamp) }
        case .effortChange(let effort):
            state.modes = ExecutionModes([effort].compactMap { $0 })
        case .modelChange:
            // Command Code keeps an effort per model; the new model's is written with its first call (EXECUTION-MODES).
            state.modes = .empty
        case .other:
            break
        }
    }

    private mutating func consume(
        _ response: CommandCodeResponse,
        id: String,
        at timestamp: Int64,
        tools: [ToolEvent],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void
    ) {
        let key = "commandcode:\(id):\(timestamp)"
        guard !deduper.isOwnedByOtherFile(key, for: fileID) else { return }
        let startMs = pendingStartMs
        pendingStartMs = nil
        let endMs = response.endedMs ?? timestamp
        if let usage = response.usage, usage.hasUsage {
            // The call's own effort, or none, is both its only fact and the context's (EXECUTION-MODES, Command Code).
            let modes = ExecutionModes([response.effort].compactMap { $0 })
            state.modes = modes
            let claim = deduper.claim(key, for: fileID)
            let record = ResponseRecord(key: key, source: .commandCode, agentId: agentId, model: response.model,
                                        startMs: startMs, endMs: endMs, usage: usage.tokens, modes: modes)
            // A repeat in the same file (a rewrite read again) is an update (METRICS 4.4).
            emit(ResponseUpsert(record: record, isCompletion: claim == .new))
            if let model = response.model { state.model = model }
        }
        state.setPhase(response.usesTools ? .tools : .idle, at: timestamp)
        // The entry is written after its tools ran: a call happened when its response ended (METRICS 6.10).
        state.actions.recordCalls(tools, at: endMs, model: state.model)
    }
}
