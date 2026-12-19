import Foundation

/// The sessions of one runtime database as METRICS 4.24 reads them: rows applied in time order, calls timed from their
/// token rows, phases from user, step, token and ingress rows. The live reader and the history both drive it.
///
/// Not thread-safe: one owner at a time.
final class MinimaxSessions {
    /// One session's agent.
    struct State {
        var agent: AgentState
        var info: MinimaxDatabase.Session
        /// The time of the change that last set the phase.
        var phaseMs: Int64?
        var keys: Set<String> = []
        var callIds: Set<String> = []
        /// Turn and counts of the step rows applied (a token row of one of them is no running step).
        var applied: Set<Applied> = []
    }

    struct Applied: Hashable {
        var turn: String
        var counts: MinimaxMessage.Counts
    }

    /// What a read produced, in order.
    enum Emission {
        case response(ResponseUpsert, project: String)
        case completion(agentId: String, ToolCompletion)
    }

    /// How response keys are owned across the databases of the list (METRICS 3.4).
    struct Keys {
        var fileID: FileID
        /// The live reader claims a call's key when it reads it; the history claims each session's keys afterwards.
        var claims: Bool
    }

    private struct Token {
        var id: Int64
        var ts: Int64
        var model: String?
        var counts: MinimaxMessage.Counts
    }

    private struct TurnKey: Hashable {
        var session: String
        var turn: String
    }

    private enum Event {
        case row(MinimaxDatabase.MessageRow, kind: MinimaxMessage.Kind, time: Int64)
        case token(session: String, turn: String?, counts: MinimaxMessage.Counts, ts: Int64)
        case ingress(session: String, time: Int64)
    }

    let path: String
    private(set) var sessions: [String: MinimaxDatabase.Session] = [:]
    private(set) var states: [String: State] = [:]
    /// `msg_id` key hash → its lowest row; a `msg_id` absent from it is its row's own.
    private var owners: [UInt64: MinimaxOwner] = [:]
    /// Token rows no step matched yet, per session and turn, in `id` order.
    private var unmatched: [TurnKey: [Token]] = [:]
    /// The model of each turn's first token row.
    private var turnModels: [TurnKey: String?] = [:]
    /// Pending rows (snapshots of running steps): row id → session and turn.
    private(set) var pending: [Int64: (session: String, turn: String?)] = [:]

    init(path: String) {
        self.path = path
    }

    func agentId(_ session: String) -> String { path + "#" + session }

    var agentIds: [String] { states.keys.map(agentId) }

    func add(_ session: MinimaxDatabase.Session) { sessions[session.id] = session }

    func setOwners(_ owners: [UInt64: MinimaxOwner]) { self.owners = owners }

    /// Notes rows read in `id` order as their `msg_id`'s owner when it has none yet.
    func noteOwners(of rows: [MinimaxDatabase.MessageRow]) {
        for row in rows {
            let key = MinimaxDatabase.hash(row.msgId)
            if owners[key] == nil { owners[key] = MinimaxOwner(id: row.id, session: MinimaxDatabase.hash(row.session ?? "")) }
        }
    }

    /// Sessions whose agent is not idle (their ingress rows are read again).
    var busySessions: [String] { states.filter { $0.value.agent.phase != .idle }.map(\.key) }

    /// Sub-agent → parent agent, for sessions whose parent session is an agent of this database (METRICS 6.7).
    var parentLinks: [String: String] {
        var links: [String: String] = [:]
        for (id, state) in states {
            guard let parent = state.info.parentId, parent != id, states[parent] != nil else { continue }
            links[agentId(id)] = agentId(parent)
        }
        return links
    }

    // MARK: - Applying

