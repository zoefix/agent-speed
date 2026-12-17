import AppKit
import SwiftUI

/// The native settings window: toolbar tabs, one grouped form per pane, sized to the selected pane.
@MainActor
final class SettingsWindowController: NSObject, NSWindowDelegate {
    private static let lastPaneKey = "settings.lastPane"

    private let model: AppModel
    private var window: SettingsWindow?
    private var tabs: SettingsTabViewController?
    private var lastTopLeft: NSPoint?
    private var activationObserver: NSObjectProtocol?

    init(model: AppModel) {
        self.model = model
        super.init()
        activationObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.window?.isVisible == true else { return }
                self.model.launchAtLogin.refresh()
            }
        }
    }

    /// Shows the window on `pane`, or on the last pane the user looked at when nil.
    func show(pane: SettingsPane?) {
        let (window, tabs) = ensureWindow()
        let target = pane ?? storedPane ?? .general
        model.launchAtLogin.refresh()
        tabs.select(target)
        if !window.isVisible {
            window.contentView?.layoutSubtreeIfNeeded()
            if let topLeft = lastTopLeft {
                // On its last display first, so the height fits that display.
                window.setFrameTopLeftPoint(topLeft)
                tabs.fitWindowToSelectedPane(animated: false)
            } else {
                tabs.fitWindowToSelectedPane(animated: false)
                window.center()
            }
        }
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
        if !NSApp.isActive { window.orderFrontRegardless() }
    }

    func windowWillClose(_ notification: Notification) {
        guard let closing = notification.object as? SettingsWindow, closing === window else { return }
        lastTopLeft = NSPoint(x: closing.frame.minX, y: closing.frame.maxY)
        // Release the SwiftUI tab hosting controllers once closed so hidden settings panes stop observing live snapshots.
        DispatchQueue.main.async { [weak self, weak closing] in
            guard let self, let closing, self.window === closing, !closing.isVisible else { return }
            self.tabs?.stop()
            closing.contentViewController = nil
            closing.delegate = nil
            self.tabs = nil
            self.window = nil
        }
    }

    private var storedPane: SettingsPane? {
        UserDefaults.standard.string(forKey: Self.lastPaneKey).flatMap(SettingsPane.init(rawValue:))
    }

    private func ensureWindow() -> (SettingsWindow, SettingsTabViewController) {
        if let window, let tabs { return (window, tabs) }
        let tabs = SettingsTabViewController(model: model)
        tabs.onSelect = { pane in
            UserDefaults.standard.set(pane.rawValue, forKey: Self.lastPaneKey)
        }
        tabs.select(storedPane ?? .general)

        let window = SettingsWindow(
            contentRect: NSRect(x: 0, y: 0, width: SettingsPaneView.width, height: 400),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: true
        )
        window.delegate = self
        window.contentViewController = tabs
        window.toolbarStyle = .preference
        window.titleVisibility = .visible
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.tabbingMode = .disallowed
        window.collectionBehavior = [.moveToActiveSpace, .fullScreenNone]
        window.onQuit = { [weak model] in model?.commands?.quit() }
        tabs.applyTitles()

        self.window = window
        self.tabs = tabs
        return (window, tabs)
    }
}
