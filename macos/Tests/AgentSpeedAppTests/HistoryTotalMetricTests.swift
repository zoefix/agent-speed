import Accessibility
import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// DESIGN 4b, item 3: the daily total tokens, input (cache reads and writes included) plus output, on the chart and in a
/// single day's breakdown.
@Suite("Usage History total tokens")
@MainActor
struct HistoryTotalMetricTests {
    static let today = DayKey(year: 2026, month: 10, day: 21)!
    static let yesterday = DayKey(year: 2026, month: 10, day: 20)!
    static let en = Localizer(preference: .en)
    static let zh = Localizer(preference: .zhHant)

    static func usage(_ day: String, _ source: SourceKind, input: Int, output: Int, models: [ModelUsage] = []) -> DailyUsage {
        DailyUsage(day: day, source: source,
                   totals: TokenTotals(requests: 2, input: input, cachedInput: input * 9 / 10, cacheWriteInput: input / 40, output: output),
                   measuredOutput: output, measuredMs: 10_000, unfinalized: 0, agents: 1, peak: nil, models: models)
    }

    /// Codex writes the most, Claude Code reads the most, Gemini only reads.
    static let records = [
        usage("2026-10-20", .codex, input: 100_000, output: 9_000,
              models: [ModelUsage(model: "gpt-a", requests: 1, output: 6_000), ModelUsage(model: "gpt-b", requests: 1, output: 3_000)]),
        usage("2026-10-20", .claudeCode, input: 896_000, output: 4_000),
        usage("2026-10-20", .gemini, input: 50_000, output: 0),
        usage("2026-10-21", .codex, input: 30_000, output: 2_000),
        usage("2026-10-21", .claudeCode, input: 10_000, output: 500),
    ]

    static func content(_ metric: HistoryChartMetric, usage: [DailyUsage] = records, source: SourceKind? = nil,
                        range: HistoryRangeKind = .days7) -> HistoryContent {
        HistoryContent.build(usage: usage, source: source, rangeKind: range, customRange: nil, sort: HistorySort(), today: today,
                             l10n: en, costOptions: HistoryCostOptions(metric: metric))
    }

    static func day(_ key: DayKey) throws -> DaySummary {
        try #require(HistoryAggregator.daily(records, source: nil).first { $0.day == key })
    }