    /// Applies one read (METRICS 4.24 *Phase*, *Calls*): `messages` read for the first time, `again` the pending rows
    /// read again, `statuses` the ingress status of the pending rows' turns. Returns the sessions it touched.
    @discardableResult
    func apply(messages: [MinimaxDatabase.MessageRow], again: [MinimaxDatabase.MessageRow] = [],
               tokens: [MinimaxDatabase.TokenRow], ingress: [MinimaxDatabase.IngressRow],
               statuses: [String: String] = [:], seeding: Bool, keys: Keys, deduper: inout Deduper,
               emit: (Emission) -> Void) -> Set<String> {
        var touched: Set<String> = []
        let present = Set(again.map(\.id))
        for id in pending.keys where !present.contains(id) { pending[id] = nil }
        var events: [(time: Int64, order: Int, id: Int64, turn: String, event: Event)] = []
        for row in messages {
            if let event = messageEvent(row, first: true, statuses: statuses, touched: &touched) {
                events.append((event.time, 0, row.id, "", event.event))
            }
        }
        for row in again {
            if let event = messageEvent(row, first: false, statuses: statuses, touched: &touched) {
                events.append((event.time, 0, row.id, "", event.event))
            }
        }
        for row in tokens {
            guard let session = row.session, sessions[session] != nil, let ts = row.ts else { continue }
            let token = Token(id: row.id, ts: ts, model: row.model, counts: row.counts)
            if let turn = row.turn {
                let key = TurnKey(session: session, turn: turn)
                unmatched[key, default: []].append(token)
                if turnModels[key] == nil { turnModels[key] = .some(row.model) }
            }
            _ = ensureState(session)
            touched.insert(session)
            events.append((ts, 1, row.id, "", .token(session: session, turn: row.turn, counts: row.counts, ts: ts)))
        }
        for row in ingress {
            guard states[row.session] != nil, let status = row.status, ["completed", "failed", "aborted"].contains(status),
                  let done = row.completedMs else { continue }
            touched.insert(row.session)
            events.append((done, 2, 0, row.turn, .ingress(session: row.session, time: done)))
        }
        events.sort { lhs, rhs in
            if lhs.time != rhs.time { return lhs.time < rhs.time }
            if lhs.order != rhs.order { return lhs.order < rhs.order }
            if lhs.order == 2 { return lhs.turn.utf8.lexicographicallyPrecedes(rhs.turn.utf8) }
            return lhs.id < rhs.id
        }
        for (_, _, _, _, event) in events {
            switch event {
            case .row(let row, let kind, let time):
                applyRow(row, kind: kind, time: time, seeding: seeding, keys: keys, deduper: &deduper, emit: emit)
            case .token(let session, let turn, let counts, let ts):
                guard var state = states[session] else { continue }
                if let turn, state.applied.contains(Applied(turn: turn, counts: counts)) { continue }
                if setPhase(.tools, at: ts, &state) { state.agent.noteLine(at: ts) }
                states[session] = state
            case .ingress(let session, let time):
                guard var state = states[session] else { continue }
                if setPhase(.idle, at: time, &state) { state.agent.noteLine(at: time) }
                states[session] = state
            }
        }
        return touched
    }

    private func messageEvent(_ row: MinimaxDatabase.MessageRow, first: Bool, statuses: [String: String],
                              touched: inout Set<String>) -> (time: Int64, event: Event)? {
        guard let session = row.session, sessions[session] != nil else { return nil }
        var state = ensureState(session)
        touched.insert(session)
        defer { states[session] = state }
        guard let time = row.timeMs, let message = row.message else {
            if first {
                state.agent.malformedLines += 1
                if let time = row.timeMs { state.agent.noteLine(at: time) }
            }
            return nil
        }
        state.agent.noteLine(at: time)
        if let owner = owners[MinimaxDatabase.hash(row.msgId)], owner.session != MinimaxDatabase.hash(session) {
            pending[row.id] = nil
            return nil
        }
        let kind = message.kind(role: row.role)
        if kind == .pending {
            let status = row.turn.flatMap { statuses[$0] }
            if first || status == nil || status == "accepted" {
                pending[row.id] = (session, row.turn)
            } else {
                pending[row.id] = nil
            }
            return nil
        }
        pending[row.id] = nil
        guard kind != .other else { return nil }
        return (time, .row(row, kind: kind, time: time))
    }

    private func applyRow(_ row: MinimaxDatabase.MessageRow, kind: MinimaxMessage.Kind, time: Int64, seeding: Bool,
                          keys: Keys, deduper: inout Deduper, emit: (Emission) -> Void) {
        guard let session = row.session, var state = states[session], let message = row.message else { return }
        defer { states[session] = state }
        if kind == .user {
            setPhase(.generating, at: time, &state)
            return
        }
        let key = MinimaxCalls.keyPrefix + row.msgId
        if kind == .step {
            if deduper.isOwnedByOtherFile(key, for: keys.fileID) { return }
            if let turn = row.turn { state.applied.insert(Applied(turn: turn, counts: message.counts)) }
            let match = self.match(session: session, turn: row.turn, counts: message.counts)
            let usage = MinimaxCalls.usage(message.counts)
            if usage.total > 0 {
                let step = stepRecord(key: key, turn: row.turn, message: message, usage: usage, match: match,
                                      time: time, session: state.info)
                upsert(step, keys: keys, deduper: &deduper, state: &state, emit: emit)
                actions(of: message, step: step, time: time, seeding: seeding, state: &state, emit: emit)
            }
            setPhase(message.hasToolCalls ? .generating : .idle, at: time, &state)
        }
        for advisor in message.advisors {
            let advisorKey = key + "#" + advisor.id
            if deduper.isOwnedByOtherFile(advisorKey, for: keys.fileID) { continue }
            let record = MinimaxCalls.advisor(advisor, key: advisorKey, agentId: agentId(session), rowMs: time)
            upsert(record, keys: keys, deduper: &deduper, state: &state, setsModel: false, emit: emit)
        }
    }

