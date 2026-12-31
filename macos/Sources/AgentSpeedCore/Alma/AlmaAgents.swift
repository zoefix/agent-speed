/// The agents of one Alma database as METRICS 4.25 describes them: threads and the runs of sub-agents, with phases from
/// their ops, steps and usage rows.
///
/// Not thread-safe: owned by `AlmaReader`.
final class AlmaAgents {
    /// The rows of one read, fetched in one snapshot before anything is applied.
    struct Read {
        /// Ops read for the first time and ops read again.
        var ops: [AlmaDatabase.Op] = []
        var steps: [AlmaDatabase.Step] = []
        var rows: [AlmaDatabase.UsageRow] = []
        var threads: [String: AlmaDatabase.Thread] = [:]
        var providers = AlmaProviders()
    }

    struct State {
        var agent: AgentState
        /// The thread it is, or that started it.
        var thread: String?
        /// The thread a side chat is beside.
        var sideParent: String?
        /// The time of the event that last set the phase, and its op.
        var phaseMs: Int64?
        var phaseOp: String?
        /// Start and `rowid` of the op that `agent.model` is from.
        var modelMs: Int64?
        var modelRow: Int64 = 0
    }

    private struct Event {
        var time: Int64
        /// Op starts, steps, usage rows, op ends.
        var order: Int
        var rowId: Int64
        var agent: String
        var phase: AgentPhase
        var op: String?
    }

    let path: String
    private(set) var states: [String: State] = [:]
    private var ops: Set<String> = []

    init(path: String) {
        self.path = path
    }

    func agentId(_ agent: String) -> String { path + "#" + agent }

    var agentIds: [String] { states.keys.map(agentId) }

    /// The ops that set the phase of the agents that are not idle.
    var busyOps: Set<String> { Set(states.values.compactMap { $0.agent.phase == .idle ? nil : $0.phaseOp }) }

    /// Sub-agent → the agent of its thread, side chat → that of the thread it is beside, when that is an agent here
    /// (METRICS 6.7).
    var parentLinks: [String: String] {
        var links: [String: String] = [:]
        for (id, state) in states {
            guard let parent = state.agent.isSubagent ? state.thread : state.sideParent, parent != id,
                  states[parent] != nil else { continue }
            links[agentId(id)] = agentId(parent)
        }
        return links
    }

    /// Applies one read and returns its calls in time order, each with its thread or run, and the agents it touched.
    /// `owns` says whether this database may read a thread or a sub-agent's run (METRICS 2.1 *Databases*).
    func apply(_ read: Read, owns: (String) -> Bool)
        -> (calls: [(record: ResponseRecord, agent: String)], touched: Set<String>) {
        var calls: [(record: ResponseRecord, agent: String)] = []
        var touched: Set<String> = []
        var events: [Event] = []
        var known: [String: AlmaDatabase.Op] = [:]
        for op in read.ops where !read.providers.isOtherAgent(op.providerId) && owns(op.agent) {
            known[op.id] = op
            touched.insert(op.agent)
            var state = states[op.agent] ?? State(agent: AgentState(source: .alma, isSubagent: op.isSubagent))
            describe(&state, op: op, read: read)
            if ops.insert(op.id).inserted {
                if let started = op.startedMs {
                    events.append(Event(time: started, order: 0, rowId: op.rowId, agent: op.agent, phase: .generating, op: op.id))
                } else {
                    state.agent.malformedLines += 1
                }
            }
            if !op.isRunning, let ended = op.endedMs {
                events.append(Event(time: ended, order: 3, rowId: op.rowId, agent: op.agent, phase: .idle, op: op.id))
            }
            states[op.agent] = state
        }
        for step in read.steps {
            guard let op = known[step.op] else { continue }
            guard let time = step.createdMs else {
                states[op.agent]?.agent.malformedLines += 1
                continue
            }
            events.append(Event(time: time, order: 1, rowId: step.rowId, agent: op.agent,
                                phase: step.calledTool ? .generating : .idle, op: op.id))
            if let record = AlmaCalls.record(of: step, op: op, path: path, providers: read.providers) {
                calls.append((record, op.agent))
            }
        }
        for row in read.rows {
            guard !read.providers.isOtherAgent(AlmaCalls.split(row.model).providerId),
                  row.thread.map(owns) ?? true else { continue }
            if let record = AlmaCalls.record(of: row, path: path, providers: read.providers) {
                calls.append((record, row.thread ?? AlmaCalls.background))
            }
            // The end of a steered turn, whose op stays `running`.
            if let thread = row.thread, states[thread] != nil, let written = row.writtenMs {
                touched.insert(thread)
                events.append(Event(time: written, order: 2, rowId: row.rowId, agent: thread, phase: .idle, op: nil))
            }
        }
        events.sort { ($0.time, $0.order, $0.rowId) < ($1.time, $1.order, $1.rowId) }
        for event in events { apply(event) }
        calls.sort { ($0.record.endMs, $0.record.key) < ($1.record.endMs, $1.record.key) }
        return (calls, touched)
    }

    /// Its thread's project and side chat, and the model of its latest op that names one.
    private func describe(_ state: inout State, op: AlmaDatabase.Op, read: Read) {
        let thread = op.thread.flatMap { read.threads[$0] }
        state.thread = op.thread
        state.sideParent = thread?.sideParent
        state.agent.cwdPath = thread?.folder
        state.agent.project = thread?.folder.flatMap(DevinPaths.project(ofWorkingDirectory:)) ?? AlmaCalls.noProject
        guard let model = AlmaCalls.model(of: op, providers: read.providers).model, let started = op.startedMs else { return }
        if let held = state.modelMs, (held, state.modelRow) > (started, op.rowId) { return }
        state.agent.model = model
        state.modelMs = started
        state.modelRow = op.rowId
    }

    /// An event earlier than the one that last set the phase changes nothing but `lastLineMs`.
    private func apply(_ event: Event) {
        guard var state = states[event.agent] else { return }
        state.agent.noteLine(at: event.time)
        if event.time >= state.phaseMs ?? .min {
            state.phaseMs = event.time
            state.phaseOp = event.op
            state.agent.setPhase(event.phase, at: event.time, inFlightStartMs: event.phase == .generating ? event.time : nil)
        }
        states[event.agent] = state
    }

    /// Drops everything read (the database was replaced or is gone).
    func reset() {
        states = [:]
        ops = []
    }
}
