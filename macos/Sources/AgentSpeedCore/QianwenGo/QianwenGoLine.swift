import Foundation

/// A part of a model call's output (METRICS 4.23 *Reasoning*): only its kind, ids and weight.
struct QianwenGoPart: Equatable, Sendable {
    enum Kind: Equatable, Hashable, Sendable {
        case reasoning
        case message
        case toolCall
    }

    struct ID: Hashable, Sendable {
        var kind: Kind
        var value: String
    }

    var kind: Kind
    /// `llmId`, else `reqId`: the model call the part belongs to.
    var callId: String?
    /// The item's `id` (a tool call's `callId`); a part without one always counts.
    var itemId: String?
    var weight: Int

    var id: ID? { itemId.map { ID(kind: kind, value: $0) } }
}

/// The provider usage of one model call.
struct QianwenGoUsage: Equatable, Sendable {
    var callId: String?
    var model: String?
    /// Input includes the cache reads and writes (METRICS 3.2); reasoning is filled in by the parser.
    var tokens: TokenUsage
    /// The provider's reasoning count, when the row states one.
    var reasoningCount: Int64?
    var firstContentMs: Int64?
    /// `stopReason` is `tool_use`.
    var usesTools: Bool
}

enum QianwenGoEvent: Equatable, Sendable {
    case session(model: String?, cwd: String?, effort: String?)
    case start(model: String?)
    case end
    case part(QianwenGoPart)
    case usage(QianwenGoUsage)
    /// An original tool call (revision 0 or absent), as a part of its model call.
    case toolCall(id: String, part: QianwenGoPart)
    case toolResult(id: String)
}

/// One line of a thread log (METRICS 4.23 *Lines*).
enum QianwenGoLine: Equatable, Sendable {
    /// An event at its time, with the line's turn.
    case event(timeMs: Int64, turn: String?, QianwenGoEvent)
    /// Valid JSON that adds nothing: not schema 2, no valid timestamp or payload, or a type or kind not read.
    case skipped
}

/// Decodes thread log lines. Message text is weighed in place and never kept. Repeated members resolve like Python's
/// `json.loads`: the last one wins.
enum QianwenGoLineExtractor {
    private static let types: [StaticString] = ["session_meta", "turn_started", "turn_completed", "canonical_item"]
    private static let kinds: [StaticString] = ["reasoning", "message", "usage", "tool-call", "tool-output"]

    static func extract(_ bytes: UnsafeRawBufferPointer) -> LineExtraction<QianwenGoLine> {
        if bytes.allSatisfy({ $0 == UInt8(ascii: " ") || (0x09...0x0D).contains($0) }) { return .blank }
        var scanner = JSONScanner(bytes)
        do {
            try scanner.beginObject()
            let top = try scanTopLevel(&scanner)
            try scanner.finish()
            return .line(top.classified())
        } catch {
            return .malformed
        }
    }

    // MARK: - Members

    private struct Session {
        var model: String?
        var cwd: String?
        var effort: String?
    }

    private struct Usage {
        var input = 0
        var output = 0
        var cacheRead = 0
        var cacheWrite = 0
        var reasoning: Int64?
        var thinking: Int64?
        var outputDetails: (reasoning: Int64?, thinking: Int64?)?
        var completionDetails: (reasoning: Int64?, thinking: Int64?)?

        /// `reasoning_tokens`, then `thinking_tokens`, of the usage, then of its output and completion details.
        var reasoningCount: Int64? {
            reasoning ?? thinking ?? outputDetails.flatMap { $0.reasoning ?? $0.thinking }
                ?? completionDetails.flatMap { $0.reasoning ?? $0.thinking }
        }
    }

    private struct Item {
        var kind: Int?
        var isAssistant = false
        var llmId: String?
        var reqId: String?
        var id: String?
        var textWeight = 0
        var finishedMs: Int64?
        var createdMs: Int64?
        var turn: String?
        var isProvider = false
        var usage: Usage?
        var model: String?
        var firstContentMs: Int64?
        var usesTools = false
        var callId: String?
        var revision: Int64?
        var toolNameWeight = 0
        var inputWeight = 0

        var responseId: String? { llmId ?? reqId }

        func event(lineMs: Int64) -> (Int64, QianwenGoEvent)? {
            let endMs = finishedMs ?? lineMs
            switch kind {
            case 0:
                return (endMs, .part(QianwenGoPart(kind: .reasoning, callId: responseId, itemId: id, weight: textWeight)))
            case 1 where isAssistant:
                return (endMs, .part(QianwenGoPart(kind: .message, callId: responseId, itemId: id, weight: textWeight)))
            case 2 where isProvider:
                guard let usage else { return nil }
                let tokens = TokenUsage(input: TokenCount.sum(usage.input, usage.cacheRead, usage.cacheWrite),
                                        cachedInput: usage.cacheRead, cacheWriteInput: usage.cacheWrite,
                                        output: usage.output)
                return (endMs, .usage(QianwenGoUsage(callId: responseId, model: model, tokens: tokens,
                                                     reasoningCount: usage.reasoningCount,
                                                     firstContentMs: firstContentMs, usesTools: usesTools)))
            case 3:
                guard let callId, revision == nil || revision == 0 else { return nil }
                let weight = toolNameWeight.saturatingAdd(inputWeight)
                return (createdMs ?? lineMs, .toolCall(id: callId, part: QianwenGoPart(
                    kind: .toolCall, callId: responseId, itemId: callId, weight: weight)))
            case 4:
                return callId.map { (endMs, .toolResult(id: $0)) }
            default:
                return nil
            }
        }
    }

