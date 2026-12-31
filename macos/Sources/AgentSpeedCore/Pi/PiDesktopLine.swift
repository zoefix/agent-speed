import Foundation

/// How a model call ended, as far as its timing and the work state need it.
enum PiDesktopStop: Equatable, Sendable {
    case toolUse
    /// `error`, `aborted`, `deferred` or `pending`.
    case failed
    case other
}

/// One model call of a row: its whole `usage`, or one identified operation of a rollup (METRICS 4.13 *Assistant rows*).
struct PiDesktopCall: Equatable, Sendable {
    var operationId: String?
    var modelId: String?
    var usage: PiUsage
    /// `modelCall`: from the dispatch of the request to the end of its stream, and to its first token.
    var durationMs: Int64?
    var firstTokenMs: Int64?
    /// `modelCall.stopReason`; nil when it is not a string.
    var stop: PiDesktopStop?
}

struct PiDesktopAssistant: Equatable, Sendable {
    /// The unfinished part of a reply, saved because the user wrote into the running turn.
    var isStreaming = false
    /// `meta.status` is `error` or `aborted`.
    var hasFailed = false
    var calls: [PiDesktopCall] = []
    var modelId: String?
    var responseDurationMs: Int64?
    var streamDurationMs: Int64?
}

/// The first `tool_call` block of a `tool` row.
struct PiDesktopTool: Equatable, Sendable {
    /// What a `Task` call says about its sub-agent.
    struct Subagent: Equatable, Sendable {
        var callId: String
        /// It works on in the background; otherwise it has ended for good.
        var isRunning: Bool
    }

    var completedMs: Int64?
    var durationMs: Int64?
    var subagent: Subagent?
    /// The image requests the tool made.
    var operations: [PiDesktopCall] = []

    /// A row with neither time is a note about background work, not a call.
    var isCall: Bool { completedMs != nil || durationMs != nil }
}

/// A `message` or `compaction` line with a string `id` and a parseable `createdAt`.
struct PiDesktopRow: Equatable, Sendable {
    enum Content: Equatable, Sendable {
        case user
        case assistant(PiDesktopAssistant)
        case tool(PiDesktopTool)
        /// The summary call; its usage has Pi's own names.
        case compaction(PiUsage?, modelId: String?)
        /// Any other role: only `lastLineMs`.
        case other
    }

    var id: String
    var createdMs: Int64
    /// The `Task` call whose sub-agent wrote the row; nil for the session's own rows.
    var taskId: String?
    /// A call made inside a code-mode tool that is still running.
    var isNested: Bool
    var content: Content
}

/// One line of a PI-Desktop transcript (METRICS 4.13 *PI-Desktop*).
enum PiDesktopLine: Equatable, Sendable {
    /// A `session` line with a string `sessionId`, or a `storage` line, which has no time.
    case header(createdMs: Int64?)
    case row(PiDesktopRow)
    case ignored
}

/// Decodes PI-Desktop's lines. Conversation content is skipped (only validated). Repeated members resolve like
/// Python's `json.loads`: the last one wins.
enum PiDesktopLineExtractor {
    static func extract(_ bytes: UnsafeRawBufferPointer) -> LineExtraction<PiDesktopLine> {
        if bytes.allSatisfy({ $0 == UInt8(ascii: " ") || (0x09...0x0D).contains($0) }) { return .blank }
        var scanner = JSONScanner(bytes)
        do {
            try scanner.beginObject()
            let line = try scanLine(&scanner)
            try scanner.finish()
            return .line(line.classified())
        } catch {
            return .malformed
        }
    }

    /// A file whose first line this is holds PI-Desktop's format; every other file of the source holds Pi's.
    static func isHeader(_ bytes: UnsafeRawBufferPointer) -> Bool {
        if case .line(.header) = extract(bytes) { return true }
        return false
    }

    // MARK: - Members

    private struct Meta {
        var status: Int?
        var taskId: String?
        var isNested = false
        var calls: [PiDesktopCall] = []
        var modelId: String?
        var responseDurationMs: Int64?
        var streamDurationMs: Int64?

        var assistant: PiDesktopAssistant {
            PiDesktopAssistant(isStreaming: status == 0, hasFailed: status == 1 || status == 2, calls: calls, modelId: modelId,
                               responseDurationMs: responseDurationMs, streamDurationMs: streamDurationMs)
        }
    }

    private struct Line {
        var type: Int?
        var hasSessionId = false
        var id: String?
        var createdMs: Int64?
        var role: Int?
        var meta = Meta()
        var tool: PiDesktopTool?
        var summary: PiUsage?
        var modelId: String?

