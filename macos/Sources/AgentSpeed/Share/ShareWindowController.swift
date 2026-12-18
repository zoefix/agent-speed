import AgentSpeedCore
import AppKit
import SwiftUI

/// The single share window (SHARE 7). Reopening focuses it on the asked-for card; closing releases its views but keeps
/// the choices for next time.
@MainActor
final class ShareWindowController: NSObject, NSWindowDelegate {
    nonisolated static let defaultSize = NSSize(width: 760, height: 860)
    nonisolated static let minimumSize = NSSize(width: 600, height: 700)
    private static let autosaveName = "AgentSpeedShareWindow"

    private let model: AppModel
    private var window: NSWindow?
    private var titleLoop: ObservationLoop?
    private(set) var viewModel: ShareViewModel?

    init(model: AppModel) {
        self.model = model
    }

    func show(kind: ShareKind?) {
        let (window, viewModel) = ensureWindow()
        viewModel.isOpen = true
        if let kind { viewModel.select(kind: kind) }
        model.characters.refreshForList()
        if !window.isVisible, !window.setFrameUsingName(Self.autosaveName) {
            window.setContentSize(Self.defaultSize)
            window.center()
        }
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
        if !NSApp.isActive { window.orderFrontRegardless() }
    }

    func windowWillClose(_ notification: Notification) {
        viewModel?.isOpen = false
        guard let closing = notification.object as? NSWindow, closing === window else { return }
        DispatchQueue.main.async { [weak self, weak closing] in
            guard let self, let closing, self.window === closing, !closing.isVisible else { return }
            self.titleLoop?.cancel()
            self.titleLoop = nil
            closing.contentViewController = nil
            closing.delegate = nil
            self.window = nil
        }
    }

    private func ensureWindow() -> (NSWindow, ShareViewModel) {
        if let window, let viewModel { return (window, viewModel) }
        let viewModel = self.viewModel ?? ShareViewModel(
            store: model.history, l10n: model.l10n, cost: model.cost, characters: model.characters,
            accessibility: model.accessibility, storage: model.settings.storage
        )
        let host = NSHostingController(rootView: ShareStudioView(model: viewModel).appEnvironment(model))
        host.sizingOptions = []
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: Self.defaultSize),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: true)
        window.contentViewController = host
        window.setContentSize(Self.defaultSize)
        window.minSize = Self.minimumSize
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.tabbingMode = .disallowed
        window.collectionBehavior = [.moveToActiveSpace]
        window.delegate = self
        if !window.setFrameUsingName(Self.autosaveName) { window.center() }
        window.setFrameAutosaveName(Self.autosaveName)
        self.window = window
        self.viewModel = viewModel
        titleLoop = ObservationLoop { [weak self] in
            guard let self, let window = self.window else { return }
            let title = self.model.l10n("share.window.title")
            if window.title != title { window.title = title }
        }
        return (window, viewModel)
    }
}
