import AgentSpeedCore
import AgentSpeedOrbModel
import AppKit
import SwiftUI

/// `--render-previews` group `system` (DESIGN 15): the menu bar item with the system usage block beside the network
/// block at 7 %, 52 %, 93 % (red), 100 % and unknown, in Chinese and English on light and dark bars, every language's
/// width, the block among all the others and in value-only mode, Increase Contrast, the block's bitmap magnified to the
/// pixel; 選單列 with the switch on; the dashboard's System Usage section under the Network section (a busy minute,
/// just started, saturated, hovered) and the whole dashboard, light and dark; and every spoken text in
/// `system-words.txt`. A red hairline marks the item's end.
@MainActor
enum SystemUsagePreviews {
    struct Values {
        var name: String
        var cpu: Int?
        var memory: Int?
    }

    static let values: [Values] = [
        Values(name: "CPU 7% · RAM 52%", cpu: 7, memory: 52),
        Values(name: "CPU 52% · RAM 93% (red)", cpu: 52, memory: 93),
        Values(name: "CPU 93% (red) · RAM 52%", cpu: 93, memory: 52),
        Values(name: "CPU 89% · RAM 90% (red from 90)", cpu: 89, memory: 90),
        Values(name: "CPU 100% · RAM 100% (widest)", cpu: 100, memory: 100),
        Values(name: "just started: CPU –", cpu: nil, memory: 52),
        Values(name: "unknown: – –", cpu: nil, memory: nil),
    ]

    static func render(model: AppModel, into directory: URL) {
        let settings = model.settings
        let saved = (settings.language, settings.barTraffic, settings.barMode, settings.barSecondary,
                     settings.barIntelligence, settings.barQuota, settings.barSystemUsage, settings.trafficEnabled)
        defer {
            settings.language = saved.0
            model.l10n.apply(saved.0)
            settings.barTraffic = saved.1
            settings.barMode = saved.2
            settings.barSecondary = saved.3
            settings.barIntelligence = saved.4
            settings.barQuota = saved.5
            settings.barSystemUsage = saved.6
            settings.trafficEnabled = saved.7
            model.systemUsage.publish(SystemUsagePreviewData.busyMinute())
        }
        settings.trafficEnabled = true
        TrafficPreviewData.publish(into: model.traffic)
        settings.barMode = .glyphValue
        settings.barSecondary = false
        settings.barIntelligence = false
        settings.barQuota = nil
        settings.barTraffic = .machine
        settings.barSystemUsage = true
        prepareBar(model)
        var words: [String] = []
        for language in [LanguagePreference.zhHant, .en] {
            apply(language, model)
            for dark in [false, true] {
                let rows = values.map { item(model, $0, dark: dark) }
                SurfacePreviews.writeColumn(rows, to: directory.appendingPathComponent("system-bar-\(language.rawValue)-\(dark ? "dark" : "light").png"))
            }
        }
        // Every language: the block's width depends on the language alone.
        for dark in [false, true] {
            var rows: [NSImage] = []
            for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
                apply(language, model)
                rows.append(item(model, values[0], dark: dark, caption: "\(language.rawValue) · \(values[0].name)"))
                rows.append(item(model, values[4], dark: dark, caption: "\(language.rawValue) · \(values[4].name)"))
                guard !dark else { continue }
                words.append("[\(language.rawValue)]")
                for value in values {
                    let state = state(model, value)
                    words.append("  \(value.name): \(state.system?.spoken ?? "")")
                }
            }
            SurfacePreviews.writeColumn(rows, to: directory.appendingPathComponent("system-bar-languages-\(dark ? "dark" : "light").png"))
        }
        apply(.zhHant, model)
        for dark in [false, true] {
            let scheme = dark ? "dark" : "light"
            SurfacePreviews.writeColumn(values.prefix(4).map { item(model, $0, dark: dark, increasedContrast: true) },
                                        to: directory.appendingPathComponent("system-bar-contrast-\(scheme).png"))
            SurfacePreviews.writeColumn(blocks(model, dark: dark), to: directory.appendingPathComponent("system-bar-blocks-\(scheme).png"))
            SurfacePreviews.writeColumn(pixels(model, dark: dark), to: directory.appendingPathComponent("system-bar-pixels-\(scheme).png"))
        }
        // The tooltip and the item's spoken value as StatusItemAccessibility builds them.
        model.systemUsage.publish(SystemUsagePreviewData.values(cpu: 14, memory: 52))
        let button = NSStatusBarButton(frame: .zero)
        let accessibility = StatusItemAccessibility(model: model, button: button)
        RunLoop.main.run(until: Date().addingTimeInterval(0.05))
        accessibility.cancel()
        words.append("[item, zh-Hant] value: \(button.accessibilityValue() ?? "")")
        words.append("[item, zh-Hant] tooltip: \(button.toolTip ?? "")")