    private struct Payload {
        var session: Session?
        var createdMs: Int64?
        var finishedMs: Int64?
        var model: String?
        var item: Item?
    }

    private struct TopLevel {
        var schemaVersion: Int64?
        var timestampMs: Int64?
        var type: Int?
        var turn: String?
        var payload: Payload?

        func classified() -> QianwenGoLine {
            guard schemaVersion == 2, let timestampMs, let payload else { return .skipped }
            switch type {
            case 0:
                guard let session = payload.session else { return .skipped }
                return .event(timeMs: timestampMs, turn: turn,
                              .session(model: session.model, cwd: session.cwd, effort: session.effort))
            case 1:
                return .event(timeMs: payload.createdMs ?? timestampMs, turn: turn, .start(model: payload.model))
            case 2:
                return .event(timeMs: payload.finishedMs ?? timestampMs, turn: turn, .end)
            case 3:
                guard let item = payload.item, let (timeMs, event) = item.event(lineMs: timestampMs) else { return .skipped }
                return .event(timeMs: timeMs, turn: turn ?? item.turn, event)
            default:
                return .skipped
            }
        }
    }

    // MARK: - Scanning

    private static func scanTopLevel(_ scanner: inout JSONScanner) throws(JSONScanError) -> TopLevel {
        var top = TopLevel()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "schemaVersion") {
                top.schemaVersion = try scanner.readOrdinal()
            } else if scanner.key(key, is: "timestamp") {
                top.timestampMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "type") {
                top.type = try scanner.readStringMatch(types)
            } else if scanner.key(key, is: "turnId") {
                top.turn = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "payload") {
                top.payload = try scanPayload(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
        return top
    }

    private static func scanPayload(_ scanner: inout JSONScanner) throws(JSONScanError) -> Payload? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var payload = Payload()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "session") {
                payload.session = try scanSession(&scanner)
            } else if scanner.key(key, is: "createdAt") {
                payload.createdMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "finishedAt") {
                payload.finishedMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "model") {
                payload.model = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "item") {
                payload.item = try scanItem(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
        return payload
    }

    private static func scanSession(_ scanner: inout JSONScanner) throws(JSONScanError) -> Session? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var session = Session()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "model") {
                session.model = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "cwd") {
                session.cwd = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "effort") {
                session.effort = try scanner.readNonEmptyString()
            } else {
                try scanner.skipValue()
            }
        }
        return session
    }

    private static func scanItem(_ scanner: inout JSONScanner) throws(JSONScanError) -> Item? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var item = Item()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "kind") {
                item.kind = try scanner.readStringMatch(kinds)
            } else if scanner.key(key, is: "role") {
                item.isAssistant = try scanner.readStringMatch(["assistant"]) == 0
            } else if scanner.key(key, is: "llmId") {
                item.llmId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "reqId") {
                item.reqId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "id") {
                item.id = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "text") {
                item.textWeight = try stringWeight(&scanner)
            } else if scanner.key(key, is: "finishedAt") {
                item.finishedMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "createdAt") {
                item.createdMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "turnId") {
                item.turn = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "usageSource") {
                item.isProvider = try scanner.readStringMatch(["provider"]) == 0
            } else if scanner.key(key, is: "usage") {
                item.usage = try scanUsage(&scanner)
            } else if scanner.key(key, is: "model") {
                item.model = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "first_content_ms") {
                item.firstContentMs = try scanner.readOrdinal()
            } else if scanner.key(key, is: "stopReason") {
                item.usesTools = try scanner.readStringMatch(["tool_use"]) == 0
            } else if scanner.key(key, is: "callId") {
                item.callId = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "revision") {
                item.revision = try scanner.readOrdinal()
            } else if scanner.key(key, is: "toolName") {
                item.toolNameWeight = try stringWeight(&scanner)
            } else if scanner.key(key, is: "input") {
                item.inputWeight = try scanner.withRawText(QianwenGoWeight.of)
            } else {
                try scanner.skipValue()
            }
        }
        return item
    }

    private static func scanUsage(_ scanner: inout JSONScanner) throws(JSONScanError) -> Usage? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var usage = Usage()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "input_tokens") {
                usage.input = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "output_tokens") {
                usage.output = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cache_read_input_tokens") {
                usage.cacheRead = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cache_creation_input_tokens") {
                usage.cacheWrite = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "reasoning_tokens") {
                usage.reasoning = try scanner.readOrdinal()
            } else if scanner.key(key, is: "thinking_tokens") {
                usage.thinking = try scanner.readOrdinal()
            } else if scanner.key(key, is: "output_tokens_details") {
                usage.outputDetails = try scanDetails(&scanner)
            } else if scanner.key(key, is: "completion_tokens_details") {
                usage.completionDetails = try scanDetails(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
        return usage
    }

    private static func scanDetails(_ scanner: inout JSONScanner) throws(JSONScanError) -> (reasoning: Int64?, thinking: Int64?)? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var details: (reasoning: Int64?, thinking: Int64?) = (nil, nil)
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "reasoning_tokens") {
                details.reasoning = try scanner.readOrdinal()
            } else if scanner.key(key, is: "thinking_tokens") {
                details.thinking = try scanner.readOrdinal()
            } else {
                try scanner.skipValue()
            }
        }
        return details
    }

    /// The weight of a string's decoded text; 0 for any other value.
    private static func stringWeight(_ scanner: inout JSONScanner) throws(JSONScanError) -> Int {
        guard scanner.nextIsString else {
            try scanner.skipValue()
            return 0
        }
        return try scanner.withStoredText(QianwenGoWeight.of)
    }
}
