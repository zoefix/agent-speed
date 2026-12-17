import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Engine behavior")
struct EngineBehaviorTests {
    static let base: Int64 = 1_800_000_000_000

    static func record(_ key: String, agent: String = "a1", start: Int64?, end: Int64, input: Int = 0, output: Int) -> ResponseRecord {
        ResponseRecord(key: key, source: .codex, agentId: agent, model: "m", startMs: start, endMs: end,
                       usage: TokenUsage(input: input, output: output))
    }

    @Test func dayRolloverRestartsToday() {
        var engine = SpeedEngine()
        let dayOne = Self.base
        let dayTwo = dayOne + 86_400_000
        engine.upsert(Self.record("r1", start: dayTwo - 5000, end: dayTwo - 1000, input: 50, output: 400), project: "p", isCompletion: true, emitsEvents: false)
        let before = engine.advance(nowMs: dayTwo - 500, todayStartMs: dayOne, emitsEvents: false)
        #expect(before.today.requests == 1)
        #expect(before.peakToday.output > 0)

        engine.upsert(Self.record("r2", start: dayTwo - 200, end: dayTwo + 800, output: 10), project: "p", isCompletion: true, emitsEvents: false)
        let after = engine.advance(nowMs: dayTwo + 1000, todayStartMs: dayTwo, emitsEvents: false)
        #expect(after.today.requests == 1)
        #expect(after.today.output == 10)
        #expect(after.averageToday == 10)
        #expect(after.peakToday.output < before.peakToday.output)
    }

    @Test func completionEventsOnlyWhenLive() {
        var engine = SpeedEngine()
        let seeded = engine.upsert(Self.record("r1", start: Self.base, end: Self.base + 2000, output: 100), project: "p", isCompletion: true, emitsEvents: false)
        #expect(seeded == nil)
        let update = engine.upsert(Self.record("r1", start: Self.base, end: Self.base + 3000, output: 120), project: "p", isCompletion: false, emitsEvents: true)
        #expect(update == nil)
        let live = engine.upsert(Self.record("r2", start: Self.base + 4000, end: Self.base + 6000, output: 100), project: "proj", isCompletion: true, emitsEvents: true)
        guard case .responseCompleted(let summary)? = live else {
            Issue.record("expected a completion event")
            return
        }
        #expect(summary.project == "proj")
        #expect(summary.duration == 2)
        #expect(summary.speed == 50)
    }

    @Test func updatesReplaceTodayTotals() {
        var engine = SpeedEngine()
        engine.upsert(Self.record("r1", start: Self.base, end: Self.base + 1000, input: 10, output: 5), project: "p", isCompletion: true, emitsEvents: false)
        engine.upsert(Self.record("r1", start: Self.base, end: Self.base + 2000, input: 10, output: 40), project: "p", isCompletion: false, emitsEvents: false)
        let output = engine.advance(nowMs: Self.base + 2000, todayStartMs: Self.base - 1000, emitsEvents: false)
        #expect(output.today.requests == 1)
        #expect(output.today.output == 40)
        #expect(output.today.input == 10)
    }

    @Test func newPeakNeedsMarginMinimumAndCooldown() {
        var engine = SpeedEngine()
        let today = Self.base - 3_600_000
        _ = engine.advance(nowMs: Self.base, todayStartMs: today, emitsEvents: true)
        engine.upsert(Self.record("slow", start: Self.base, end: Self.base + 3000, output: 30), project: "p", isCompletion: true, emitsEvents: true)
        let slow = engine.advance(nowMs: Self.base + 3000, todayStartMs: today, emitsEvents: true)
        #expect(slow.events.isEmpty, "10 tok/s is below the 20 tok/s minimum")

        engine.upsert(Self.record("fast", start: Self.base + 3000, end: Self.base + 6000, output: 300), project: "p", isCompletion: true, emitsEvents: true)
        let fast = engine.advance(nowMs: Self.base + 6000, todayStartMs: today, emitsEvents: true)
        #expect(fast.events == [.newPeak(100)])

        engine.upsert(Self.record("faster", start: Self.base + 6000, end: Self.base + 9000, output: 600), project: "p", isCompletion: true, emitsEvents: true)
        let cooling = engine.advance(nowMs: Self.base + 9000, todayStartMs: today, emitsEvents: true)
        #expect(cooling.events.isEmpty, "within the 60-second cooldown")
        #expect(cooling.peakToday.output == 200)

        engine.upsert(Self.record("fastest", start: Self.base + 70_000, end: Self.base + 73_000, output: 1200), project: "p", isCompletion: true, emitsEvents: true)
        let later = engine.advance(nowMs: Self.base + 73_000, todayStartMs: today, emitsEvents: true)
        #expect(later.events == [.newPeak(400)])
    }