        model.systemUsage.publish(SystemUsagePreviewData.values(cpu: 14, memory: 52))
        for (language, dark) in [(LanguagePreference.zhHant, false), (.zhHant, true), (.en, false)] {
            apply(language, model)
            PreviewSnapshot.writeHosted(
                SettingsPaneView(pane: .menuBar, model: model).appEnvironment(model).environment(\.orbStillTime, Clock.now),
                dark: dark,
                to: directory.appendingPathComponent("system-settings-menuBar-\(language.rawValue)-\(dark ? "dark" : "light").png")
            )
        }
        settings.barSystemUsage = false
        apply(.zhHant, model)
        PreviewSnapshot.writeHosted(
            SettingsPaneView(pane: .menuBar, model: model).appEnvironment(model).environment(\.orbStillTime, Clock.now),
            dark: false, to: directory.appendingPathComponent("system-settings-menuBar-off-zh-Hant-light.png")
        )
        settings.barSystemUsage = true

        // The dashboard.
        PreviewRenderer.publish(model, speed: settings.redline * 0.3)
        TrafficPreviewData.publish(into: model.traffic)
        let sections: [(String, SystemUsageSnapshot, CGFloat?)] = [
            ("busy", SystemUsagePreviewData.busyMinute(), nil),
            ("started", SystemUsagePreviewData.justStarted(), nil),
            ("saturated", SystemUsagePreviewData.saturated(), nil),
            ("failed-read", SystemUsagePreviewData.busyMinute(failing: true), nil),
            ("hover", SystemUsagePreviewData.busyMinute(), 0.58),
            ("hover-edge", SystemUsagePreviewData.busyMinute(), 0.99),
        ]
        for (name, snapshot, pointer) in sections {
            model.systemUsage.publish(snapshot)
            for dark in [false, true] {
                section(model, pointer: pointer, dark: dark,
                        to: directory.appendingPathComponent("system-section-\(name)-\(dark ? "dark" : "light").png"))
            }
            if name == "busy" {
                words.append("[dashboard, zh-Hant] cpu: \(SystemUsageText.cpuColumn(snapshot, l10n: model.l10n))")
                words.append("[dashboard, zh-Hant] memory: \(SystemUsageText.memoryColumn(snapshot.memory, l10n: model.l10n))")
                words.append("[dashboard, zh-Hant] cpu chart: \(SystemUsageText.chart("system.a11y.cpuChart", values: snapshot.history.map(\.cpu), l10n: model.l10n))")
                words.append("[dashboard, zh-Hant] memory chart: \(SystemUsageText.chart("system.a11y.memoryChart", values: snapshot.history.map(\.memory), l10n: model.l10n))")
            }
        }
        for language in [LanguagePreference.en, .ja] {
            apply(language, model)
            model.systemUsage.publish(SystemUsagePreviewData.busyMinute())
            section(model, pointer: nil, dark: false,
                    to: directory.appendingPathComponent("system-section-busy-\(language.rawValue)-light.png"))
            let snapshot = model.systemUsage.snapshot
            words.append("[dashboard, \(language.rawValue)] cpu: \(SystemUsageText.cpuColumn(snapshot, l10n: model.l10n))")
            words.append("[dashboard, \(language.rawValue)] memory: \(SystemUsageText.memoryColumn(snapshot.memory, l10n: model.l10n))")
            words.append("[dashboard, \(language.rawValue)] cpu chart: \(SystemUsageText.chart("system.a11y.cpuChart", values: snapshot.history.map(\.cpu), l10n: model.l10n))")
        }
        apply(.zhHant, model)
        model.systemUsage.publish(SystemUsagePreviewData.busyMinute())
        for dark in [false, true] {
            PreviewSnapshot.writeHosted(
                DashboardView(model: model).appEnvironment(model).environment(\.orbStillTime, Clock.now),
                dark: dark, to: directory.appendingPathComponent("system-dashboard-\(dark ? "dark" : "light").png")
            )
        }
        try? words.joined(separator: "\n").write(to: directory.appendingPathComponent("system-words.txt"), atomically: true,
                                                 encoding: .utf8)
    }

    private static func apply(_ language: LanguagePreference, _ model: AppModel) {
        model.settings.language = language
        model.l10n.apply(language)
    }

    /// The Network section, then the System Usage section, as the dashboard stacks them.
    private static func section(_ model: AppModel, pointer: CGFloat?, dark: Bool, to url: URL) {
        PreviewSnapshot.writeHosted(
            VStack(alignment: .leading, spacing: 0) {
                TrafficSection(model: model)
                SectionDivider()
                SystemUsageSection(model: model)
                    .environment(\.previewChartPointer, pointer)
            }
            .padding(DashboardLayout.padding)
            .frame(width: DashboardController.width)
            .appEnvironment(model)
            .environment(\.orbStillTime, Clock.now),
            dark: dark, to: url
        )
    }

    /// A tok/s value, 性能 and a Codex quota, so every block can be shown beside this one.
    private static func prepareBar(_ model: AppModel) {
        var snapshot = PreviewData.snapshot(speed: 532, redline: model.settings.redline)
        snapshot.intelligence = IntelligenceBarPreviewData.scenarios[2].sums
        snapshot.agents = IntelligenceBarPreviewData.scenarios[2].agents
        model.store.publishLive(snapshot)
        model.settings.quotaCodex = true
        QuotaBarPreviews.scenarios[0].setup(model, QuotaController.nowMs())
        PreviewRenderer.snapGauge(model, to: 532, now: Clock.now - 3)
    }

    private static func state(_ model: AppModel, _ values: Values, increasedContrast: Bool = false) -> StatusItemState {
        model.systemUsage.publish(SystemUsagePreviewData.values(cpu: values.cpu, memory: values.memory))
        var state = StatusItemState(model: model, time: Clock.now)
        state.increasedContrast = increasedContrast
        return state
    }

    /// The item on a plain bar, three times its size, with a caption and the spoken words beside it.
    private static func item(_ model: AppModel, _ values: Values, dark: Bool, increasedContrast: Bool = false,
                             caption: String? = nil) -> NSImage {
        let state = state(model, values, increasedContrast: increasedContrast)
        let text = [caption ?? values.name, state.system?.spoken].compactMap { $0 }.joined(separator: "   ")
        let size = CGSize(width: 640, height: state.layout.height)
        let image = NSImage(size: size, flipped: true) { rect in
            (dark ? NSColor(white: 0.16, alpha: 1) : NSColor(white: 0.93, alpha: 1)).setFill()
            rect.fill()
            NSColor.systemRed.withAlphaComponent(0.35).setFill()
            CGRect(x: 10 + state.layout.length, y: 0, width: 1, height: rect.height).fill()
            NSAttributedString(string: text, attributes: [
                .font: NSFont.systemFont(ofSize: 7), .foregroundColor: NSColor(white: dark ? 0.6 : 0.4, alpha: 1),
            ]).draw(at: CGPoint(x: 10 + state.layout.length + 20, y: rect.height / 2 - 5))
            NSGraphicsContext.current?.cgContext.translateBy(x: 10, y: 0)
            StatusItemArtist.draw(state, dark: dark, in: CGRect(origin: .zero, size: CGSize(width: state.layout.length,
                                                                                          height: state.layout.height)))
            return true
        }
        let scale: CGFloat = 3
        return NSImage(size: CGSize(width: size.width * scale, height: size.height * scale), flipped: false) { rect in
            image.draw(in: rect)
            return true
        }
    }

    /// The block among the others: alone, after the network block, before 性能, every block, value only, glyph only.
    private static func blocks(_ model: AppModel, dark: Bool) -> [NSImage] {
        let settings = model.settings
        defer {
            settings.barTraffic = .machine
            settings.barIntelligence = false
            settings.barSecondary = false
            settings.barQuota = nil
            settings.barMode = .glyphValue
        }
        let combinations: [(String, BarTraffic, Bool, Bool, Bool, BarDisplayMode)] = [
            ("system alone", .off, false, false, false, .glyphValue),
            ("network + system", .machine, false, false, false, .glyphValue),
            ("system + 性能", .off, true, false, false, .glyphValue),
            ("network + system + 性能 + quota", .machine, true, false, true, .glyphValue),
            ("money + network + system + 性能 + quota", .machine, true, true, true, .glyphValue),
            ("value only: network + system", .machine, false, false, false, .value),
            ("glyph only: hidden", .machine, false, false, false, .glyph),
        ]
        var rows: [NSImage] = []
        for values in [values[0], values[1]] {
            for (name, traffic, intelligence, money, quota, mode) in combinations {
                settings.barTraffic = traffic
                settings.barIntelligence = intelligence
                settings.barSecondary = money
                settings.barQuota = quota ? .codex : nil
                settings.barMode = mode
                rows.append(item(model, values, dark: dark, caption: "\(name) · \(values.name)"))
            }
        }
        return rows
    }

    /// The block exactly as the menu bar gets it: the item's 2× bitmap and its 1× bitmap, cropped to the network and
    /// system blocks and magnified without smoothing (8× and 16×), so baselines and cells can be checked to the pixel.
    private static func pixels(_ model: AppModel, dark: Bool) -> [NSImage] {
        var rows: [NSImage] = []
        for values in [values[0], values[2], values[5]] {
            let state = state(model, values)
            let size = NSSize(width: state.layout.length, height: state.layout.height)
            let block = CGRect(x: state.layout.readoutX, y: 0, width: state.layout.trafficWidth + state.layout.systemWidth,
                               height: size.height)
            let factors: [(scale: CGFloat, zoom: CGFloat)] = [(2, 8), (1, 16)]
            let crops: [(image: CGImage, zoom: CGFloat)] = factors.compactMap { factor in
                guard let bitmap = StatusItemArtist.render(state, dark: dark, size: size, scale: factor.scale),
                      let crop = bitmap.cropping(to: CGRect(x: block.minX * factor.scale, y: 0, width: block.width * factor.scale,
                                                            height: size.height * factor.scale)) else { return nil }
                return (crop, factor.zoom)
            }
            var width: CGFloat = 0
            for crop in crops { width += CGFloat(crop.image.width) * crop.zoom + 16 }
            let height = size.height * 16
            rows.append(NSImage(size: CGSize(width: width, height: height), flipped: false) { rect in
                (dark ? NSColor(white: 0.16, alpha: 1) : NSColor(white: 0.93, alpha: 1)).setFill()
                rect.fill()
                guard let context = NSGraphicsContext.current?.cgContext else { return false }
                context.interpolationQuality = .none
                var x: CGFloat = 0
                for (crop, zoom) in crops {
                    let target = CGRect(x: x, y: 0, width: CGFloat(crop.width) * zoom, height: CGFloat(crop.height) * zoom)
                    context.draw(crop, in: target)
                    x = target.maxX + 16
                }
                return true
            })
        }
        return rows
    }
}
