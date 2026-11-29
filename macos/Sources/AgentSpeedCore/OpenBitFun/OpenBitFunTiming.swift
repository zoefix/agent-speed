import Foundation

/// The times of one ledger record (METRICS 4.21 *Timing*).
enum OpenBitFunTiming {
    enum Kind: Equatable, Sendable {
        /// The accepted attempt of a round with timing: final.
        case exact
        /// Timed by the session's `currentContextUsage`, until the round has timing.
        case usage
        /// Emits nothing yet: its turn is in progress and the record is recent.
        case waiting
        /// Counts in totals, never in speed.
        case untimed
    }

    struct Result: Equatable, Sendable {
        var kind: Kind
        var startMs: Int64?
        var endMs: Int64
        var firstMs: Int64?
    }

    static let waitingWindowMs: Int64 = 15 * 60_000

    /// `nowMs` nil is the analysis (METRICS 8), which has no waiting.
    static func evaluate(_ record: OpenBitFunRecord, session: OpenBitFunSessionFolder?, nowMs: Int64?) -> Result {
        let start = record.startMs
        let untimed = Result(kind: .untimed, startMs: nil, endMs: start, firstMs: nil)
        guard record.hasContext else { return untimed }
        let turn = session?.turn(record.turnId)
        if let roundId = record.roundId, let round = turn?.rounds.first(where: { $0.id == roundId }),
           let attempt = record.attemptIndex, round.attemptCount == attempt,
           let ttft = round.ttftMs, let visible = round.firstVisibleOutputMs, let stream = round.streamDurationMs,
           visible >= 0, visible <= ttft, stream >= visible {
            return Result(kind: .exact, startMs: start, endMs: saturatingSum(start, ttft - visible, stream),
                          firstMs: saturatingSum(start, ttft, 0))
        }
        let metadata = session?.metadata
        if record.completed, let usage = metadata?.usage, usage.fromModelRequest, let turnId = record.turnId,
           usage.turnId == turnId, let input = usage.inputTokens, input == record.rawInput,
           let output = usage.outputTokens, output == record.rawOutput,
           let at = usage.timestamp, at >= start {
            return Result(kind: .usage, startMs: start, endMs: at, firstMs: nil)
        }
        if let nowMs, record.completed, let last = metadata?.lastTurn, let turnId = record.turnId, last.turnId == turnId,
           last.inProgress, start >= nowMs.subtractingReportingOverflow(waitingWindowMs).partialValue {
            return Result(kind: .waiting, startMs: nil, endMs: start, firstMs: nil)
        }
        return untimed
    }

    /// `start + a + b` for non-negative `a` and `b`, saturated at `Int64.max`.
    static func saturatingSum(_ start: Int64, _ a: Int64, _ b: Int64) -> Int64 {
        let (first, overflow) = start.addingReportingOverflow(a)
        guard !overflow else { return .max }
        let (sum, overflowAgain) = first.addingReportingOverflow(b)
        return overflowAgain ? .max : sum
    }

    /// The response of a record that is not waiting.
    static func response(_ record: OpenBitFunRecord, agentId: String, timing: Result) -> ResponseRecord {
        var response = ResponseRecord(key: record.key, source: .openbitfun, agentId: agentId, model: record.model,
                                      startMs: timing.startMs, endMs: timing.endMs, usage: record.usage)
        response.firstMs = timing.firstMs
        return response
    }
}
