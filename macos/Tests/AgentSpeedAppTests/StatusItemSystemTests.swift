import AgentSpeedCore
import AppKit
import Foundation
import Testing
@testable import AgentSpeed

/// DESIGN 15: the menu bar system usage block (cells, colors, words, place among the blocks), its switch, when the
/// sampler runs, and the dashboard's words.
@Suite("System usage surfaces")
@MainActor
struct StatusItemSystemTests {
    private static func model() -> AppModel {
        _ = NSApplication.shared
        let suite = "StatusItemSystemTests.model.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite) ?? .standard
        defaults.removePersistentDomain(forName: suite)
        let model = AppModel(
            settings: AppSettings(defaults: defaults),
            updates: UpdateController(configuration: .current(environment: [:]), store: UpdateStore(defaults: defaults))
        )
        model.settings.language = .zhHant
        model.l10n.apply(.zhHant)
        model.settings.trafficEnabled = true
        model.settings.barMode = .glyphValue
        TrafficPreviewData.publish(into: model.traffic)
        return model
    }

    private static func block(_ cpu: Int?, _ memory: Int?, _ language: LanguagePreference = .zhHant) -> StatusItemSystem {
        StatusItemSystem(cpu: cpu, memory: memory, l10n: Localizer(preference: language))
    }

    // MARK: Block

    @Test func linesReadCpuOverMemoryWithTheirInks() {
        let block = Self.block(7, 52)
        #expect(block.cpu == .init(label: "CPU", number: "7%", ink: .number))
        #expect(block.memory == .init(label: "記憶體", number: "52%", ink: .number))
        #expect(Self.block(89, 90).cpu.ink == .number)
        #expect(Self.block(89, 90).memory.ink == .critical)
        #expect(Self.block(100, nil).cpu == .init(label: "CPU", number: "100%", ink: .critical))
        #expect(Self.block(100, nil).memory == .init(label: "記憶體", number: "–", ink: .unknown))
        #expect(Self.block(1, 1, .en).memory.label == "RAM")
        #expect(Self.block(1, 1, .ja).memory.label == "メモリ")
        #expect(Self.block(1, 1, .zhHans).memory.label == "内存")
    }

