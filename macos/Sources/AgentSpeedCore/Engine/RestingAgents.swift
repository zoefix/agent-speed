import Foundation

/// The resting rows of boards (DESIGN 2c *Resting rows*): for each (host, source) cell without a listed agent (METRICS
/// 6.7), its latest root agents with a line today. A board only shows them while none of its cells has a listed agent,
/// so cells with listed agents are skipped, and their changes cost no more than marking the cell.
///
/// A cell's selection is kept until one of its agents changes, an agent comes or goes, or the day changes; its rows
/// until then or until one of their scores' responses leaves the 30-minute window (METRICS 6.9).
struct RestingAgents: Sendable {
    /// Rows per cell: no board shows more than this many.
    static let perCell = 5

    private struct Rows: Sendable {
        var statuses: [EngineAgentStatus]
        /// When a response of the rows leaves the performance window.
        var changesAtMs: Int64?
    }

    private var dayStartMs: Int64?
    /// The selected ids of each cell computed for `dayStartMs`, most recent first; a cell without roots is absent.
    private var selections: [HostSource: [String]] = [:]
    private var rows: [HostSource: Rows] = [:]
    /// Cells to select again before use; `allStale` stands for every cell.
    private var stale: Set<HostSource> = []
    private var allStale = true

    mutating func invalidate(_ agent: EngineAgent?) {
        guard !allStale, let agent else { return }
        stale.insert(HostSource(host: agent.host, source: agent.source))
    }

    mutating func invalidateAll() {
        allStale = true
        stale.removeAll()
    }

    /// The scores' baselines changed (METRICS 6.11).
    mutating func invalidateScores() {
        rows.removeAll()
    }

    /// The resting agents of every cell without a listed agent, most recent first. `status` is an agent's status at
    /// this tick; `samples` the measured responses it was scored from, by agent.
    mutating func statuses(
        agents: [String: EngineAgent],
        listed: [String: EngineAgentStatus],
        samples: [String: [ResponseRecord]],
        todayStartMs: Int64,
        nowMs: Int64,
        status: (EngineAgent) -> EngineAgentStatus
    ) -> [EngineAgentStatus] {
        if dayStartMs != todayStartMs {
            dayStartMs = todayStartMs
            invalidateAll()
        }
        var busy: Set<HostSource> = []
        for row in listed.values { busy.insert(HostSource(host: row.agent.host, source: row.agent.source)) }
        if allStale {
            selections.removeAll()
            rows.removeAll()
            select(agents, todayStartMs: todayStartMs) { !busy.contains($0) }
            allStale = false
            stale = busy
        } else {
            let due = stale.subtracting(busy)
            if !due.isEmpty {
                for cell in due {
                    selections[cell] = nil
                    rows[cell] = nil
                }
                select(agents, todayStartMs: todayStartMs, where: due.contains)
                stale.subtract(due)
            }
        }

        var result: [EngineAgentStatus] = []
        for (cell, ids) in selections where !busy.contains(cell) {
            if let kept = rows[cell], kept.changesAtMs.map({ nowMs < $0 }) ?? true {
                result += kept.statuses
                continue
            }
            var fresh = Rows(statuses: [], changesAtMs: nil)
            let windowStart = nowMs - PerfEvaluation.windowMs
            for id in ids {
                guard let agent = agents[id] else { continue }
                var row = status(agent)
                row.phase = .idle
                row.live = .zero
                row.recentSpeed = nil
                row.intelligence.output = 0
                row.intelligence.thinking = 0
                row.intelligence.estimatedThinking = false
                row.signals = .none
                row.outputSinceInFlight = false
                row.repeatFailureMs = nil
                fresh.statuses.append(row)
                for record in samples[id] ?? [] where record.endMs >= windowStart {
                    let leaves = record.endMs + PerfEvaluation.windowMs + 1
                    fresh.changesAtMs = min(fresh.changesAtMs ?? leaves, leaves)
                }
            }
            rows[cell] = fresh
            result += fresh.statuses
        }
        result.sort { Self.precedes($0.agent, $1.agent) }
        return result
    }

    /// Selects the cells `included` accepts from every root agent with a line today.
    private mutating func select(_ agents: [String: EngineAgent], todayStartMs: Int64,
                                 where included: (HostSource) -> Bool) {
        var found: [HostSource: [EngineAgent]] = [:]
        for agent in agents.values {
            guard let last = agent.lastLineMs, last >= todayStartMs, !agent.isSubagent,
                  agent.parentId.map({ agents[$0] == nil }) ?? true else { continue }
            let cell = HostSource(host: agent.host, source: agent.source)
            guard included(cell) else { continue }
            found[cell, default: []].append(agent)
        }
        for (cell, roots) in found {
            selections[cell] = roots.sorted(by: Self.precedes).prefix(Self.perCell).map(\.id)
        }
    }

    /// Latest line first, then agent id (ordinal).
    static func precedes(_ lhs: EngineAgent, _ rhs: EngineAgent) -> Bool {
        let a = lhs.lastLineMs ?? .min, b = rhs.lastLineMs ?? .min
        return a != b ? a > b : AgentParents.ordinal(lhs.id, precedes: rhs.id)
    }
}
