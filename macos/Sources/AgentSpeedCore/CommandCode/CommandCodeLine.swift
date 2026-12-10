import Foundation

/// The `session` line of a Command Code transcript (METRICS 4.22).
struct CommandCodeHeader: Equatable, Sendable {
    /// `version` is the number 3, the only format these rules read.
    var isSupported: Bool
    var timestampMs: Int64?
    var cwd: String?
}

/// The `usage` of an assistant entry (METRICS 4.22 Tokens); missing, non-numeric and negative fields are 0.
struct CommandCodeUsage: Equatable, Sendable {
    var tokens: TokenUsage
    /// One of `inputTokens`, `outputTokens`, `cacheReadTokens`, `cacheWriteTokens` is above 0.
    var hasUsage: Bool
}

/// An assistant `message` entry.
struct CommandCodeResponse: Equatable, Sendable {
    /// Nil when `usage` is not an object.
    var usage: CommandCodeUsage?
    /// `model` when it is a non-empty string.
    var model: String?
    /// The entry's `effort` as the call's recorded effort; nil when it names none.
    var effort: ExecutionModeFact?
    /// `message.meta.createdAt` truncated, when it is a finite number above 0: when the response's stream ended.
    var endedMs: Int64?
    /// `message.content` has a `tool_use` block.
    var usesTools: Bool
}

enum CommandCodeRecord: Equatable, Sendable {
    case response(CommandCodeResponse)
    /// A user message with a `tool_result` block: the round's tools ran.
    case toolResults
    /// Any other user message (a prompt, a steering message, the notice of a failed run) with its `meta.createdAt`
    /// truncated, when that is a finite number above 0.
    case input(createdMs: Int64?)
    /// An `effort_change` entry as a selected session effort; nil when it names no effort.
    case effortChange(ExecutionModeFact?)
    case modelChange
    /// Anything else, messages of other roles included: only `lastLineMs`.
    case other
}

/// One classified line of a Command Code transcript (METRICS 4.22).
enum CommandCodeLine: Equatable, Sendable {
    case header(CommandCodeHeader)
    /// An entry with a string `id` and a parseable `timestamp`.
    case entry(id: String, timestampMs: Int64, record: CommandCodeRecord)
    /// Entries without a string `id` or a parseable `timestamp`.
    case ignored
}

/// Decodes Command Code transcript lines. Conversation content is skipped (only validated). Repeated members resolve
/// like Python's `json.loads`: the last one wins.
enum CommandCodeLineExtractor {
    private static let types: [StaticString] = ["session", "message", "effort_change", "model_change"]
    private static let roles: [StaticString] = ["user", "assistant"]
    private static let blockTypes: [StaticString] = ["tool_use", "tool_result"]