    @Test func agentsListAppliesStalenessAndOrdering() {
        var engine = SpeedEngine()
        let now = Self.base
        engine.setAgent(EngineAgent(id: "stale", source: .codex, project: "p", phase: .generating, inFlightStartMs: now - 400_000, lastLineMs: now - 400_000))
        engine.setAgent(EngineAgent(id: "gone", source: .codex, project: "p", phase: .tools, lastLineMs: now - 700_000))
        engine.setAgent(EngineAgent(id: "tools", source: .claudeCode, project: "p", phase: .tools, lastLineMs: now - 1000))
        engine.setAgent(EngineAgent(id: "busy", source: .codex, project: "p", model: "m", phase: .generating, inFlightStartMs: now - 2000, lastLineMs: now - 2000))
        engine.upsert(Self.record("r", agent: "busy", start: now - 10_000, end: now - 6000, output: 200), project: "p", isCompletion: true, emitsEvents: false)
        let output = engine.advance(nowMs: now, todayStartMs: now - 3_600_000, emitsEvents: false)
        #expect(output.agents.map(\.agent.id) == ["busy", "tools", "stale"])
        #expect(output.agents.map(\.phase) == [.generating, .tools, .idle])
        #expect(output.agents.first?.recentSpeed == 50)
        let busyLive = output.agents.first?.live.output ?? 0
        #expect(abs(busyLive - 50.0 * 2 / 3) < 1e-9)
        #expect(output.sourceLive[.codex]?.output == busyLive)
    }

    @Test func subagentsStayUnderTheirInactiveParents() {
        var engine = SpeedEngine()
        let now = Self.base
        engine.setAgent(EngineAgent(id: "main", source: .claudeDesktop, project: "p", phase: .idle, lastLineMs: now - 1_200_000))
        engine.setAgent(EngineAgent(id: "sub", source: .claudeDesktop, project: "p", model: "m", phase: .generating,
                                    inFlightStartMs: now - 2000, lastLineMs: now - 2000, parentId: "main"))
        engine.setAgent(EngineAgent(id: "nested", source: .claudeDesktop, project: "p", phase: .tools, lastLineMs: now - 5000,
                                    parentId: "sub"))
        engine.setAgent(EngineAgent(id: "busy", source: .codex, project: "p", model: "m", phase: .generating,
                                    inFlightStartMs: now - 1000, lastLineMs: now - 1000))
        engine.setAgent(EngineAgent(id: "orphan", source: .codex, project: "p", phase: .tools, lastLineMs: now - 3000,
                                    parentId: "gone"))
        engine.upsert(Self.record("r1", agent: "busy", start: now - 10_000, end: now - 6000, output: 800), project: "p",
                      isCompletion: true, emitsEvents: false)
        engine.upsert(Self.record("r2", agent: "sub", start: now - 10_000, end: now - 6000, output: 200), project: "p",
                      isCompletion: true, emitsEvents: false)
        let output = engine.advance(nowMs: now, todayStartMs: now - 3_600_000, emitsEvents: false)
        #expect(output.agents.map(\.agent.id) == ["busy", "main", "sub", "nested", "orphan"])
        #expect(output.agents.map(\.parentId) == [nil, nil, "main", "sub", nil])
        #expect(output.agents[1].phase == .idle)
    }

    @Test func parentLinksCanBeReplacedAndLoopsStillList() {
        var engine = SpeedEngine()
        let now = Self.base
        engine.setAgent(EngineAgent(id: "a", source: .codex, project: "p", phase: .tools, lastLineMs: now - 1000, parentId: "b"))
        engine.setAgent(EngineAgent(id: "b", source: .codex, project: "p", phase: .tools, lastLineMs: now - 2000, parentId: "a"))
        let looped = engine.advance(nowMs: now, todayStartMs: now - 3_600_000, emitsEvents: false)
        #expect(Set(looped.agents.map(\.agent.id)) == ["a", "b"])
        #expect(looped.agents.filter { $0.parentId == nil }.count == 1)

        engine.setParents(["b": "a"])
        let fixed = engine.advance(nowMs: now, todayStartMs: now - 3_600_000, emitsEvents: false)
        #expect(fixed.agents.map(\.agent.id) == ["a", "b"])
        #expect(fixed.agents.map(\.parentId) == [nil, "a"])
    }

    @Test func historyHasThreeHundredBucketsEndingNow() {
        var engine = SpeedEngine()
        let output = engine.advance(nowMs: Self.base + 1500, todayStartMs: Self.base, emitsEvents: false)
        #expect(output.history.count == 300)
        #expect(output.history.last?.time == Date(timeIntervalSince1970: TimeInterval(Self.base / 1000 + 1)))
        #expect(output.history.first?.time == Date(timeIntervalSince1970: TimeInterval(Self.base / 1000 - 298)))
    }