        func classified() -> PiDesktopLine {
            switch type {
            case 0: return hasSessionId ? .header(createdMs: createdMs) : .ignored
            case 1: return .header(createdMs: nil)
            case 2, 3: break
            default: return .ignored
            }
            guard let id, let createdMs else { return .ignored }
            guard type == 2 else {
                return .row(PiDesktopRow(id: id, createdMs: createdMs, isNested: false,
                                         content: .compaction(summary, modelId: modelId)))
            }
            let content: PiDesktopRow.Content = switch role {
            case 0: .user
            case 1: .assistant(meta.assistant)
            case 2: .tool(tool ?? PiDesktopTool())
            default: .other
            }
            return .row(PiDesktopRow(id: id, createdMs: createdMs, taskId: meta.taskId, isNested: meta.isNested,
                                     content: content))
        }
    }

    // MARK: - Scanning

    private static func scanLine(_ scanner: inout JSONScanner) throws(JSONScanError) -> Line {
        var line = Line()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "type") {
                line.type = try scanner.readStringMatch(["session", "storage", "message", "compaction"])
            } else if scanner.key(key, is: "sessionId") {
                line.hasSessionId = try scanner.readStringIsNonEmpty() != nil
            } else if scanner.key(key, is: "id") {
                line.id = try scanner.readString()
            } else if scanner.key(key, is: "createdAt") {
                line.createdMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "role") {
                line.role = try scanner.readStringMatch(["user", "assistant", "tool"])
            } else if scanner.key(key, is: "meta") {
                line.meta = try scanMeta(&scanner)
            } else if scanner.key(key, is: "blocks") {
                line.tool = try ToolEventExtractor.objects(of: &scanner, scanBlock).first
            } else if scanner.key(key, is: "usage") {
                line.summary = try PiLineExtractor.readUsage(&scanner)
            } else if scanner.key(key, is: "modelId") {
                line.modelId = try scanner.readNonEmptyString()
            } else {
                try scanner.skipValue()
            }
        }
        return line
    }

    private static func scanMeta(_ scanner: inout JSONScanner) throws(JSONScanError) -> Meta {
        var meta = Meta()
        guard try scanner.beginObjectIfPresent() else { return meta }
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "status") {
                meta.status = try scanner.readStringMatch(["streaming", "error", "aborted"])
            } else if scanner.key(key, is: "parentToolCallId") {
                meta.taskId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "nestedParentToolCallId") {
                meta.isNested = try scanner.readStringIsNonEmpty() == true
            } else if scanner.key(key, is: "usage") {
                meta.calls = try scanCalls(&scanner)
            } else if scanner.key(key, is: "modelId") {
                meta.modelId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "responseDurationMs") {
                meta.responseDurationMs = try readDuration(&scanner)
            } else if scanner.key(key, is: "modelStreamDurationMs") {
                meta.streamDurationMs = try readDuration(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
        return meta
    }

    /// The identified operations of a rollup, else the usage itself.
    private static func scanCalls(_ scanner: inout JSONScanner) throws(JSONScanError) -> [PiDesktopCall] {
        guard try scanner.beginObjectIfPresent() else { return [] }
        var whole = CallMembers()
        var operations: [PiDesktopCall] = []
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "operations") {
                operations = try ToolEventExtractor.objects(of: &scanner, scanCall).filter { $0.operationId != nil }
            } else {
                try whole.read(key, &scanner)
            }
        }
        return operations.isEmpty ? [whole.call] : operations
    }

    /// The members of an entered `usage` object.
    private static func scanCall(_ scanner: inout JSONScanner) throws(JSONScanError) -> PiDesktopCall? {
        var members = CallMembers()
        while let key = try scanner.nextMember() { try members.read(key, &scanner) }
        return members.call
    }

    private struct CallMembers {
        var operationId: String?
        var modelId: String?
        var fresh = 0
        var cacheRead = 0
        var cacheWrite = 0
        var output = 0
        var reasoning = 0
        var timing: (durationMs: Int64?, firstTokenMs: Int64?, stop: PiDesktopStop?) = (nil, nil, nil)

        var call: PiDesktopCall {
            // `inputTokens` is uncached input only; `outputTokens` includes reasoning.
            let tokens = TokenUsage(input: TokenCount.sum(fresh, cacheRead, cacheWrite), cachedInput: cacheRead,
                                    cacheWriteInput: cacheWrite, output: output, reasoning: reasoning)
            let hasUsage = fresh > 0 || cacheRead > 0 || cacheWrite > 0 || output > 0
            return PiDesktopCall(operationId: operationId, modelId: modelId, usage: PiUsage(tokens: tokens, hasUsage: hasUsage),
                                 durationMs: timing.durationMs, firstTokenMs: timing.firstTokenMs, stop: timing.stop)
        }

        mutating func read(_ key: JSONKey, _ scanner: inout JSONScanner) throws(JSONScanError) {
            if scanner.key(key, is: "operationId") {
                operationId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "modelId") {
                modelId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "inputTokens") {
                fresh = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheReadTokens") {
                cacheRead = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheWriteTokens") {
                cacheWrite = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "outputTokens") {
                output = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "reasoningTokens") {
                reasoning = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "modelCall") {
                timing = try PiDesktopLineExtractor.scanTiming(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
    }

    private static func scanTiming(_ scanner: inout JSONScanner) throws(JSONScanError)
        -> (durationMs: Int64?, firstTokenMs: Int64?, stop: PiDesktopStop?) {
        guard try scanner.beginObjectIfPresent() else { return (nil, nil, nil) }
        var durationMs: Int64?
        var firstTokenMs: Int64?
        var stop: PiDesktopStop?
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "durationMs") {
                durationMs = try readDuration(&scanner)
            } else if scanner.key(key, is: "firstTokenMs") {
                firstTokenMs = try readDuration(&scanner)
            } else if scanner.key(key, is: "stopReason") {
                stop = try scanner.readStringMatch(["toolUse", "error", "aborted", "deferred", "pending"]).map(stopReason)
            } else {
                try scanner.skipValue()
            }
        }
        return (durationMs, firstTokenMs, stop)
    }

    private static func stopReason(_ match: Int) -> PiDesktopStop {
        switch match {
        case 0: .toolUse
        case -1: .other
        default: .failed
        }
    }

    /// A `tool_call` block; nil for any other block.
    private static func scanBlock(_ scanner: inout JSONScanner) throws(JSONScanError) -> PiDesktopTool? {
        var isToolCall = false
        var callId: String?
        var isTask = false
        var result: (isRunning: Bool?, operations: [PiDesktopCall]) = (nil, [])
        var tool = PiDesktopTool()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "type") {
                isToolCall = try scanner.readStringMatch(["tool_call"]) == 0
            } else if scanner.key(key, is: "callId") {
                callId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "name") {
                isTask = try scanner.readStringMatch(["Task"]) == 0
            } else if scanner.key(key, is: "completedAt") {
                tool.completedMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "durationMs") {
                tool.durationMs = try readDuration(&scanner)
            } else if scanner.key(key, is: "result") {
                result = try scanResult(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
        guard isToolCall else { return nil }
        tool.operations = result.operations
        if isTask, let callId, let isRunning = result.isRunning {
            tool.subagent = PiDesktopTool.Subagent(callId: callId, isRunning: isRunning)
        }
        return tool
    }

    /// `result.details`: whether its `status` says `running` (nil when it is no string), and its identified operations.
    private static func scanResult(_ scanner: inout JSONScanner) throws(JSONScanError)
        -> (isRunning: Bool?, operations: [PiDesktopCall]) {
        guard try scanner.beginObjectIfPresent() else { return (nil, []) }
        var details: (isRunning: Bool?, operations: [PiDesktopCall]) = (nil, [])
        while let key = try scanner.nextMember() {
            guard scanner.key(key, is: "details") else {
                try scanner.skipValue()
                continue
            }
            details = (nil, [])
            guard try scanner.beginObjectIfPresent() else { continue }
            while let inner = try scanner.nextMember() {
                if scanner.key(inner, is: "status") {
                    details.isRunning = try scanner.readStringMatch(["running"]).map { $0 == 0 }
                } else if scanner.key(inner, is: "operations") {
                    details.operations = try ToolEventExtractor.objects(of: &scanner, scanOperation)
                        .filter { $0.operationId != nil }
                } else {
                    try scanner.skipValue()
                }
            }
        }
        return details
    }

    /// The `usage` of an image request.
    private static func scanOperation(_ scanner: inout JSONScanner) throws(JSONScanError) -> PiDesktopCall? {
        var call: PiDesktopCall?
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "usage") {
                call = try scanner.beginObjectIfPresent() ? try scanCall(&scanner) : nil
            } else {
                try scanner.skipValue()
            }
        }
        return call
    }

    /// A finite number of at least 0, in whole milliseconds.
    private static func readDuration(_ scanner: inout JSONScanner) throws(JSONScanError) -> Int64? {
        guard let number = try scanner.readNumber(), number.isFinite, number.isNonNegative else { return nil }
        return number.truncated
    }
}
