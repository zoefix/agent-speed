import AppKit

/// Levels and Spaces of the floating windows: the orbs, the boards and what belongs to them, such as name plates and
/// chips (DESIGN 2b, *Spaces*).
@MainActor
enum FloatingWindowSpaces {
    static func level(alwaysOnTop: Bool) -> NSWindow.Level {
        alwaysOnTop ? .floating : .normal
    }

    /// On: every Space, over full-screen apps too, and out of Mission Control. Off: one Space, like a document window.
    /// `managed` keeps it there: `transient`, the default above the normal level, floats in Spaces, and
    /// `moveToActiveSpace` lets anything that orders the window bring it to the user. `cycles`: the window cycle
    /// reaches it.
    static func behavior(allSpaces: Bool, cycles: Bool = false) -> NSWindow.CollectionBehavior {
        var behavior: NSWindow.CollectionBehavior = [.managed, .fullScreenNone]
        if allSpaces { behavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient] }
        if !cycles { behavior.insert(.ignoresCycle) }
        return behavior
    }

    static func apply(to window: NSWindow, alwaysOnTop: Bool, allSpaces: Bool, cycles: Bool = false) {
        let nextLevel = level(alwaysOnTop: alwaysOnTop)
        if window.level != nextLevel { window.level = nextLevel }
        let nextBehavior = behavior(allSpaces: allSpaces, cycles: cycles)
        if window.collectionBehavior != nextBehavior { window.collectionBehavior = nextBehavior }
    }

    /// Orders a window in with `order` on the Space the user is on. One that was ordered out may otherwise come back to
    /// the Space it was last on, so a window tied to one Space joins them all just while it is ordered in.
    static func orderIn(_ window: NSWindow, by order: @MainActor (NSWindow) -> Void) {
        let behavior = window.collectionBehavior
        guard !behavior.contains(.canJoinAllSpaces) else { return order(window) }
        window.collectionBehavior = behavior.union(.canJoinAllSpaces)
        order(window)
        window.collectionBehavior = behavior
    }

    static func orderFront(_ window: NSWindow) {
        orderIn(window) { $0.orderFrontRegardless() }
    }
}

extension NSWindow {
    /// On a Space some display shows now. `isOnActiveSpace` alone may speak only for the display the user works on.
    var isOnVisibleSpace: Bool { isOnActiveSpace || occlusionState.contains(.visible) }
}