    @Test func historyEstimatesStartAfterTheAgentsLatestResponse() {
        var engine = SpeedEngine()
        let now = Self.base + 10_000
        engine.setAgent(EngineAgent(id: "a1", source: .claudeCode, project: "p", phase: .generating,
                                    inFlightStartMs: Self.base, lastLineMs: Self.base + 6000))
        engine.upsert(Self.record("r", agent: "a1", start: Self.base, end: Self.base + 6000, output: 300), project: "p",
                      isCompletion: true, emitsEvents: false)
        let output = engine.advance(nowMs: now, todayStartMs: Self.base - 3_600_000, emitsEvents: false)
        let estimated = output.history.filter { $0.estimated.output > 0 }.map { Int64($0.time.timeIntervalSince1970) }
        #expect(estimated.first == (Self.base + 6000) / 1000)
        #expect(output.history.last?.estimated.output == 0)
    }

    @Test func unfinalizedResponsesAreEstimatedNotMeasured() {
        var engine = SpeedEngine()
        let today = Self.base - 3_600_000
        engine.upsert(Self.record("ref", agent: "a1", start: Self.base, end: Self.base + 4000, output: 200), project: "p",
                      isCompletion: true, emitsEvents: false)
        var snapshot = Self.record("snap", agent: "a1", start: Self.base + 5000, end: Self.base + 7000, output: 8)
        snapshot.isFinal = false
        engine.upsert(snapshot, project: "p", isCompletion: true, emitsEvents: false)
        let output = engine.advance(nowMs: Self.base + 8000, todayStartMs: today, emitsEvents: false)
        let second = { (ms: Int64) in output.history.first { Int64($0.time.timeIntervalSince1970) == ms / 1000 } }
        #expect(second(Self.base + 5000)?.measured.output == 0)
        #expect(second(Self.base + 5000)?.estimated.output == 50)
        #expect(output.unfinalizedToday == 1)
        #expect(output.today.output == 208)
        #expect(output.averageToday == 50)
        #expect(output.agents.isEmpty || output.agents.first?.recentSpeed == 50)
    }

    // MARK: Resting rows (DESIGN 2c)

    static func root(_ id: String, _ source: SourceKind = .claudeCode, line: Int64, host: String = RemoteHost.localId,
                     parent: String? = nil, subagent: Bool = false) -> EngineAgent {
        var agent = EngineAgent(id: id, source: source, project: "p-\(id)", isSubagent: subagent, lastLineMs: line,
                                parentId: parent)
        agent.host = host
        return agent
    }

    static let today = base - 3_600_000
    /// Past the agents list's ten minutes for lines at `base`: nothing is listed (METRICS 6.7).
    static let restingNow = base + SpeedEngine.agentListWindowMs + 60_000

