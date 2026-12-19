import Foundation

/// The rules of METRICS 4.24 *Calls* that need no database state.
enum MinimaxCalls {
    static let keyPrefix = "minimaxCode:"

    /// `<provider>/<model>` split at the first `/` when it is neither the first nor the last character; any other
    /// value is the model. Trimmed, blank → none.
    static func split(_ raw: String?) -> (model: String?, provider: String?) {
        guard let value = MinimaxPaths.trimmed(raw) else { return (nil, nil) }
        let scalars = value.unicodeScalars
        guard let slash = scalars.firstIndex(of: "/"), slash != scalars.startIndex,
              scalars.index(after: slash) != scalars.endIndex else { return (value, nil) }
        return (String(scalars[scalars.index(after: slash)...]), String(scalars[..<slash]))
    }

    /// `startMs`, `endMs` and `firstMs` of a step (METRICS 4.24 *Timing*): `rowMs` is the row's time, `ts` the matched
    /// token row's.
    static func timing(rowMs: Int64, ts: Int64?, message: MinimaxMessage) -> (start: Int64?, end: Int64, first: Int64?) {
        let start: Int64?
        let end: Int64
        if !message.hasToolCalls {
            end = rowMs
            if let request = message.requestMs {
                start = subtracting(rowMs, request)
            } else if let ts, ts <= rowMs {
                start = ts
            } else {
                start = nil
            }
        } else if let ts, let request = message.requestMs {
            start = ts
            end = adding(ts, request)
        } else if let request = message.requestMs {
            start = subtracting(rowMs, request)
            end = rowMs
        } else {
            start = nil
            end = rowMs
        }
        var first: Int64?
        if let start, let decode = message.decodeMs {
            let (span, overflow) = end.subtractingReportingOverflow(start)
            if overflow ? end > start : decode <= span { first = subtracting(end, decode) }
        }
        return (start, end, first)
    }

    static func usage(_ counts: MinimaxMessage.Counts) -> TokenUsage {
        TokenUsage(input: TokenCount.sum(counts.input, counts.cacheRead, counts.cacheWrite), cachedInput: counts.cacheRead,
                   cacheWriteInput: counts.cacheWrite, output: counts.output)
    }

    static func advisor(_ advisor: MinimaxAdvisor, key: String, agentId: String, rowMs: Int64) -> ResponseRecord {
        ResponseRecord(key: key, source: .minimaxCode, agentId: agentId, model: advisor.model,
                       startMs: advisor.durationMs.map { subtracting(rowMs, $0) }, endMs: rowMs,
                       usage: advisor.usage, provider: advisor.provider)
    }

    /// The project of a session: the last component of its working folder (split on `/` and `\`), else its id.
    static func project(workspace: String?, session: String) -> String {
        workspace.flatMap(DevinPaths.project(ofWorkingDirectory:)) ?? session
    }

    private static func subtracting(_ lhs: Int64, _ rhs: Int64) -> Int64 {
        let (value, overflow) = lhs.subtractingReportingOverflow(rhs)
        return overflow ? (rhs > 0 ? .min : .max) : value
    }

    private static func adding(_ lhs: Int64, _ rhs: Int64) -> Int64 {
        let (value, overflow) = lhs.addingReportingOverflow(rhs)
        return overflow ? (rhs > 0 ? .max : .min) : value
    }
}
