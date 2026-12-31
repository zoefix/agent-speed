import AppKit

/// The board's window (DESIGN 2c Interaction and window): borderless, non-activating and transparent like the orb
/// panel. It holds the board and its effects (`BoardStageView`) and is larger than the rounded square, so
/// `BoardWindowController` lets it take the pointer only over the board. Never main, and key only while keyboard
/// navigation is on and its rows take focus (DESIGN 12 *Keyboard*): then it joins the window cycle and accessibility
/// focus can reach it, but a click or a drag never makes it key and it never activates the app.
final class BoardPanel: NSPanel {
    /// Keyboard navigation is on and the board has rows that take focus.
    var keyboardFocusable = false {
        didSet {
            guard keyboardFocusable != oldValue else { return }
            applyCycle()
        }
    }

    /// The panel became key (true) or stopped being key.
    var onKeyChange: ((Bool) -> Void)?
    /// Every mouse move sent to the window. The window starts to take the mouse with the pointer already over the board,
    /// and a tracking area may not have seen it come in.
    var onMouseMoved: ((NSEvent) -> Void)?

    init() {
        super.init(
            contentRect: NSRect(x: 0, y: 0, width: 420, height: 420),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: true
        )
        backgroundColor = .clear
        isOpaque = false
        hasShadow = false
        hidesOnDeactivate = false
        isMovable = false
        isMovableByWindowBackground = false
        animationBehavior = .none
        isReleasedWhenClosed = false
        isExcludedFromWindowsMenu = true
        tabbingMode = .disallowed
        becomesKeyOnlyIfNeeded = true
        worksWhenModal = true
        canHide = false
        acceptsMouseMovedEvents = true
        ignoresMouseEvents = true
        setAccessibilitySubrole(.floatingWindow)
    }

    func apply(alwaysOnTop: Bool, allSpaces: Bool) {
        FloatingWindowSpaces.apply(to: self, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces, cycles: keyboardFocusable)
    }

    /// Out of the window cycle unless the keyboard can focus its rows.
    private func applyCycle() {
        var behavior = collectionBehavior
        if keyboardFocusable { behavior.remove(.ignoresCycle) } else { behavior.insert(.ignoresCycle) }
        if collectionBehavior != behavior { collectionBehavior = behavior }
    }

    override var canBecomeKey: Bool { keyboardFocusable }
    override var canBecomeMain: Bool { false }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .mouseMoved { onMouseMoved?(event) }
        super.sendEvent(event)
    }

    override func becomeKey() {
        super.becomeKey()
        onKeyChange?(true)
    }

    override func resignKey() {
        super.resignKey()
        onKeyChange?(false)
    }

    /// Placement is managed by `BoardWindowController`; AppKit must not nudge the frame.
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect {
        frameRect
    }
}