    static func extract(_ bytes: UnsafeRawBufferPointer) -> LineExtraction<CommandCodeLine> {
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

    private struct Usage {
        var input = 0
        var output = 0
        var cacheRead = 0
        var cacheWrite = 0
        var cacheWrite1h = 0

        /// `inputTokens` includes the cache reads and writes; it is kept at least their sum (METRICS 4.22 Tokens).
        var normalized: CommandCodeUsage {
            let tokens = TokenUsage(
                input: max(input, TokenCount.sum(cacheRead, cacheWrite)),
                cachedInput: cacheRead,
                cacheWriteInput: cacheWrite,
                cacheWrite1hInput: min(cacheWrite1h, cacheWrite),
                output: output
            )
            let hasUsage = input > 0 || output > 0 || cacheRead > 0 || cacheWrite > 0
            return CommandCodeUsage(tokens: tokens, hasUsage: hasUsage)
        }
    }

    private struct MessageMembers {
        var role: Int?
        var hasToolUse = false
        var hasToolResult = false
        var createdAt: JSONNumber?

        var createdMs: Int64? {
            createdAt.flatMap { $0.isFinite && $0.isPositive ? $0.truncated : nil }
        }
    }

    private struct TopLevel {
        var type: Int?
        var id: String?
        var timestampMs: Int64?
        var version: Double?
        var cwd: String?
        var message: MessageMembers?
        var usage: Usage?
        var model: String?
        var effort: String?

        func classified() -> CommandCodeLine {
            if type == 0 {
                return .header(CommandCodeHeader(isSupported: version == 3, timestampMs: timestampMs, cwd: cwd))
            }
            guard let id, let timestampMs else { return .ignored }
            let record: CommandCodeRecord = switch type {
            case 1: message.map(messageRecord) ?? .other
            case 2: .effortChange(ExecutionModeAdapters.effort(effort, evidence: .selected, scope: .session))
            case 3: .modelChange
            default: .other
            }
            return .entry(id: id, timestampMs: timestampMs, record: record)
        }

        private func messageRecord(_ message: MessageMembers) -> CommandCodeRecord {
            switch message.role {
            case 0:
                return message.hasToolResult ? .toolResults : .input(createdMs: message.createdMs)
            case 1:
                return .response(CommandCodeResponse(
                    usage: usage?.normalized,
                    model: model,
                    effort: ExecutionModeAdapters.effort(effort, evidence: .recorded, scope: .request),
                    endedMs: message.createdMs,
                    usesTools: message.hasToolUse
                ))
            default:
                return .other
            }
        }
    }

    // MARK: - Scanning

    private static func scanTopLevel(_ scanner: inout JSONScanner) throws(JSONScanError) -> TopLevel {
        var top = TopLevel()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "type") {
                top.type = try scanner.readStringMatch(types)
            } else if scanner.key(key, is: "id") {
                top.id = try scanner.readString()
            } else if scanner.key(key, is: "timestamp") {
                top.timestampMs = try scanner.readTimestamp()
            } else if scanner.key(key, is: "version") {
                top.version = try scanner.readDouble()
            } else if scanner.key(key, is: "cwd") {
                top.cwd = try scanner.readString()
            } else if scanner.key(key, is: "message") {
                top.message = try scanMessage(&scanner)
            } else if scanner.key(key, is: "usage") {
                top.usage = try scanUsage(&scanner)
            } else if scanner.key(key, is: "model") {
                top.model = try scanner.readNonEmptyString()
            } else if scanner.key(key, is: "effort") {
                top.effort = try scanner.readString()
            } else {
                try scanner.skipValue()
            }
        }
        return top
    }

    private static func scanMessage(_ scanner: inout JSONScanner) throws(JSONScanError) -> MessageMembers? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var message = MessageMembers()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "role") {
                message.role = try scanner.readStringMatch(roles)
            } else if scanner.key(key, is: "content") {
                let types = try ToolEventExtractor.objects(of: &scanner, scanBlockType)
                message.hasToolUse = types.contains(0)
                message.hasToolResult = types.contains(1)
            } else if scanner.key(key, is: "meta") {
                message.createdAt = try scanCreatedAt(&scanner)
            } else {
                try scanner.skipValue()
            }
        }
        return message
    }

    /// A content block's `type`, matched against `blockTypes`.
    private static func scanBlockType(_ scanner: inout JSONScanner) throws(JSONScanError) -> Int? {
        var type: Int?
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "type") {
                type = try scanner.readStringMatch(blockTypes)
            } else {
                try scanner.skipValue()
            }
        }
        return type
    }

    /// `meta.createdAt`; nil when `meta` is not an object or has no number there.
    private static func scanCreatedAt(_ scanner: inout JSONScanner) throws(JSONScanError) -> JSONNumber? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var createdAt: JSONNumber?
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "createdAt") {
                createdAt = try scanner.readNumber()
            } else {
                try scanner.skipValue()
            }
        }
        return createdAt
    }

    private static func scanUsage(_ scanner: inout JSONScanner) throws(JSONScanError) -> Usage? {
        guard try scanner.beginObjectIfPresent() else { return nil }
        var usage = Usage()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "inputTokens") {
                usage.input = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "outputTokens") {
                usage.output = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheReadTokens") {
                usage.cacheRead = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheWriteTokens") {
                usage.cacheWrite = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheWriteTokens1h") {
                usage.cacheWrite1h = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else {
                try scanner.skipValue()
            }
        }
        return usage
    }
}
