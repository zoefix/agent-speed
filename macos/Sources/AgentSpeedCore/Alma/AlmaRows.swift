/// The rows of `chat_threads.db` that METRICS 4.25 reads.
extension AlmaDatabase {
    /// A row's five counts, as token values (METRICS 3.2).
    struct Counts: Equatable, Sendable {
        var input = 0
        var output = 0
        var cached = 0
        var cacheWrite = 0
        var reasoning = 0

        /// What is left of the counts without the other's; nil when one of them is below the other's.
        func subtracting(_ other: Counts) -> Counts? {
            guard input >= other.input, output >= other.output, cached >= other.cached, cacheWrite >= other.cacheWrite,
                  reasoning >= other.reasoning else { return nil }
            return remainder(after: other)
        }

        /// Each count less the other's, at least 0.
        func remainder(after other: Counts) -> Counts {
            Counts(input: max(0, input - other.input), output: max(0, output - other.output),
                   cached: max(0, cached - other.cached), cacheWrite: max(0, cacheWrite - other.cacheWrite),
                   reasoning: max(0, reasoning - other.reasoning))
        }

        mutating func add(_ other: Counts) {
            input = input.saturatingAdd(other.input)
            output = output.saturatingAdd(other.output)
            cached = cached.saturatingAdd(other.cached)
            cacheWrite = cacheWrite.saturatingAdd(other.cacheWrite)
            reasoning = reasoning.saturatingAdd(other.reasoning)
        }
    }

    /// An op: a turn of a thread or a run of a sub-agent.
    struct Op: Sendable {
        var rowId: Int64
        var id: String
        /// Nil when it is blank.
        var thread: String?
        var isSubagent: Bool
        var model: String?
        var providerId: String?
        var isRunning: Bool
        var stepCount: Int
        /// Running totals of its steps, those Alma has deleted since included.
        var counts: Counts
        var startedMs: Int64?
        /// `ended_at`, else `updated_at`.
        var endedMs: Int64?
        /// The UTC date it started on; nil without a valid time.
        var date: String?

        /// The part of its agent's id after `<database path>#`.
        var agent: String { isSubagent ? id : thread ?? id }
    }

    /// A step: one finished model request of an op.
    struct Step: Sendable {
        var rowId: Int64
        var id: String
        var op: String
        /// `call_llm`, or `call_tool` when the model called a tool.
        var type: String?
        var counts: Counts
        /// The time since the op's previous step, with the run time of a `call_tool` step's tools.
        var durationMs: Int64?
        var createdMs: Int64?

        var calledTool: Bool { type == "call_tool" }
    }

    /// An aux row, or a usage row whose message has no op.
    struct UsageRow: Sendable {
        var rowId: Int64
        var id: String
        /// A usage row (`usage_records`).
        var isReply: Bool
        /// Nil when it is blank.
        var thread: String?
        var model: String?
        /// The part that no step holds (METRICS 4.25 *Turn totals*); all 0 when nothing is left.
        var counts: Counts
        var timeMs: Int64?
        /// When a usage row was written: the end of its turn.
        var writtenMs: Int64?
        /// The UTC date of its time; nil without a valid one.
        var date: String?
    }

    /// What the agents of a thread take from its row and its workspace.
    struct Thread: Equatable, Sendable {
        /// The folder of its project; nil for a chat without one.
        var folder: String?
        /// The thread a side chat is beside.
        var sideParent: String?
    }

    /// The newest row of a table, which tells whether `rowid`s still mean what they did.
    struct Position: Equatable, Sendable {
        var rowId: Int64 = 0
        var id: String?
    }

    /// The row counts of one UTC date (METRICS 4.25 *History*).
    struct DateStats: Equatable, Sendable {
        var ops: Int64 = 0
        var stepCount: Int64 = 0
        var steps: Int64 = 0
        var aux: Int64 = 0
        var usage: Int64 = 0

        var rows: Int64 { steps + aux + usage }
    }
}
