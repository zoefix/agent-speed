import AgentSpeedCore
import AgentSpeedOrbModel
import AppKit
import Foundation
import Testing
@testable import AgentSpeed

/// DESIGN 12, *Estimated thinking mark*: Qianwen Go's reasoning allocated by text length (METRICS 4.23) reads `≈` before
/// the thinking number on the score card, the orb, the board, the menu bar and the History table; counted reasoning and
/// every other number stay as they were.
@Suite("Estimated thinking mark")
@MainActor
struct EstimatedThinkingTests {
    static let zh = Localizer(preference: .zhHant)
    static let hans = Localizer(preference: .zhHans)

    /// 36 output tok/s with 5 estimated reasoning, beside Codex's 6.7 with 2 counted: the readouts show 7.0.
    static var mixed: IntelligenceSums {
        var sums = IntelligenceSums()
        sums.output = 128.0 / 3
        sums.thinking = 21.0 / 3
        sums.thinkingBase = sums.output
        sums.estimatedThinking = true
        return sums
    }

    static var counted: IntelligenceSums {
        var sums = mixed
        sums.thinking = 5
        sums.estimatedThinking = false
        return sums
    }

    @Test func theMarkGoesBeforeANumberThatDoesNotReadZero() {
        #expect(SpeedFormat.thinking(Self.mixed) == "≈7.0" && SpeedFormat.thinking(Self.counted) == "5.0")
        #expect(SpeedFormat.thinking(0.04, estimated: true) == "0.0" && SpeedFormat.thinking(0, estimated: true) == "0")
        #expect(SpeedFormat.thinking(8_880, estimated: true) == "≈8.88k")
        #expect(!OrbThinkingLine.readsZero("≈0.1"))
    }

    @Test func theCardMarksAnEstimatedThinkingRowOnly() throws {
        var input: [PerfComponentId: (measure: Double?, samples: Int)] = [:]
        for (id, measure) in [(PerfComponentId.T, 36.0), (.L, 120), (.R, 4.8), (.H, 0.6)] { input[id] = (measure, 3) }
        var components = PerfFormula.combine(source: .qianwenGo, measures: input).components
        func card(_ components: [PerfComponent]) -> [PerfCardText.Row] {
            let score = PerfCardScore(source: .qianwenGo, form: .live, shown: 900, provisional: true, n: 3, tools: 0,
                                      topCount: 1, baseline: nil, vsUsualPercent: nil, components: components,
                                      signals: .none)
            return PerfCardText.rows(score, PerfComponentId.cardOrder, Self.hans)
        }
        let native = card(components)
        let nativeR = try #require(native.first { $0.id == .R })
        #expect(nativeR.value == "4.8 tok/s" && nativeR.meaning == Self.hans(PerfComponentId.R.meaningKey))
        let index = try #require(components.firstIndex { $0.id == .R })
        components[index].estimated = true
        let marked = card(components)
        let row = try #require(marked.first { $0.id == .R })
        #expect(row.label == "思考速度" && row.value == "≈4.8 tok/s")
        #expect(row.meaning == Self.hans("perf.comp.reasoning.estimated") && row.meaning.contains("估算"))
        #expect(zip(native, marked).allSatisfy { $0.id == .R || $0 == $1 }, "no other row changes")
    }

    @Test func historyMarksQianwenGosPooledThinkingAlways() {
        var sums = PerfRecord()
        sums.n = 3
        sums.outputSum = 540
        sums.durationMsSum = 15000
        sums.reasonN = 3
        sums.reasonOutput = 72
        sums.reasonDurationMsSum = 15000
        func row(_ source: SourceKind) -> PerfHistoryRow {
            PerfHistoryRow(source: source, model: "qwen4-max", pooled: PerfPooled(sums, source: source), usual: nil, trend: [])
        }
        let qianwen = row(.qianwenGo), codex = row(.codex)
        #expect(PerfHistoryText.cell(qianwen, .component(.R), Self.hans) == "≈4.8 tok/s")
        #expect(PerfHistoryText.tooltip(qianwen, .component(.R), Self.hans) == Self.hans("perf.comp.reasoning.estimated"))
        #expect(PerfHistoryText.cell(qianwen, .component(.T), Self.hans) == PerfHistoryText.cell(codex, .component(.T), Self.hans))
        #expect(PerfHistoryText.cell(codex, .component(.R), Self.hans) == "4.8 tok/s")
        #expect(PerfHistoryText.tooltip(codex, .component(.R), Self.hans) != Self.hans("perf.comp.reasoning.estimated"))
        #expect(PerfHistoryText.listComponents(qianwen, Self.hans).contains("≈4.8 tok/s"))
        #expect(PerfHistoryText.partHint(qianwen, .R, Self.hans).contains("≈4.8 tok/s"))
        #expect(PerfHistoryText.copyText([qianwen], Self.hans).contains("≈4.8 tok/s"))
    }

    @Test func theMenuBarBoardAndOrbKeepTheMarkForAMixedWindow() {
        let bar = StatusItemIntelligence(Self.mixed, l10n: Self.zh)
        #expect(bar.thinking.number == "≈7.0" && bar.spoken.contains("≈7.0"))
        #expect(StatusItemIntelligence(Self.counted, l10n: Self.zh).thinking.number == "5.0")
        let wide = StatusItemIntelligence({ var sums = Self.mixed; sums.thinking = 8_880; return sums }(), l10n: Self.zh)
        #expect(wide.thinking.number == "≈8.88k" && wide.cell >= wide.numberWidth, "a longer text widens the cell")

        let tick = BoardMetricsTick.make(readouts: .all, intelligence: Self.mixed, agents: [], cost: .zero, costUnit: "",
                                         thinkingHidden: false)
        #expect(tick.thinking == "≈7.0")

        var rule = OrbLineQuietRule()
        rule.apply(score: .none, thinking: Self.mixed.thinking, estimated: true, generating: true, at: 10)
        #expect(rule.reading?.content == .intelligence(score: .none, thinking: "≈7.0"))
        #expect(rule.reading?.content.thinkingEstimated == true && rule.reading?.content.thinkingReadsZero == false)
        rule.apply(score: .none, thinking: 0, estimated: true, generating: true, at: 11)
        #expect(rule.reading?.content.thinkingReadsZero == true, "`0` never carries the mark, so the line still hides")
    }

    @Test func anEstimatedThinkingLineMakesRoomForItsMark() {
        for style in OrbStyleKind.allCases {
            let placement = OrbLinePlacement.of(style)
            for diameter in stride(from: CGFloat(64), through: 320, by: 2) {
                let t = placement.textSize(diameter: diameter)
                let plain = OrbLineMetrics.widest(size: t, language: .zhHant, unit: placement.thinkingUnit,
                                                  scoreScale: placement.scoreScale)
                let marked = OrbLineMetrics.widest(size: t, language: .zhHant, unit: placement.thinkingUnit,
                                                   scoreScale: placement.scoreScale, estimated: true)
                #expect(marked.intelligence == plain.intelligence && marked.thinking > plain.thinking, "\(style) \(diameter)")
                let fits = OrbLineMetrics.fits(placement, diameter: diameter, format: .intelligence, language: .zhHant)
                let fitsMarked = OrbLineMetrics.fits(placement, diameter: diameter, format: .intelligence, language: .zhHant,
                                                     estimated: true)
                #expect(fits || !fitsMarked, "\(style) \(diameter): the mark never makes a readout fit")
            }
        }
    }
}
