import AppKit

/// Event-driven pointer tracking for a floating window: global monitors see the pointer while the panel ignores the
/// mouse (events go to other apps), local monitors while it is over our own windows. No timers, no polling. Presses
/// count too: a press another app received on the window means a move went unseen, and fixes the routing for the next.
@MainActor
final class OrbWindowPointerTracker {
    /// Pointer location in screen coordinates, and whether the event was a plain move (no button held).
    var onMove: ((NSPoint, Bool) -> Void)?

    /// True while another app is tracking a mouse drag, so the disc must not grab the pointer mid-drag.
    private(set) var isForeignDragActive = false

    private static let events: NSEvent.EventTypeMask = [
        .mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged, .leftMouseUp, .rightMouseUp,
        .leftMouseDown, .rightMouseDown, .otherMouseDown,
    ]

    nonisolated(unsafe) private var monitors: [Any] = []

    var isRunning: Bool { !monitors.isEmpty }

    func start() {
        guard monitors.isEmpty else { return }
        if let global = NSEvent.addGlobalMonitorForEvents(matching: Self.events, handler: { [weak self] event in
            MainActor.assumeIsolated { self?.handle(event, foreign: true) }
        }) {
            monitors.append(global)
        }
        if let local = NSEvent.addLocalMonitorForEvents(matching: Self.events, handler: { [weak self] event in
            MainActor.assumeIsolated { self?.handle(event, foreign: false) }
            return event
        }) {
            monitors.append(local)
        }
    }

    func stop() {
        monitors.forEach(NSEvent.removeMonitor)
        monitors.removeAll()
        isForeignDragActive = false
    }

    deinit {
        monitors.forEach(NSEvent.removeMonitor)
    }

    private func handle(_ event: NSEvent, foreign: Bool) {
        switch event.type {
        case .leftMouseDragged, .rightMouseDragged, .otherMouseDragged: isForeignDragActive = foreign
        case .mouseMoved, .leftMouseDown, .rightMouseDown, .otherMouseDown: isForeignDragActive = false
        default: isForeignDragActive = foreign && NSEvent.pressedMouseButtons != 0
        }
        if foreign, event.type == .rightMouseDown || event.type == .leftMouseDown {
            OrbWindowLog.debug("press in another app at \(OrbWindowLog.describe(NSEvent.mouseLocation))")
        }
        onMove?(NSEvent.mouseLocation, Self.isPlainMove(event.type, pressedButtons: NSEvent.pressedMouseButtons))
    }

    /// A move with no button held now. A move the window server sent before a press can reach a monitor just after
    /// it; with the button still down it is no sign of a lost mouse-up, so it must not end the drag that press began.
    nonisolated static func isPlainMove(_ type: NSEvent.EventType, pressedButtons: Int) -> Bool {
        type == .mouseMoved && pressedButtons == 0
    }
}

/// Calls back when a stretch ends in which the floating windows saw no pointer move. While any menu of the app tracks
/// (an orb's or a board's context menu, the menu bar menu) it takes every mouse event, and the click that closes it is
/// used up; a closing window may end a modal session (the remove confirmation) that hid the moves the same way. The
/// windows re-read the pointer then, so the next click on one the pointer now rests on reaches it.
@MainActor
final class PointerBlackoutMonitor {
    nonisolated(unsafe) private var tokens: [NSObjectProtocol] = []

    init(onEnd: @escaping @MainActor () -> Void) {
        let center = NotificationCenter.default
        tokens.append(center.addObserver(forName: NSMenu.didEndTrackingNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { onEnd() }
        })
        tokens.append(center.addObserver(forName: NSWindow.willCloseNotification, object: nil, queue: .main) { _ in
            DispatchQueue.main.async { MainActor.assumeIsolated { onEnd() } }
        })
    }

    deinit {
        tokens.forEach(NotificationCenter.default.removeObserver)
    }
}
