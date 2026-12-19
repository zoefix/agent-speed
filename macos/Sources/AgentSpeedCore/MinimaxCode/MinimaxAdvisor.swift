import Foundation

/// Only the usage, model and duration of a settled consultation (METRICS 4.24 *Advisor calls*).
struct MinimaxAdvisor: Equatable, Sendable {
    static let maxResultBytes = 1 << 20

    let id: String
    var model: String?
    var provider: String?
    var durationMs: Int64?
    var usage = TokenUsage()

    /// A malformed result loses only this consultation, not the step or its actions.
    static func parse(_ bytes: UnsafeRawBufferPointer, id: String) -> MinimaxAdvisor? {
        var scanner = JSONScanner(bytes)
        var advisor: MinimaxAdvisor?
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "details") {
                    advisor = try details(&scanner, id: id)
                } else {
                    try scanner.skipValue()
                }
            }
            try scanner.finish()
        } catch {
            return nil
        }
        return advisor
    }

    private static func details(_ scanner: inout JSONScanner, id: String) throws(JSONScanError) -> MinimaxAdvisor? {
        guard scanner.nextIsObject else {
            try scanner.skipValue()
            return nil
        }
        var advisor = MinimaxAdvisor(id: id)
        try scanner.beginObject()
        while let key = try scanner.nextMember() {
            if scanner.key(key, is: "providerId") {
                advisor.provider = MinimaxPaths.trimmed(try MinimaxMessage.fullString(&scanner))
            } else if scanner.key(key, is: "modelId") {
                advisor.model = MinimaxPaths.trimmed(try MinimaxMessage.fullString(&scanner))
            } else if scanner.key(key, is: "durationMs") {
                advisor.durationMs = MinimaxMessage.finite(try scanner.readNumber()).flatMap { $0 > 0 ? $0 : nil }
            } else if scanner.key(key, is: "inputTokens") {
                advisor.usage.input = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheReadTokens") {
                advisor.usage.cachedInput = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "cacheWriteTokens") {
                advisor.usage.cacheWriteInput = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else if scanner.key(key, is: "outputTokens") {
                advisor.usage.output = TokenCount.clamp(try scanner.readNumber()?.truncated)
            } else {
                try scanner.skipValue()
            }
        }
        guard advisor.usage.total > 0 else { return nil }
        if advisor.model == nil { advisor.provider = nil }
        // The advisor's input already includes both caches.
        let input = advisor.usage.input
        advisor.usage.cachedInput = min(advisor.usage.cachedInput, input)
        advisor.usage.cacheWriteInput = min(advisor.usage.cacheWriteInput, input - advisor.usage.cachedInput)
        return advisor
    }
}
