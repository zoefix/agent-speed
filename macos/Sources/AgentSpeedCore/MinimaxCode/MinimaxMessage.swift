import Foundation

/// The parts of one `local_runtime_message_rows.data_json` that METRICS 4.24 reads: `kind`, `usage` and `tool_calls`,
/// never content, thinking or tool results.
struct MinimaxMessage: Equatable, Sendable {
    /// What a row is, with its `role` column (METRICS 4.24 *Message rows*).
    enum Kind: Equatable, Sendable {
        case user
        /// A finished model step: an assistant row with a `usage` object.
        case step
        /// The snapshot of a step whose `run_code` tool is running: replaced in place later.
        case pending
        case other
    }

    /// `input_tokens`, `output_tokens`, `cache_read` and `cache_write` as token values (absent → 0).
    struct Counts: Hashable, Sendable {
        var input = 0
        var output = 0
        var cacheRead = 0
        var cacheWrite = 0
    }

    /// An element of `tool_calls` that is an action (METRICS 6.10): a string id and name, no parent call.
    struct ToolCallEntry: Equatable, Sendable {
        var id: String
        var call: ToolCall
        /// `tool_call_status` 2 (finished) or 3 (failed); nil for any other value.
        var status: Int?
    }

    var hasKind = false
    var hasUsage = false
    var counts = Counts()
    /// `usage.request_duration_ms` when its truncated value is above 0.
    var requestMs: Int64?
    /// `usage.decode_duration_ms` when its truncated value is at least 0.
    var decodeMs: Int64?
    /// `tool_calls` is a non-empty array.
    var hasToolCalls = false
    var toolCalls: [ToolCallEntry] = []

    func kind(role: String?) -> Kind {
        guard !hasKind else { return .other }
        if role == "user" { return .user }
        if role == "assistant" { return hasUsage ? .step : .pending }
        return .other
    }

    /// Nil when the text is not a JSON object (a malformed row).
    static func parse(_ bytes: UnsafeRawBufferPointer) -> MinimaxMessage? {
        var scanner = JSONScanner(bytes)
        var message = MinimaxMessage()
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "kind") {
                    message.hasKind = try scanner.readStringIsNonEmpty() != nil
                } else if scanner.key(key, is: "usage") {
                    try readUsage(&scanner, into: &message)
                } else if scanner.key(key, is: "tool_calls") {
                    try readToolCalls(&scanner, into: &message)
                } else {
                    try scanner.skipValue()
                }
            }
            try scanner.finish()
        } catch {
            return nil
        }
        return message
    }

    private static func readUsage(_ scanner: inout JSONScanner, into message: inout MinimaxMessage) throws(JSONScanError) {
        message.hasUsage = scanner.nextIsObject
        message.counts = Counts()
        message.requestMs = nil
        message.decodeMs = nil
        guard message.hasUsage else {
            try scanner.skipValue()
            return
        }
        try scanner.beginObject()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "input_tokens") {
                message.counts.input = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "output_tokens") {
                message.counts.output = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cache_read") {
                message.counts.cacheRead = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cache_write") {
                message.counts.cacheWrite = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "request_duration_ms") {
                message.requestMs = finite(try scanner.readNumber()).flatMap { $0 > 0 ? $0 : nil }
            } else if scanner.key(key, is: "decode_duration_ms") {
                message.decodeMs = finite(try scanner.readNumber()).flatMap { $0 >= 0 ? $0 : nil }
            } else {
                try scanner.skipValue()
            }
        }
    }

    private static func readToolCalls(_ scanner: inout JSONScanner, into message: inout MinimaxMessage) throws(JSONScanError) {
        message.hasToolCalls = false
        message.toolCalls = []
        guard try scanner.beginArrayIfPresent() else {
            try scanner.skipValue()
            return
        }
        while try scanner.nextElement() {
            message.hasToolCalls = true
            guard scanner.nextIsObject else {
                try scanner.skipValue()
                continue
            }
            if let entry = try readToolCall(&scanner) { message.toolCalls.append(entry) }
        }
    }

    private static func readToolCall(_ scanner: inout JSONScanner) throws(JSONScanError) -> ToolCallEntry? {
        var id: String?
        var name: String?
        var digest = ToolDigest.empty
        var status: Int?
        var hasParent = false
        try scanner.beginObject()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "tool_call_id") {
                id = try fullString(&scanner)
            } else if scanner.key(key, is: "tool_name") {
                name = try fullString(&scanner)
            } else if scanner.key(key, is: "tool_call_args") {
                if scanner.nextIsString {
                    digest = try scanner.withStoredText(ToolDigest.init)
                } else {
                    digest = .empty
                    try scanner.skipValue()
                }
            } else if scanner.key(key, is: "tool_call_status") {
                status = try finishedStatus(&scanner)
            } else if scanner.key(key, is: "parent_tool_call_id") {
                hasParent = !(try scanner.readNull())
                if hasParent { try scanner.skipValue() }
            } else {
                try scanner.skipValue()
            }
        }
        guard let id, let name, !hasParent else { return nil }
        return ToolCallEntry(id: id, call: ToolCall(tool: name, digest: digest), status: status)
    }

    /// A string value of any length, decoded; nil (consumed) for any other value.
    private static func fullString(_ scanner: inout JSONScanner) throws(JSONScanError) -> String? {
        guard scanner.nextIsString else {
            try scanner.skipValue()
            return nil
        }
        return try scanner.withStoredText { String(decoding: $0, as: UTF8.self) }
    }

    /// 2 or 3 when the value is a number equal to one of them (Python's `in (2, 3)`, booleans excluded).
    private static func finishedStatus(_ scanner: inout JSONScanner) throws(JSONScanError) -> Int? {
        let value = try scanner.withRawText { text -> Double? in
            guard let first = text.first, first == UInt8(ascii: "-") || (UInt8(ascii: "0")...UInt8(ascii: "9")).contains(first)
            else { return nil }
            return Double(String(decoding: text, as: UTF8.self))
        }
        return value == 2 ? 2 : value == 3 ? 3 : nil
    }

    private static func finite(_ number: JSONNumber?) -> Int64? {
        guard let number, number.isFinite else { return nil }
        return number.truncated
    }
}