    @Test func restingAgentsAreEachCellsLatestFiveRootsOfTheDay() {
        var engine = SpeedEngine()
        for index in 0..<7 { engine.setAgent(Self.root("c\(index)", line: Self.base + Int64(index) * 1000)) }
        engine.setAgent(Self.root("a-tie", .codex, line: Self.base + 500))
        engine.setAgent(Self.root("B-tie", .codex, line: Self.base + 500))
        engine.setAgent(Self.root("x-yesterday", .codex, line: Self.today - 1))
        engine.setAgent(Self.root("c6-sub", line: Self.base + 9000, parent: "c6", subagent: true))
        engine.setAgent(Self.root("c-marked", line: Self.base + 9100, subagent: true))
        engine.setAgent(Self.root("c-linked", line: Self.base + 9200, parent: "c0"))
        engine.setAgent(Self.root("c-orphan", line: Self.base + 9300, parent: "untracked"))
        let output = engine.advance(nowMs: Self.restingNow, todayStartMs: Self.today, emitsEvents: false)
        #expect(output.agents.isEmpty)
        // Latest line first, then id (ordinal: "B" before "a"); five per cell, sub-agents and yesterday's left out.
        #expect(output.restingAgents.map(\.agent.id) == ["c-orphan", "c6", "c5", "c4", "c3", "B-tie", "a-tie"])
        #expect(output.restingAgents.allSatisfy {
            $0.phase == .idle && $0.live == .zero && $0.parentId == nil && $0.signals == WorkSignals.none && $0.recentSpeed == nil
        })
        let again = engine.advance(nowMs: Self.restingNow + 500, todayStartMs: Self.today, emitsEvents: false)
        #expect(again.restingAgents == output.restingAgents)
    }

    @Test func restingAgentsLeaveAtTheDayChange() {
        var engine = SpeedEngine()
        engine.setAgent(Self.root("c1", line: Self.base))
        let before = engine.advance(nowMs: Self.restingNow, todayStartMs: Self.today, emitsEvents: false)
        #expect(before.restingAgents.map(\.agent.id) == ["c1"])
        let tomorrow = Self.today + 86_400_000
        let after = engine.advance(nowMs: tomorrow + 1000, todayStartMs: tomorrow, emitsEvents: false)
        #expect(after.restingAgents.isEmpty)
    }

    @Test func aCellWithAListedAgentHasNoRestingAgentsUntilItRestsAgain() {
        var engine = SpeedEngine()
        engine.setAgent(Self.root("c1", line: Self.base))
        engine.setAgent(Self.root("x1", .codex, line: Self.base))
        _ = engine.advance(nowMs: Self.restingNow, todayStartMs: Self.today, emitsEvents: false)
        let now = Self.restingNow + 1000
        engine.setAgent(Self.root("c2", line: now - 1000))
        let busy = engine.advance(nowMs: now, todayStartMs: Self.today, emitsEvents: false)
        #expect(busy.agents.map(\.agent.id) == ["c2"])
        #expect(busy.restingAgents.map(\.agent.id) == ["x1"])
        for tick in 1...4 {
            var line = Self.root("c2", line: now + Int64(tick) * 500)
            line.phase = .generating
            engine.setAgent(line)
            let next = engine.advance(nowMs: now + Int64(tick) * 500, todayStartMs: Self.today, emitsEvents: false)
            #expect(next.restingAgents.map(\.agent.id) == ["x1"])
        }
        var done = Self.root("c2", line: now + 2000)
        done.phase = .idle
        engine.setAgent(done)
        let later = engine.advance(nowMs: now + 2000 + SpeedEngine.agentListWindowMs + 1,
                                   todayStartMs: Self.today, emitsEvents: false)
        #expect(later.agents.isEmpty)
        #expect(later.restingAgents.map(\.agent.id) == ["c2", "c1", "x1"])
    }

    @Test func restingAgentsFollowChangesRemovalsParentsAndHosts() {
        var engine = SpeedEngine()
        engine.setAgent(Self.root("c1", line: Self.base))
        engine.setAgent(Self.root("c2", line: Self.base + 1000))
        engine.setAgent(Self.root("r1", .codex, line: Self.base + 2000, host: "h2"))
        let first = engine.advance(nowMs: Self.restingNow, todayStartMs: Self.today, emitsEvents: false)
        #expect(first.restingAgents.map(\.agent.id) == ["r1", "c2", "c1"])

        var renamed = Self.root("c1", line: Self.base)
        renamed.project = "renamed"
        engine.setAgent(renamed)
        engine.removeAgent(id: "c2")
        engine.removeHost("h2")
        let second = engine.advance(nowMs: Self.restingNow + 1000, todayStartMs: Self.today, emitsEvents: false)
        #expect(second.restingAgents.map(\.agent.id) == ["c1"])
        #expect(second.restingAgents.first?.agent.project == "renamed")

        engine.setAgent(Self.root("c3", line: Self.base + 3000))
        engine.setParents(["c3": "c1"])
        let third = engine.advance(nowMs: Self.restingNow + 2000, todayStartMs: Self.today, emitsEvents: false)
        #expect(third.restingAgents.map(\.agent.id) == ["c1"])
        engine.setParents([:])
        let fourth = engine.advance(nowMs: Self.restingNow + 3000, todayStartMs: Self.today, emitsEvents: false)
        #expect(fourth.restingAgents.map(\.agent.id) == ["c3", "c1"])
    }

    @Test func restingAgentsKeepTheirRestingScoreUntilItsResponsesLeaveTheWindow() {
        var engine = SpeedEngine()
        engine.setAgent(Self.root("c1", line: Self.base + 6000))
        for index in 0..<3 {
            let start = Self.base + Int64(index * 2000)
            engine.upsert(Self.record("r\(index)", agent: "c1", start: start, end: start + 1500, output: 150),
                          project: "p", isCompletion: true, emitsEvents: false)
        }
        let rested = engine.advance(nowMs: Self.base + 12 * 60_000, todayStartMs: Self.today, emitsEvents: false)
        let row = rested.restingAgents.first
        #expect(row?.perf?.score != nil)
        #expect(row?.intelligence.score.form == .resting)
        #expect(row?.intelligence.score.agentId == "c1")

        let last = Self.base + 1500 + PerfEvaluation.windowMs
        let still = engine.advance(nowMs: last, todayStartMs: Self.today, emitsEvents: false)
        #expect(still.restingAgents.first?.intelligence.score.form == .resting)
        let expired = engine.advance(nowMs: last + 1, todayStartMs: Self.today, emitsEvents: false)
        #expect(expired.restingAgents.first?.perf?.n == 2)
        #expect(expired.restingAgents.first?.intelligence.score.form == PerfValueForm.none)
    }
}
