import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// Share cards (SHARE): the periods they cover, who wins, the numbers they print and the title draw.
@Suite("Share cards")
@MainActor
struct ShareCardTests {
    let today = DayKey("2026-12-18")!  // a Friday

    private func usage(_ day: String, _ source: SourceKind, input: Int = 0, output: Int, costUsd: Double,
                       models: [(String, Int, Double)] = []) -> DailyUsage {
        DailyUsage(day: day, source: source,
                   totals: TokenTotals(requests: 10, input: input, cachedInput: 0, cacheWriteInput: 0, output: output, reasoning: 0),
                   measuredOutput: output, measuredMs: Int64(output / 50 * 1000), unfinalized: 0, agents: 1, peak: nil,
                   models: models.map { ModelUsage(model: $0.0, requests: 5, output: $0.1, cost: CostTally(costMicroUsd: Int64($0.2 * 1e6))) },
                   cost: CostTally(costMicroUsd: Int64(costUsd * 1_000_000)))
    }

    // MARK: Periods

    @Test func weeksStartOnTheRegionsFirstWeekday() {
        let sunday = SharePeriods.period(.week, offset: 0, today: today, firstWeekday: 1, firstDay: nil)
        #expect(sunday.range.start.description == "2026-12-13" && sunday.range.end.description == "2026-12-19")
        let monday = SharePeriods.period(.week, offset: -1, today: today, firstWeekday: 2, firstDay: nil)
        #expect(monday.range.start.description == "2026-12-07" && monday.range.end.description == "2026-12-13")
        #expect(sunday.counted(today: today)?.count == 6)
    }

    @Test func monthsAndYearsStepAcrossYearEnds() {
        let month = SharePeriods.period(.month, offset: -12, today: today, firstWeekday: 1, firstDay: nil)
        #expect(month.range.start.description == "2025-12-01" && month.range.end.description == "2025-12-31")
        let february = SharePeriods.period(.month, offset: -10, today: today, firstWeekday: 1, firstDay: nil)
        #expect(february.range.end.description == "2026-02-28")
        let year = SharePeriods.period(.year, offset: -1, today: today, firstWeekday: 1, firstDay: nil)
        #expect(year.range.start.description == "2025-01-01" && year.range.end.description == "2025-12-31")
        #expect(SharePeriods.period(.day, offset: 3, today: today, firstWeekday: 1, firstDay: nil).range.start == today)
    }

    @Test func careerRunsFromTheFirstDayWithUsage() {
        let first = DayKey("2025-06-01")!
        let career = SharePeriods.period(.career, offset: -4, today: today, firstWeekday: 1, firstDay: first)
        #expect(career.range.start == first && career.range.end == today && career.offset == 0)
        let week = SharePeriods.period(.week, offset: 0, today: today, firstWeekday: 1, firstDay: DayKey("2026-12-15"))
        #expect(!SharePeriods.hasEarlier(week, firstDay: DayKey("2026-12-15")))
        #expect(SharePeriods.hasEarlier(week, firstDay: DayKey("2026-12-01")))
    }

    // MARK: Report

    @Test func championIsTheAgentWithTheHighestCostThenTokens() {
        let days = [
            usage("2026-12-17", .claudeCode, input: 9_000_000, output: 100_000, costUsd: 4),
            usage("2026-12-17", .codex, input: 100_000, output: 200_000, costUsd: 6),
            usage("2026-12-18", .codex, output: 50_000, costUsd: 1),
            usage("2026-12-01", .gemini, output: 999_999_999, costUsd: 999),  // outside the week
        ]
        let period = SharePeriods.period(.week, offset: 0, today: today, firstWeekday: 1, firstDay: nil)
        let report = ShareReportBuilder.build(days, period: period, today: today, prices: nil)
        #expect(report.tokens == 9_100_000 + 300_000 + 50_000)
        #expect(report.agents.map(\.source) == [.claudeCode, .codex])
        #expect(report.champion == .codex)
        #expect(report.activeDays == 2)
        #expect(report.agents.first { $0.source == .codex }?.activeDays == 2)

        let free = days.map { var day = $0; day.cost = CostTally(); return day }
        #expect(ShareReportBuilder.build(free, period: period, today: today, prices: nil).champion == .claudeCode)
    }

