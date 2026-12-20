import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("MiniMax Code advisor calls")
struct MinimaxAdvisorTests {
    private typealias RuntimeDatabase = MinimaxSourceTests.RuntimeDatabase
    private let dayStart = MinimaxSourceTests.dayStart
    private let t0 = MinimaxSourceTests.t0

    private func call(_ id: String, _ details: String, name: String = "advisor", status: Int = 2) throws -> String {
        let result = #"{"tool_name":"\#(name)","details":\#(details)}"#
        let data = String(decoding: try JSONEncoder().encode(result), as: UTF8.self)
        return #"{"tool_call_result_data":\#(data),"tool_name":"\#(name)","tool_call_id":"\#(id)","tool_call_status":\#(status)}"#
    }

    private func review(_ details: String) throws -> String {
        let tool = try call("r", details, name: "advisor_review")
        return #"{"tool_calls":[\#(tool)],"kind":"advisor_review"}"#
    }

    @Test func stepConsultationsUseTheirOwnModelsAndEndAtTheRowTime() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s", updated: t0, model: "minimax/MiniMax-M3")
        try database.token("s", turn: "t", ts: t0, model: "minimax/MiniMax-M3.1-Flash")
        let cli = try call("cli", #"{"providerId":" custom_provider:team ","modelId":" org/check ","durationMs":760.9,"inputTokens":120,"outputTokens":6,"outcome":"advice"}"#)
        let desktop = try call("desktop", #"{"providerId":"minimax","modelId":"MiniMax-M4","durationMs":49324,"inputTokens":232649,"cacheReadTokens":896,"outputTokens":3052,"outcome":"advice"}"#)
        let end = t0 + 60_000
        try database.step("s", "m", turn: "t", at: end, tools: "[\(cli),\(desktop)]")
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        let update = source.seed(todayStartMs: dayStart, deduper: &deduper)
        let records = update.upserts.map(\.upsert.record)
        let id = database.path + "#s"
        #expect(records.map(\.key) == ["minimaxCode:m", "minimaxCode:m#cli", "minimaxCode:m#desktop"])
        #expect(records.first?.endMs == t0 + 800 && records.first?.firstMs == t0 + 500)
        #expect(records.dropFirst().first == ResponseRecord(
            key: "minimaxCode:m#cli", source: .minimaxCode, agentId: id, model: "org/check",
            startMs: end - 760, endMs: end, usage: TokenUsage(input: 120, output: 6), provider: "custom_provider:team"))
        #expect(records.last == ResponseRecord(
            key: "minimaxCode:m#desktop", source: .minimaxCode, agentId: id, model: "MiniMax-M4",
            startMs: end - 49_324, endMs: end, usage: TokenUsage(input: 232_649, cachedInput: 896, output: 3052),
            provider: "minimax"))
        let state = try #require(source.agentStates[id])
        #expect(state.model == "MiniMax-M3.1-Flash" && state.phase == .generating && state.inFlightStartMs == end)
        #expect(state.actions.actions.map(\.tool) == ["advisor", "advisor"])
        #expect(update.toolResults.map(\.afterUpserts) == [1, 1])
        #expect(state.actions.actions.allSatisfy {
            $0.model == "MiniMax-M3.1-Flash" && $0.callMs == t0 + 800 && $0.resultMs == end
        })
    }

    @Test func aLiveReviewChangesNeitherPhaseNorActions() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s", updated: t0)
        try database.user("s", "u", turn: "t", at: t0)
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        _ = source.seed(todayStartMs: dayStart, deduper: &deduper)
        let row = try review(#"{"modelId":" group/reviewer ","providerId":" ","inputTokens":20,"cacheReadTokens":30,"cacheWriteTokens":4,"outputTokens":3,"durationMs":1200,"steps":2}"#)
        try database.row("s", "m", role: "assistant", turn: "t", at: t0 + 3000, row)
        let update = source.poll(deduper: &deduper)
        let id = database.path + "#s"
        #expect(update.upserts.map(\.upsert.record) == [
            ResponseRecord(key: "minimaxCode:m#r", source: .minimaxCode, agentId: id, model: "group/reviewer",
                           startMs: t0 + 1800, endMs: t0 + 3000, usage: TokenUsage(input: 20, cachedInput: 20, output: 3))
        ])
        #expect(update.upserts.first?.upsert.isCompletion == true && update.upserts.first?.seeded == false)
        let state = try #require(source.agentStates[id])
        #expect(state.phase == .generating && state.inFlightStartMs == t0 && state.lastLineMs == t0 + 3000)
        #expect(state.model == "MiniMax-M4" && state.actions.actions.isEmpty && update.toolResults.isEmpty)
    }

    @Test func failedConsultationsCountOnlyWithUsageEvenWithoutDuration() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s", updated: t0)
        let timeout = try call("timeout", #"{"inputTokens":0,"outputTokens":0,"durationMs":900,"outcome":"timed_out"}"#, status: 3)
        let failed = try call("failed", #"{"modelId":" ","providerId":"minimax","inputTokens":25,"cacheReadTokens":10,"cacheWriteTokens":30,"outputTokens":1}"#, status: 3)
        try database.step("s", "m", turn: "t", at: t0, tools: "[\(timeout),\(failed)]")
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        let update = source.seed(todayStartMs: dayStart, deduper: &deduper)
        #expect(MinimaxSourceTests.keys(update) == ["minimaxCode:m", "minimaxCode:m#failed"])
        let record = try #require(update.upserts.last?.upsert.record)
        #expect(record.usage == TokenUsage(input: 25, cachedInput: 10, cacheWriteInput: 15, output: 1))
        #expect(record.startMs == nil && record.firstMs == nil && record.endMs == t0 && !record.isMeasured)
        #expect(record.model == nil && record.provider == nil, "no fallback to the session or step")
        #expect(update.toolResults.map { $0.completion.failed } == [true, true])
    }

    @Test func advisorKeysAreIndependentOfTheStepUsage() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s", updated: t0)
        let first = try call("a", #"{"outputTokens":1}"#)
        let other = try call("b", #"{"outputTokens":2}"#)
        let again = try call("a", #"{"outputTokens":3}"#)
        try database.step("s", "m", turn: "t", at: t0, input: 0, output: 0, tools: "[\(first),\(other),\(again)]")
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        _ = deduper.claim("minimaxCode:m#b", for: 1)
        let update = source.seed(todayStartMs: dayStart, deduper: &deduper)
        #expect(MinimaxSourceTests.keys(update) == ["minimaxCode:m#a", "minimaxCode:m#a"])
        #expect(update.upserts.map(\.upsert.isCompletion) == [true, false])
        #expect(update.upserts.map(\.upsert.record.usage.output) == [1, 3])
        #expect(source.agentStates[database.path + "#s"]?.actions.actions.isEmpty == true)
        let reread = source.seed(todayStartMs: dayStart, deduper: &deduper)
        #expect(reread.upserts.map(\.upsert.isCompletion) == [false, false])
    }

    @Test func liveAndHistoryUpdateTheSubagentReviewAndSkipItsForkCopy() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("main", updated: t0)
        try database.session("sub", updated: t0, parent: "main")
        let tool = try call("a", #"{"modelId":"helper","inputTokens":25,"cacheReadTokens":12,"cacheWriteTokens":7,"outputTokens":5}"#)
        for session in ["main", "sub"] {
            try database.step(session, "m", turn: "t", at: t0, tools: "[\(tool)]")
        }
        let row = try database.row("sub", "review", role: "assistant", turn: "t2", at: t0 + 1000,
                                   review(#"{"modelId":"reviewer","inputTokens":10,"outputTokens":11,"durationMs":900}"#))
        let configuration = MonitorConfiguration(enabledSources: [.minimaxCode], minimaxCodeRoot: home.file("data"))
        let now = t0 + 5000
        let monitor = TranscriptSession(configuration: configuration, clock: { now })
        func readToday() -> TokenTotals {
            _ = monitor.seed(todayStartMs: dayStart)
            return monitor.advance(nowMs: now, todayStartMs: dayStart, emitsEvents: false).output.today
        }
        var totals = TokenTotals(requests: 3, input: 1035, cachedInput: 12, cacheWriteInput: 7, output: 116)
        #expect(readToday() == totals)
        let child = database.path + "#sub"
        let perf = monitor.perfAgents()
        #expect(perf.parents[child] == database.path + "#main")
        #expect(perf.responses.filter { $0.agentId == child }.map(\.key) == ["minimaxCode:review#r"])
        #expect(monitor.sessionCounts(todayStartMs: dayStart)[.minimaxCode] == 1)
        #expect(monitor.minimax?.agentStates[child]?.actions.actions.isEmpty == true)
        let analyzer = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        let first = try analyzer.run(configuration: configuration, options: options)
        let day = try #require(analyzer.days(sources: [.minimaxCode]).first)
        #expect(first.sessionsAnalyzed == 2 && day.agents == 2 && day.totals == totals)
        #expect(day.measuredOutput == 111 && day.measuredMs == 1700)
        #expect(day.models.first { $0.model == "reviewer" }?.measuredMs == 900)
        let performance = try analyzer.perfRecords()
        let reviewer = try #require(performance.first { $0.model == "reviewer" }?.record)
        #expect(reviewer.n == 1 && reviewer.toolN == 0 && reviewer.latencyBins.reduce(0, +) == 0)
        #expect(performance.first { $0.model == "MiniMax-M4" }?.record.toolN == 1)
        let unchanged = try analyzer.run(configuration: configuration, options: options)
        #expect(unchanged.sessionsAnalyzed == 0)

        try database.replace(row, at: t0 + 2000,
                             review(#"{"modelId":"reviewer","inputTokens":10,"outputTokens":15,"durationMs":900}"#))
        try database.session("sub", updated: t0 + 2000, parent: "main")
        totals.output += 4
        #expect(readToday() == totals, "the same key updates usage without another request")
        let changed = try analyzer.run(configuration: configuration, options: options)
        #expect(changed.sessionsAnalyzed == 1 && analyzer.days(sources: [.minimaxCode]).first?.totals == totals)
    }

    @Test func historyRevisitsSessionsCachedBeforeAdvisorSupportOnce() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s", updated: t0)
        try database.row("s", "m", role: "assistant", turn: nil, at: t0, review(#"{"outputTokens":12}"#))
        let history = try HistoryDatabase.inMemory()
        let old = HistoryDatabase.Entry(id: nil, family: HistoryAnalyzer.minimaxFamily, size: 1,
                                        modified: Int64(bitPattern: KeyHash.fnv1a("1|1|0|0|\(t0)")),
                                        version: HistoryAnalyzer.analysisVersion, days: [:])
        try history.save([(database.path + "#s", old, [])])
        try history.setMeta("timeZone", HistoryTests.utc.identifier)
        let analyzer = try HistoryAnalyzer(database: history)
        let configuration = MonitorConfiguration(enabledSources: [.minimaxCode], minimaxCodeRoot: home.file("data"))
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        #expect(try analyzer.run(configuration: configuration, options: options).sessionsAnalyzed == 1)
        #expect(analyzer.days(sources: [.minimaxCode]).first?.totals.output == 12)
        #expect(try analyzer.run(configuration: configuration, options: options).sessionsAnalyzed == 0)
    }
}
