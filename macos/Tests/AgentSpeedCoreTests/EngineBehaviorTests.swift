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

    @Test func recentAgentsRetainsTopFiveRootsPerBucketAfterTenMinuteWindow() {
        var engine = SpeedEngine()
        let today = Self.base - 3_600_000
        for index in 0..<7 {
            var agent = EngineAgent(id: "c\(index)", source: .claudeCode, project: "proj-\(index)")
            agent.lastLineMs = Self.base + Int64(index * 1000)
            agent.phase = .idle
            engine.setAgent(agent)
        }
        var child = EngineAgent(id: "c6-sub", source: .claudeCode, project: "proj-6")
        child.parentId = "c6"
        child.isSubagent = true
        child.lastLineMs = Self.base + 9000
        engine.setAgent(child)

        var codex = EngineAgent(id: "x1", source: .codex, project: "codex-proj")
        codex.lastLineMs = Self.base + 500
        engine.setAgent(codex)

        let idleNow = Self.base + SpeedEngine.agentListWindowMs + 60_000
        let first = engine.advance(nowMs: idleNow, todayStartMs: today, emitsEvents: false)
        #expect(first.agents.isEmpty)
        let claudeRecent = first.recentAgents.filter { $0.agent.source == .claudeCode }.map(\.agent.id)
        #expect(claudeRecent == ["c6", "c5", "c4", "c3", "c2"])
        #expect(first.recentAgents.contains { $0.agent.id == "x1" })
        #expect(!first.recentAgents.contains { $0.agent.id == "c6-sub" })
        #expect(first.recentAgents.allSatisfy { $0.phase == .idle && $0.live == .zero })

        // Repeated idle ticks reuse the cached list without drift.
        let second = engine.advance(nowMs: idleNow + 5000, todayStartMs: today, emitsEvents: false)
        #expect(second.recentAgents.map(\.agent.id) == first.recentAgents.map(\.agent.id))

        // Removing an agent invalidates the cache.
        engine.removeAgent(id: "c6")
        let afterRemove = engine.advance(nowMs: idleNow + 10_000, todayStartMs: today, emitsEvents: false)
        let afterClaude = afterRemove.recentAgents.filter { $0.agent.source == .claudeCode }.map(\.agent.id)
        #expect(afterClaude == ["c5", "c4", "c3", "c2", "c1"])
    }

    @Test func recentAgentsInvalidatesOnRemoveHostAndPerfExpiryAndLoops() {
        var engine = SpeedEngine()
        let today = Self.base - 3_600_000

        var local = EngineAgent(id: "local1", source: .claudeCode, project: "p-local")
        local.lastLineMs = Self.base + 6000
        engine.setAgent(local)
        for index in 0..<3 {
            let start = Self.base + Int64(index * 2000)
            engine.upsert(Self.record("r\(index)", agent: "local1", start: start, end: start + 1500, output: 150),
                          project: "p-local", isCompletion: true, emitsEvents: false)
        }

        var remote = EngineAgent(id: "remote1", source: .codex, project: "p-remote")
        remote.host = "h2"
        remote.lastLineMs = Self.base + 3000
        engine.setAgent(remote)

        // Two non-subagent nodes forming a parent cycle should not both disappear.
        var loopA = EngineAgent(id: "loopA", source: .gemini, project: "loop-a")
        loopA.lastLineMs = Self.base + 1000
        loopA.parentId = "loopB"
        var loopB = EngineAgent(id: "loopB", source: .gemini, project: "loop-b")
        loopB.lastLineMs = Self.base + 1500
        loopB.parentId = "loopA"
        engine.setAgent(loopA)
        engine.setAgent(loopB)

        // At 12 minutes after base: live list is empty, recentAgents includes local1 (with resting score), remote1, and loop nodes.
        let at12m = Self.base + 12 * 60_000
        let first = engine.advance(nowMs: at12m, todayStartMs: today, emitsEvents: false)
        #expect(first.agents.isEmpty)
        #expect(first.recentAgents.contains { $0.agent.id == "remote1" })
        #expect(first.recentAgents.contains { $0.agent.id == "loopB" })
        let localFirst = first.recentAgents.first { $0.agent.id == "local1" }
        #expect(localFirst?.perf?.score != nil)
        #expect(localFirst?.intelligence.score.form == .resting)
        #expect(localFirst?.signals == WorkSignals())

        // Removing the remote host drops its cached fallback agents immediately.
        engine.removeHost("h2")
        let afterHostRemoval = engine.advance(nowMs: at12m + 1000, todayStartMs: today, emitsEvents: false)
        #expect(!afterHostRemoval.recentAgents.contains { $0.agent.id == "remote1" })

        // Past the 30-minute perf evaluation window, cached perf score expires automatically even without new agent writes.
        let at35m = Self.base + 35 * 60_000
        let afterExpiry = engine.advance(nowMs: at35m, todayStartMs: today, emitsEvents: false)
        let localExpired = afterExpiry.recentAgents.first { $0.agent.id == "local1" }
        #expect(localExpired != nil)
        #expect(localExpired?.perf?.score == nil)
        #expect(localExpired?.intelligence.score.form == PerfValueForm.none)
    }

    @Test func recentAgentsHandlesLateParentArrivalUnlistedParentRemovalAndSubThresholdPerfExpiry() {
        var engine = SpeedEngine()
        let today = Self.base - 3_600_000

        // 1. Child arrives before its parent; once parent arrives, child is evicted from recentAgents.
        var lateChild = EngineAgent(id: "late-child", source: .claudeCode, project: "p")
        lateChild.parentId = "late-parent"
        lateChild.lastLineMs = Self.base + 5000
        engine.setAgent(lateChild)
        let beforeParent = engine.advance(nowMs: Self.base + 12 * 60_000, todayStartMs: today, emitsEvents: false)
        #expect(beforeParent.recentAgents.map(\.agent.id) == ["late-child"])

        var lateParent = EngineAgent(id: "late-parent", source: .claudeCode, project: "p")
        lateParent.lastLineMs = Self.base + 4000
        engine.setAgent(lateParent)
        let afterParent = engine.advance(nowMs: Self.base + 12 * 60_000 + 1000, todayStartMs: today, emitsEvents: false)
        #expect(afterParent.recentAgents.map(\.agent.id) == ["late-parent"])

        // 2. Removing an unlisted parent promotes its newer child into top-5.
        for index in 1...5 {
            var root = EngineAgent(id: "x\(index)", source: .codex, project: "codex-\(index)")
            root.lastLineMs = Self.base + Int64(10_000 + index * 1000)
            engine.setAgent(root)
        }
        var oldParent = EngineAgent(id: "x-old-parent", source: .codex, project: "codex-old")
        oldParent.lastLineMs = Self.base + 1000
        engine.setAgent(oldParent)
        var youngChild = EngineAgent(id: "x-young-child", source: .codex, project: "codex-child")
        youngChild.parentId = "x-old-parent"
        youngChild.lastLineMs = Self.base + 90_000
        engine.setAgent(youngChild)

        let beforeDelete = engine.advance(nowMs: Self.base + 12 * 60_000 + 2000, todayStartMs: today, emitsEvents: false)
        let codexBefore = beforeDelete.recentAgents.filter { $0.agent.source == .codex }.map(\.agent.id)
        #expect(codexBefore == ["x5", "x4", "x3", "x2", "x1"])

        engine.removeAgent(id: "x-old-parent")
        let afterDelete = engine.advance(nowMs: Self.base + 12 * 60_000 + 3000, todayStartMs: today, emitsEvents: false)
        let codexAfter = afterDelete.recentAgents.filter { $0.agent.source == .codex }.map(\.agent.id)
        #expect(codexAfter == ["x-young-child", "x5", "x4", "x3", "x2"])

        // 3. Fewer than 3 samples (score == nil, n == 1) still expire after 30 minutes without new writes.
        engine.upsert(Self.record("one", agent: "late-parent", start: Self.base, end: Self.base + 2000, output: 120),
                      project: "p", isCompletion: true, emitsEvents: false)
        let at12m = engine.advance(nowMs: Self.base + 12 * 60_000 + 4000, todayStartMs: today, emitsEvents: false)
        #expect(at12m.recentAgents.first { $0.agent.id == "late-parent" }?.perf?.n == 1)
        let at35m = engine.advance(nowMs: Self.base + 35 * 60_000, todayStartMs: today, emitsEvents: false)
        #expect(at35m.recentAgents.first { $0.agent.id == "late-parent" }?.perf?.n == 0)
    }
}