    private func stepRecord(key: String, turn: String?, message: MinimaxMessage, usage: TokenUsage, match: Token?,
                            time: Int64, session: MinimaxDatabase.Session) -> ResponseRecord {
        let timing = MinimaxCalls.timing(rowMs: time, ts: match?.ts, message: message)
        var raw = match?.model
        if MinimaxPaths.trimmed(raw) == nil { raw = turn.flatMap { turnModels[TurnKey(session: session.id, turn: $0)] } ?? nil }
        if MinimaxPaths.trimmed(raw) == nil { raw = session.model }
        let (model, provider) = MinimaxCalls.split(raw)
        return ResponseRecord(key: key, source: .minimaxCode, agentId: agentId(session.id), model: model,
                              startMs: timing.start, endMs: timing.end, usage: usage, provider: provider, firstMs: timing.first)
    }

    /// An advisor call keeps its own model for its cost; the agent shows the main model's (METRICS 4.24).
    private func upsert(_ record: ResponseRecord, keys: Keys, deduper: inout Deduper, state: inout State,
                        setsModel: Bool = true, emit: (Emission) -> Void) {
        let first = !keys.claims || deduper.claim(record.key, for: keys.fileID) == .new
        let isCompletion = state.keys.insert(record.key).inserted && first
        if setsModel { state.agent.model = record.model ?? MinimaxCalls.split(state.info.model).model }
        emit(.response(ResponseUpsert(record: record, isCompletion: isCompletion), project: state.agent.project ?? state.info.id))
    }

    private func actions(of message: MinimaxMessage, step: ResponseRecord, time: Int64, seeding: Bool,
                         state: inout State, emit: (Emission) -> Void) {
        state.agent.actions.marksSeeded = seeding
        for entry in message.toolCalls where state.callIds.insert(entry.id).inserted {
            state.agent.actions.recordCalls([.call(id: entry.id, entry.call)], at: step.endMs, model: step.model)
            if let status = entry.status {
                state.agent.actions.recordResults([.result(id: entry.id, failed: status == 3)], at: time)
            }
        }
        for completion in state.agent.actions.takeCompletions() { emit(.completion(agentId: step.agentId, completion)) }
        state.agent.actions.marksSeeded = false
    }

    /// The first token row read so far of the session and turn with the same four counts that no step matched.
    private func match(session: String, turn: String?, counts: MinimaxMessage.Counts) -> Token? {
        guard let turn else { return nil }
        let key = TurnKey(session: session, turn: turn)
        guard let index = unmatched[key]?.firstIndex(where: { $0.counts == counts }) else { return nil }
        return unmatched[key]?.remove(at: index)
    }

    /// A change earlier than the one that last set the phase changes nothing.
    @discardableResult
    private func setPhase(_ phase: AgentPhase, at time: Int64, _ state: inout State) -> Bool {
        if let since = state.phaseMs, time < since { return false }
        state.phaseMs = time
        state.agent.setPhase(phase, at: time, inFlightStartMs: phase == .generating ? time : nil)
        return true
    }

    private func ensureState(_ session: String) -> State {
        if let state = states[session] { return state }
        let info = sessions[session] ?? MinimaxDatabase.Session(id: session)
        var agent = AgentState(source: .minimaxCode, isSubagent: info.parentId != nil)
        agent.project = MinimaxCalls.project(workspace: info.workspace, session: session)
        agent.cwdPath = info.workspace
        agent.model = MinimaxCalls.split(info.model).model
        let state = State(agent: agent, info: info)
        states[session] = state
        return state
    }

    /// Drops the agents and everything read (a database replaced or gone).
    func reset() {
        sessions = [:]
        states = [:]
        owners = [:]
        unmatched = [:]
        turnModels = [:]
        pending = [:]
    }
}
