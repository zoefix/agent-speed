import Foundation

/// The fields of one ledger record that METRICS 4.21 reads; nothing else is kept.
struct OpenBitFunRecord: Equatable, Sendable {
    var key: String
    var sessionId: String
    /// The record has a request context (`token_details.openbitfunModelRequest`, version 1).
    var hasContext: Bool
    var turnId: String?
    var roundId: String?
    /// Context `attemptIndex` when it is an integer of at least 1.
    var attemptIndex: Int64?
    /// Context `outcome == "completed"`.
    var completed: Bool
    /// Context `startedAt`, else `timestamp`.
    var startMs: Int64
    /// `input_tokens` and `output_tokens` when they are integers (the usage-time match compares them exactly).
    var rawInput: Int64?
    var rawOutput: Int64?
    /// `usageKnown == false`, or input and output both 0: the record emits nothing.
    var isEmpty: Bool
    var model: String?
    var usage: TokenUsage
}

/// One ledger file as METRICS 4.21 *Ledger files* reads it.
struct OpenBitFunLedgerDocument: Equatable, Sendable {
    /// The records in array order.
    var records: [OpenBitFunRecord] = []
    /// Elements that are not objects, and objects that are malformed records.
    var malformed = 0
    /// The non-blank `session_id` of every object element, malformed records included (the history identity).
    var sessionIds: Set<String> = []
}

/// Reads ledger files: a JSON object whose `records` is an array; other members are skipped unread.
enum OpenBitFunLedger {
    /// The file's document; nil when it is not a regular file of at most 64 MiB, does not parse or has no `records`
    /// array.
    static func read(_ path: String) -> OpenBitFunLedgerDocument? {
        OpenBitFunPaths.withContents(of: path, limit: OpenBitFunPaths.maxLedgerFileBytes) { bytes, _ in parse(bytes) }
    }