    @Test func vendorsRankByModelCost() {
        let days = [
            usage("2026-12-18", .opencode, output: 500, costUsd: 3,
                  models: [("kimi-k3", 400, 1), ("deepseek-v4", 100, 2)]),
            usage("2026-12-18", .codex, output: 500, costUsd: 0.5, models: [("gpt-6.1-sol", 500, 0.5)]),
        ]
        let period = SharePeriods.period(.day, offset: 0, today: today, firstWeekday: 1, firstDay: nil)
        let report = ShareReportBuilder.build(days, period: period, today: today, prices: nil)
        #expect(report.models.map(\.model) == ["deepseek-v4", "kimi-k3", "gpt-6.1-sol"])
        // Without a price table a model's vendor is its source's (CHARACTERS 7).
        #expect(report.vendors.first?.vendor == "openai")
        let agent = ShareReportBuilder.build(days, period: period, source: .opencode, today: today, prices: nil)
        #expect(agent.champion == .opencode && agent.agents.count == 1)
    }

    @Test func anEmptyPeriodHasNoChampion() {
        let period = SharePeriods.period(.month, offset: -1, today: today, firstWeekday: 1, firstDay: nil)
        let report = ShareReportBuilder.build([usage("2026-12-18", .codex, output: 5, costUsd: 1)], period: period, today: today, prices: nil)
        #expect(report.isEmpty && report.champion == nil)
    }

    // MARK: Numbers

    @Test func compactNumbersUseTheReadersUnits() {
        #expect(ShareNumbers.compact(682_010_849, language: .zhHant) == .init(number: "6.82", unit: "億"))
        #expect(ShareNumbers.compact(87_300_000, language: .zhHans) == .init(number: "8,730", unit: "万"))
        #expect(ShareNumbers.compact(99_995_000, language: .ja) == .init(number: "1.00", unit: "億"))
        #expect(ShareNumbers.compact(1_284_503_221, language: .en) == .init(number: "1.28", unit: "B"))
        #expect(ShareNumbers.compact(999_600, language: .en) == .init(number: "1.00", unit: "M"))
        #expect(ShareNumbers.compact(9_949, language: .zhHant) == .init(number: "9,949", unit: ""))
        #expect(ShareNumbers.compact(9_999, language: .zhHant) == .init(number: "1.00", unit: "萬"))
        #expect(ShareNumbers.compact(0, language: .en) == .init(number: "0", unit: ""))
        #expect(ShareNumbers.grouped(1_284_503_221) == "1,284,503,221")
    }

    // MARK: Titles

    @Test func bundledTitlesAreAPoolPerLanguage() throws {
        let pool = ShareTitlePool.bundled
        for language in AppLanguage.allCases {
            let titles = pool.pool(language)
            #expect(titles.count >= 400, "\(language): \(titles.count)")
            #expect(Set(titles.map(\.title)).count == titles.count, "\(language) repeats a title")
        }
        let spec = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("../../../spec/assets/share-titles.json").standardized
        let text = try String(contentsOf: spec, encoding: .utf8)
        #expect(ShareTitlesJSON.text + "\n" == text, "ShareTitlesJSON.swift is stale: run macos/scripts/sync-share-titles.py")
    }

    @Test func drawsDoNotRepeatWithinHalfThePool() throws {
        let titles = (0..<10).map { ShareTitle(title: "t\($0)", motto: "m\($0)") }
        let suite = "ShareCardTests.\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let deck = ShareTitleDeck(pool: ShareTitlePool(titles: [.en: titles]), storage: defaults)
        var drawn: [String] = []
        for _ in 0..<200 {
            drawn.append(try #require(deck.draw(.en)).title)
            #expect(Set(drawn.suffix(6)).count == min(drawn.count, 6), "a title came back within five draws")
        }
        // A language without a pool borrows English.
        #expect(deck.draw(.ja) != nil)
    }

    @Test func fileNamesAreSafe() {
        #expect(ShareExport.safeFileName("Agent Speed 週報 2026/12/13") == "Agent Speed 週報 2026-12-13")
        #expect(ShareExport.safeFileName("../..") == "-")
        #expect(ShareExport.safeFileName("") == "Agent Speed")
    }
}