    @Test func theWidthDependsOnTheLanguageAlone() {
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let widths = [Self.block(7, 52, language), Self.block(100, 100, language), Self.block(nil, nil, language)].map(\.width)
            #expect(Set(widths).count == 1, "\(language)")
        }
        let font = StatusItemSystem.font
        func width(_ text: String) -> CGFloat { ceil((text as NSString).size(withAttributes: [.font: font]).width) }
        let block = Self.block(7, 52)
        #expect(block.labelCell == max(width("CPU"), width("記憶體")))
        #expect(block.numberCell == width("100%"))
        #expect(block.width == StatusItemSystem.gap + block.labelCell + StatusItemSystem.labelGap + block.numberCell)
        #expect(width("–") < block.numberCell)
    }

    @Test func colorsFollowTheOtherBlocks() {
        let block = Self.block(7, 52)
        for dark in [false, true] {
            let palette = StatusItemPalette(isDark: dark, increasedContrast: false)
            #expect(block.color(.number, palette: palette) == palette.primary.opacity(0.85))
            #expect(block.color(.unknown, palette: palette) == palette.secondary)
            #expect(block.color(.critical, palette: palette) == palette.critical)
            let contrast = StatusItemPalette(isDark: dark, increasedContrast: true)
            #expect(block.color(.number, palette: contrast) == contrast.primary)
            #expect(block.color(.critical, palette: contrast) == contrast.critical)
        }
    }

    @Test func spokenWordsReadUnknownAsAWord() {
        #expect(Self.block(14, 52).spoken == "CPU 使用率 14%，記憶體使用率 52%")
        #expect(Self.block(nil, 52).spoken == "CPU 使用率 未知，記憶體使用率 52%")
        #expect(Self.block(nil, nil, .en).spoken == "CPU unknown, memory unknown")
    }

    @Test func theBlockSitsRightAfterTheNetworkBlock() throws {
        let model = Self.model()
        model.systemUsage.publish(SystemUsageSnapshot(cpu: 14, memory: SystemUsagePreviewData.memory(52)))
        model.settings.barTraffic = .machine
        model.settings.barIntelligence = true
        let before = StatusItemState(model: model, time: 0)
        #expect(before.system == nil)
        model.settings.barSystemUsage = true
        let after = StatusItemState(model: model, time: 0)
        let system = try #require(after.system)
        let layout = after.layout
        #expect(abs(layout.length - before.layout.length - system.width) < 0.001)
        #expect(abs(layout.systemX - layout.readoutX - layout.trafficWidth) < 0.001)
        #expect(abs(layout.intelligenceX - layout.systemX - layout.systemWidth) < 0.001)
        #expect(abs(layout.length - StatusItemLayout.padding - layout.intelligenceX - layout.intelligenceWidth) < 0.001)
        // Values never change the item's width.
        model.systemUsage.publish(SystemUsageSnapshot(cpu: 100, memory: SystemUsagePreviewData.memory(100)))
        #expect(StatusItemState(model: model, time: 0).layout.length == layout.length)
        model.systemUsage.publish(.empty)
        #expect(StatusItemState(model: model, time: 0).layout.length == layout.length)
    }

    @Test func glyphOnlyHidesTheBlock() {
        let model = Self.model()
        model.settings.barSystemUsage = true
        #expect(StatusItemState(model: model, time: 0).system != nil)
        model.settings.barMode = .glyph
        #expect(StatusItemState(model: model, time: 0).system == nil)
        #expect(!StatusItemSystem.isShown(model.settings))
        model.settings.barMode = .value
        #expect(StatusItemState(model: model, time: 0).system != nil)
    }

    // MARK: Setting and sampling

    @Test func theSwitchIsOffByDefaultAndPersists() throws {
        let suite = "StatusItemSystemTests.\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        #expect(!AppSettings(defaults: defaults).barSystemUsage)
        AppSettings(defaults: defaults).barSystemUsage = true
        #expect(defaults.object(forKey: "barSystemUsage") as? Bool == true)
        #expect(AppSettings(defaults: defaults).barSystemUsage)
    }

    @Test func samplingRunsOnlyWhileTheBlockOrTheDashboardShows() async throws {
        let model = Self.model()
        let controller = SystemUsageController(model: model)
        controller.start()
        defer { controller.stop() }
        // Waits for the change on a busy runner too; the baseline's missing CPU is the sampler tests' (an injected
        // clock), since a slow runner can take the next read within any fixed wait here.
        func settle(until done: () -> Bool) async throws {
            for _ in 0..<250 where !done() { try await Task.sleep(for: .milliseconds(20)) }
        }
        #expect(model.systemUsage.snapshot == .empty)
        model.settings.barSystemUsage = true
        try await settle { model.systemUsage.snapshot.memory != nil }
        #expect(model.systemUsage.snapshot.memory != nil, "reads at once")
        model.settings.barMode = .glyph
        try await settle { model.systemUsage.snapshot == .empty }
        #expect(model.systemUsage.snapshot == .empty, "stopped, the history dropped")
        model.isDashboardShown = true
        try await settle { model.systemUsage.snapshot.logicalProcessors != nil }
        #expect(model.systemUsage.snapshot.logicalProcessors ?? 0 >= 1)
        model.isDashboardShown = false
        try await settle { model.systemUsage.snapshot == .empty }
        #expect(model.systemUsage.snapshot == .empty)
    }

    // MARK: Dashboard words

    @Test func dashboardWords() {
        let l10n = Localizer(preference: .zhHant)
        let memory = MemoryUsage(usedBytes: 17_824_114_278, totalBytes: 34_253_180_928, percent: 52)
        let snapshot = SystemUsageSnapshot(cpu: 14, memory: memory, logicalProcessors: 16)
        #expect(SystemUsageText.cpuColumn(snapshot, l10n: l10n) == "CPU 使用率 14%，16 個邏輯處理器")
        #expect(SystemUsageText.memoryColumn(memory, l10n: l10n) == "記憶體使用率 52%，已用 16.6 GB，共 31.9 GB")
        let started = SystemUsageSnapshot(cpu: nil, memory: memory, logicalProcessors: 16)
        #expect(SystemUsageText.cpuColumn(started, l10n: l10n) == "CPU 未知")
        #expect(SystemUsageText.memoryColumn(nil, l10n: l10n) == "記憶體 未知")
        #expect(SystemUsageText.amount(memory, l10n: l10n) == "16.6 / 31.9 GB")
        #expect(SystemUsageText.amount(nil, l10n: l10n) == "–")
        #expect(SystemUsageText.logical(16, l10n: l10n) == "16 個邏輯處理器")
        #expect(SystemUsageText.chart("system.a11y.cpuChart", values: [nil, 10, 46, 5], l10n: l10n)
            == "過去一分鐘的 CPU 使用率：最高 46%，平均 20%")
        #expect(SystemUsageText.chart("system.a11y.memoryChart", values: [nil], l10n: l10n)
            == "過去一分鐘的記憶體使用率：最高 未知，平均 未知")
        // The average rounds half-up: 12.5 → 13.
        #expect(SystemUsageText.summary([12, 13])?.average == 13)
    }

    @Test func chartPlacesSamplesByTimeWithTheNewestAtTheRight() {
        let end = Date(timeIntervalSince1970: 1_800_000_000)
        let points = (0..<5).map { SystemUsageChart.Point(time: end.addingTimeInterval(Double($0 - 4)), value: $0 * 10) }
        #expect(SystemUsageChart.crosshairX(at: 156, width: 156, points: points) == 156)
        // Four seconds of history fill only the right fifteenth: a pointer at the left edge finds the oldest sample.
        #expect(SystemUsageChart.point(at: 0, width: 156, points: points)?.value == 0)
        let x = SystemUsageChart.crosshairX(at: 0, width: 156, points: points) ?? 0
        #expect(abs(x - 156 * (1 - 4.0 / 60)) < 0.001)
        #expect(SystemUsageChart.time(Calendar.current.date(bySettingHour: 9, minute: 5, second: 7, of: end) ?? end) == "09:05:07")
    }
}