    /// Repeated members resolve like Python's `json.loads`: the last one wins.
    static func parse(_ bytes: UnsafeRawBufferPointer) -> OpenBitFunLedgerDocument? {
        var scanner = JSONScanner(bytes)
        var document: OpenBitFunLedgerDocument?
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                guard scanner.key(key, is: "records") else {
                    try scanner.skipValue()
                    continue
                }
                document = nil
                guard try scanner.beginArrayIfPresent() else {
                    try scanner.skipValue()
                    continue
                }
                var parsed = OpenBitFunLedgerDocument()
                while try scanner.nextElement() {
                    guard scanner.nextIsObject else {
                        try scanner.skipValue()
                        parsed.malformed += 1
                        continue
                    }
                    let element = try Element.scan(&scanner)
                    if let id = element.sessionId, !OpenBitFunPaths.isBlank(id) { parsed.sessionIds.insert(id) }
                    if let record = element.record {
                        parsed.records.append(record)
                    } else {
                        parsed.malformed += 1
                    }
                }
                document = parsed
            }
            try scanner.finish()
        } catch {
            return nil
        }
        return document
    }

    /// A token value of METRICS 3.2: missing, non-numbers and negatives are 0, huge values clamp.
    static func token(_ number: JSONNumber?) -> Int { TokenCount.clamp(number?.truncated) }

    /// The members of one record object.
    private struct Element {
        struct Context {
            var version: Double?
            var attemptId: String?
            var roundId: String?
            var attemptIndex: JSONNumber?
            var responseModel: String?
            var requestedModel: String?
            var startedAt: Int64?
            var completed = false
            var usageKnownFalse = false
        }

        var sessionId: String?
        var turnId: String?
        var input: JSONNumber?
        var cached: JSONNumber?
        var cacheWrite: JSONNumber?
        var output: JSONNumber?
        var effectiveModel: String?
        var timestamp: String?
        var reasoning: JSONNumber?
        var context: Context?

        static func scan(_ scanner: inout JSONScanner) throws(JSONScanError) -> Element {
            var element = Element()
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "session_id") {
                    element.sessionId = try scanner.readString()
                } else if scanner.key(key, is: "turn_id") {
                    element.turnId = try scanner.readString()
                } else if scanner.key(key, is: "input_tokens") {
                    element.input = try scanner.readNumber()
                } else if scanner.key(key, is: "cached_tokens") {
                    element.cached = try scanner.readNumber()
                } else if scanner.key(key, is: "cache_write_tokens") {
                    element.cacheWrite = try scanner.readNumber()
                } else if scanner.key(key, is: "output_tokens") {
                    element.output = try scanner.readNumber()
                } else if scanner.key(key, is: "effective_model_name") {
                    element.effectiveModel = try scanner.readString()
                } else if scanner.key(key, is: "timestamp") {
                    element.timestamp = try scanner.readString()
                } else if scanner.key(key, is: "token_details") {
                    element.reasoning = nil
                    element.context = nil
                    guard scanner.nextIsObject else {
                        try scanner.skipValue()
                        continue
                    }
                    try scanner.beginObject()
                    while let member = try scanner.nextMember() {
                        if scanner.key(member, is: "reasoningTokenCount") {
                            element.reasoning = try scanner.readNumber()
                        } else if scanner.key(member, is: "openbitfunModelRequest") {
                            element.context = try scanContext(&scanner)
                        } else {
                            try scanner.skipValue()
                        }
                    }
                } else {
                    try scanner.skipValue()
                }
            }
            return element
        }

        private static func scanContext(_ scanner: inout JSONScanner) throws(JSONScanError) -> Context? {
            guard scanner.nextIsObject else {
                try scanner.skipValue()
                return nil
            }
            var context = Context()
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "version") {
                    context.version = try scanner.readDouble()
                } else if scanner.key(key, is: "attemptId") {
                    context.attemptId = try scanner.readString()
                } else if scanner.key(key, is: "roundId") {
                    context.roundId = try scanner.readString()
                } else if scanner.key(key, is: "attemptIndex") {
                    context.attemptIndex = try scanner.readNumber()
                } else if scanner.key(key, is: "responseModel") {
                    context.responseModel = try scanner.readString()
                } else if scanner.key(key, is: "requestedModel") {
                    context.requestedModel = try scanner.readString()
                } else if scanner.key(key, is: "startedAt") {
                    context.startedAt = try scanner.readTimestamp()
                } else if scanner.key(key, is: "outcome") {
                    context.completed = try scanner.readStringMatch(["completed"]) == 0
                } else if scanner.key(key, is: "usageKnown") {
                    context.usageKnownFalse = try scanner.readBool() == false
                } else {
                    try scanner.skipValue()
                }
            }
            return context
        }

        /// The record, or nil when it is malformed (METRICS 4.21 *Ledger files*).
        var record: OpenBitFunRecord? {
            guard let sessionId, !OpenBitFunPaths.isBlank(sessionId) else { return nil }
            let context = self.context.flatMap { context -> Context? in
                guard let id = context.attemptId, !OpenBitFunPaths.isBlank(id), context.version == 1 else { return nil }
                return context
            }
            guard context != nil || timestamp != nil else { return nil }
            guard let start = context?.startedAt ?? timestamp.flatMap(Timestamp.parse) else { return nil }
            let input = OpenBitFunLedger.token(self.input)
            let cachedInput = min(OpenBitFunLedger.token(cached), input)
            let output = OpenBitFunLedger.token(self.output)
            let usage = TokenUsage(input: input, cachedInput: cachedInput,
                                   cacheWriteInput: min(OpenBitFunLedger.token(cacheWrite), input - cachedInput),
                                   output: output, reasoning: min(OpenBitFunLedger.token(reasoning), output))
            let key = "openbitfun:" + (context?.attemptId ?? sessionId + "@" + timestamp!)
            let model = [context?.responseModel, context?.requestedModel, effectiveModel].lazy.compactMap { $0 }
                .map(WorkBuddyLineExtractor.stripped).first { !$0.isEmpty }
            let attempt = context?.attemptIndex.flatMap { $0.isInteger && $0.truncated >= 1 ? $0.truncated : nil }
            return OpenBitFunRecord(
                key: key, sessionId: sessionId, hasContext: context != nil, turnId: turnId, roundId: context?.roundId,
                attemptIndex: attempt, completed: context?.completed ?? false, startMs: start,
                rawInput: self.input.flatMap { $0.isInteger ? $0.truncated : nil },
                rawOutput: self.output.flatMap { $0.isInteger ? $0.truncated : nil },
                isEmpty: context?.usageKnownFalse == true || (input == 0 && output == 0), model: model, usage: usage)
        }
    }
}