    @Test func theChoicesComeInTheOrderOfTheSpec() {
        #expect(HistoryChartMetric.allCases == [.output, .total, .cost, .traffic])
        #expect(HistoryChartMetric.allCases.map(\.titleKey)
            == ["history.chart.output", "history.chart.total", "history.chart.cost", "history.chart.traffic"])
        #expect(HistoryChartMetric.total.nameKey == "history.chart.total.hint")
        #expect(HistoryChartMetric.allCases.compactMap(\.hintKey) == ["history.chart.total.hint"])
        #expect(HistoryChartMetric.output.nameKey == HistoryChartMetric.output.titleKey)
        #expect(Self.zh("history.chart.total") == "每日總量")
        #expect(Self.zh("history.chart.total.hint") == "每日總 token（輸入含快取 + 輸出）")
    }

    @Test func anUnknownMetricIsTheOutput() {
        #expect(HistoryChartMetric(rawValue: "total") == .total)
        #expect(HistoryChartMetric(rawValue: "tokens") == nil)
        #expect(HistoryCostOptions().metric == .output)
    }

    @Test func aDaysTotalIsItsInputWithCacheAndItsOutput() throws {
        let day = try Self.day(Self.yesterday)
        #expect(day.input == 1_046_000 && day.output == 13_000)
        #expect(day.tokens == 1_059_000)
        #expect(day.value(.total) == 1_059_000)
        #expect(day.tokens(of: .claudeCode) == 900_000)
        #expect(day.tokens(of: .gemini) == 50_000)
        #expect(day.tokens(of: .pi) == 0)
        #expect(day.sources.reduce(0) { $0 + $1.tokens } == day.tokens)
    }

    /// SHARE 2 counts the same tokens (`TokenTotals.total`).
    @Test func theTotalIsWhatTheShareCardsCount() throws {
        let day = try Self.day(Self.yesterday)
        #expect(day.tokens == Self.records.filter { $0.day == "2026-10-20" }.reduce(0) { $0 + $1.totals.total })
    }

    @Test func barsStackByTotalLargestAtTheBottom() {
        let days = HistoryAggregator.daily(Self.records, source: nil)
        #expect(HistoryChartMath.stackOrder(days) == [.codex, .claudeCode])
        #expect(HistoryChartMath.stackOrder(days, metric: .total) == [.claudeCode, .codex, .gemini])

        let chart = Self.content(.total).chart
        #expect(chart.metric == .total && chart.stack == [.claudeCode, .codex, .gemini])
        let bar = chart.segments.filter { $0.day == Self.yesterday }
        #expect(bar.map(\.source) == [.claudeCode, .codex, .gemini])
        #expect(bar.map(\.value) == [900_000, 109_000, 50_000])
        #expect(bar.map(\.upper) == [900_000, 1_009_000, 1_059_000])
        #expect(chart.outputTicks.max >= 1_059_000)
    }

    @Test func oneSourceIsOneBarOfItsTotal() {
        let chart = Self.content(.total, source: .codex).chart
        #expect(chart.stack == [.codex] && chart.isSingleSource)
        #expect(chart.segments.map(\.value) == [109_000, 32_000])
    }

    @Test func theSpeedLineBelongsToTheOutputAlone() {
        #expect(Self.content(.output).chart.speeds.contains { $0 != nil })
        #expect(Self.content(.total).chart.speeds.allSatisfy { $0 == nil })
        #expect(Self.content(.total).chart.speedRuns.isEmpty)
    }

    @Test func theAxisReachesBillions() {
        func labels(_ total: Int) -> [String] {
            let chart = Self.content(.total, usage: [Self.usage("2026-10-21", .codex, input: total - 1_000, output: 1_000)]).chart
            return chart.axisValues.map(chart.leadingAxisLabel)
        }
        #expect(labels(900_000_000) == ["0", "250M", "500M", "750M", "1B"])
        #expect(labels(3_600_000_000) == ["0", "1B", "2B", "3B", "4B"])
        #expect(labels(128_000_000_000).last == "150B")
    }

    @Test func theCardsTheTableAndTheRowsStayTheSame() {
        let output = Self.content(.output), total = Self.content(.total)
        #expect(total.cards == output.cards)
        #expect(total.columns == output.columns)
        #expect(total.rows == output.rows)
        #expect(HistoryCSV.build(total.rows, source: nil) == HistoryCSV.build(output.rows, source: nil))
    }

    @Test func aDayBySourceIsSortedAndSizedByTheTotal() {
        let breakdown = HistoryBreakdown.build(Self.records, day: Self.yesterday, source: nil, metric: .total)
        #expect(breakdown.measure == .total)
        #expect(breakdown.items.map(\.subject) == [.source(.claudeCode), .source(.codex), .source(.gemini)])
        #expect(breakdown.items.map(\.tokens) == [900_000, 109_000, 50_000])
        #expect(breakdown.items.map(\.output) == [4_000, 9_000, 0])
        #expect(breakdown.items.first?.scale == 1)
        #expect(abs(breakdown.items[1].scale - 109.0 / 900) < 1e-9)
        #expect(abs(breakdown.items[0].share - 900.0 / 1_059) < 1e-9)
        #expect(abs(breakdown.items.reduce(0) { $0 + $1.share } - 1) < 1e-9)

        let byOutput = HistoryBreakdown.build(Self.records, day: Self.yesterday, source: nil)
        #expect(byOutput.items.map(\.subject) == [.source(.codex), .source(.claudeCode), .source(.gemini)])
    }

    @Test func equalTotalsFallBackToTheOutput() {
        let tied = [Self.usage("2026-10-20", .codex, input: 990, output: 10), Self.usage("2026-10-20", .claudeCode, input: 900, output: 100)]
        let items = HistoryBreakdown.build(tied, day: Self.yesterday, source: nil, metric: .total).items
        #expect(items.map(\.subject) == [.source(.claudeCode), .source(.codex)])
        #expect(items.map(\.share) == [0.5, 0.5])
    }

    /// The history keeps no input per model (METRICS 8): their total is unknown, never made up.
    @Test func aDayByModelKeepsTheOutput() {
        let total = HistoryBreakdown.build(Self.records, day: Self.yesterday, source: .codex, metric: .total)
        #expect(total.metric == .total && total.measure == .output)
        #expect(total.items == HistoryBreakdown.build(Self.records, day: Self.yesterday, source: .codex).items)
        #expect(total.items.allSatisfy { $0.tokens == nil })
    }

    @Test func theSpokenTextsLeadWithTheTotal() throws {
        let day = try Self.day(Self.yesterday)
        #expect(HistoryText.accessible(day, today: Self.today, total: true, Self.en)
            .contains("Total: 1,059,000, Input (incl. cache): 1,046,000, Output: 13,000"))
        #expect(!HistoryText.accessible(day, today: Self.today, Self.en).contains("Total"))

        let source = try #require(HistoryBreakdown.build(Self.records, day: Self.yesterday, source: nil, metric: .total).items.first)
        #expect(HistoryText.accessible(source, total: true, Self.en)
            .hasPrefix("Total: 900,000, Input (incl. cache): 896,000, Output: 4,000"))
        let model = try #require(HistoryBreakdown.build(Self.records, day: Self.yesterday, source: .codex, metric: .total).items.first)
        #expect(HistoryText.accessible(model, total: true, Self.en).hasPrefix("Output: 6,000"))
    }

    @Test func theAudioGraphsUseTheTotal() throws {
        let chart = HistoryChartDescriptor(chart: Self.content(.total).chart, l10n: Self.en)
        #expect(chart.title == "Daily total tokens (input incl. cache + output)")
        #expect(chart.outputTitle == "Total")
        #expect(chart.outputs.suffix(2) == [1_059_000, 42_500])
        #expect(chart.makeChartDescriptor().series.count == 1)
        #expect(HistoryChartDescriptor(chart: Self.content(.output).chart, l10n: Self.en).makeChartDescriptor().series.count == 2)

        let bySource = HistoryBreakdownDescriptor(
            breakdown: HistoryBreakdown.build(Self.records, day: Self.yesterday, source: nil, metric: .total), money: .usd, l10n: Self.en)
        #expect(bySource.outputTitle == "Total" && bySource.outputs == [900_000, 109_000, 50_000])
        let byModel = HistoryBreakdownDescriptor(
            breakdown: HistoryBreakdown.build(Self.records, day: Self.yesterday, source: .codex, metric: .total), money: .usd, l10n: Self.en)
        #expect(byModel.outputTitle == "Output" && byModel.outputs == [6_000, 3_000])
    }
}
