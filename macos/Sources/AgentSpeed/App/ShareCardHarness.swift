#if DEBUG
import AgentSpeedCore
import AppKit
import SwiftUI

/// The `share` screenshot group (`AGENT_SPEED_SCREENS=share`): every kind of share card exported exactly as the window
/// exports it, in each language (`AGENT_SPEED_SHARE_LANGUAGES`, default all four), from sample history of 500 days,
/// with the characters installed on this Mac; then the share window itself, light and dark
/// (`AGENT_SPEED_SHARE_HOLD` keeps it open to try by hand).
@MainActor
enum ShareCardHarness {
    static func run(model: AppModel, into directory: URL) async {
        // A debug binary has no bundle icon; the footer shows the real one.
        let icon = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("../../../../assets/icon/icon-1024.png").standardized
        if let image = NSImage(contentsOf: icon) { NSApp.applicationIconImage = image }
        let calendar = HistoryDates.calendar
        let days = PreviewHistory.days(endingAt: Date(), count: 500, calendar: calendar)
        model.history.publish(state: .ready(updatedAt: Date()), days: days)
        let languages = ProcessInfo.processInfo.environment["AGENT_SPEED_SHARE_LANGUAGES"]?
            .split(separator: ",").compactMap { AppLanguage(rawValue: String($0)) } ?? AppLanguage.allCases
        let viewModel = ShareViewModel(store: model.history, l10n: model.l10n, cost: model.cost, characters: model.characters,
                                       accessibility: model.accessibility, storage: model.settings.storage)
        for language in languages {
            let preference = LanguagePreference(rawValue: language.rawValue) ?? .system
            model.settings.language = preference
            model.l10n.apply(preference)
            await settle(viewModel)
            for kind in ShareKind.allCases {
                viewModel.select(kind: kind)
                await settle(viewModel)
                write(viewModel, name: "share-\(language.rawValue)-\(kind.rawValue)", into: directory)
            }
            if let agent = viewModel.careerAgents.first {
                viewModel.select(careerSource: agent)
                await settle(viewModel)
                write(viewModel, name: "share-\(language.rawValue)-career-\(agent.rawValue)", into: directory)
                viewModel.select(careerSource: nil)
            }
        }
        // One vendor at a time, to see each character's light: Codex's sample days relabelled.
        let base = days.filter { $0.source == .codex }
        for (source, modelId) in [(SourceKind.codex, "gpt-6.1-sol"), (.kimi, "kimi-k3"), (.deepseek, "deepseek-v4"), (.gemini, "gemini-3-pro")] {
            let relabelled = base.map { day -> DailyUsage in
                var day = day
                day.source = source
                day.models = day.models.map { var usage = $0; usage.model = modelId; return usage }
                return day
            }
            viewModel.select(kind: .month)
            model.history.publish(state: .ready(updatedAt: Date()), days: relabelled)
            await settle(viewModel)
            write(viewModel, name: "share-vendor-\(source.rawValue)", into: directory)
        }
        model.history.publish(state: .ready(updatedAt: Date()), days: days)
        viewModel.select(kind: .week)
        let host = NSHostingController(rootView: ShareStudioView(model: viewModel).appEnvironment(model))
        host.sizingOptions = []
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: ShareWindowController.defaultSize),
                              styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        window.contentViewController = host
        window.setContentSize(ShareWindowController.defaultSize)
        window.title = model.l10n("share.window.title")
        window.ignoresMouseEvents = true
        window.center()
        for dark in [false, true] {
            NSApp.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
            await ScreenshotHarness.bringForward(window)
            try? await Task.sleep(for: .seconds(1.2))
            ScreenshotHarness.capture(window, "share-window", dark: dark, into: directory)
        }
        // `AGENT_SPEED_SHARE_HOLD=<seconds>`: then leaves the window open and clickable, to try its controls.
        if let hold = ProcessInfo.processInfo.environment["AGENT_SPEED_SHARE_HOLD"].flatMap(Double.init) {
            window.ignoresMouseEvents = false
            NSApp.activate()
            window.makeKeyAndOrderFront(nil)
            try? await Task.sleep(for: .seconds(hold))
        }
        window.orderOut(nil)
    }

    /// Lets the observation loop rebuild the card and any character download finish.
    private static func settle(_ viewModel: ShareViewModel) async {
        try? await Task.sleep(for: .milliseconds(150))
        for _ in 0..<300 {
            guard case .downloading = viewModel.character else { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
    }

    private static func write(_ viewModel: ShareViewModel, name: String, into directory: URL) {
        guard let image = viewModel.renderImage(), let data = ShareExport.png(image) else {
            FileHandle.standardError.write(Data("share \(name): no image\n".utf8))
            return
        }
        try? data.write(to: directory.appendingPathComponent("\(name).png"))
    }
}

#endif
