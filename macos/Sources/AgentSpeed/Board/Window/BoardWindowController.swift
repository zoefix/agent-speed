import AgentSpeedOrbModel
import AppKit

/// One floating board (DESIGN 2c): its window with the content layers and the effects above them, the effects driver,
/// the drag with magnetism and edge snapping shared with the orbs (boards and orbs avoid each other), the fade when idle
/// and tucking into a screen edge. The center is in screen points (AppKit, y up).
@MainActor
final class BoardWindowController {
    let panel = BoardPanel()
    let driver: BoardEffectsDriver
    let host: BoardHostView
    /// Hover and drag, for the fade when idle (the orbs' dimmer reads it).
    let interaction = OrbInteraction()
    /// The window is larger than the board, so it takes the pointer only while the pointer is over the board.
    let pointer = OrbWindowPointerTracker()
    private(set) var config: BoardConfig
    /// Faded when idle: the window at 45 % of the board's opacity.
    private(set) var isDimmed = false
    private(set) var center: CGPoint
    let tuck: EdgeTuck
    /// The edge the last drag chose to dock to; nil: none, the board's place tells.
    private(set) var tuckEdge: OrbDockedEdge?
    /// The live bar and the name of the board's edge handle.
    var handleReadingProvider: () -> EdgeHandleReading = { .idle }
    var handleLabelProvider: () -> String = { "" }
    /// Its score card or tooltip shows.
    var holdsCard: () -> Bool = { false }
    /// For the edge handle.
    var reduceTransparency = false {
        didSet { if reduceTransparency != oldValue { dressTuck() } }
    }
    var increaseContrast = false {
        didSet { if increaseContrast != oldValue { dressTuck() } }
    }
    var dark: Bool {
        didSet { if dark != oldValue { applyLook() } }
    }
    var reduceMotion = false {
        didSet {
            host.content.reduceMotion = reduceMotion
            driver.update { $0.setReduceMotion(reduceMotion) }
        }
    }
    /// The other floating windows (orbs and boards) for magnetism and placement.
    var obstacles: () -> [FloatingShape] = { [] }
    /// The board came to rest at a new center after a drag.
    var onMoved: ((CGPoint) -> Void)?
    var onContextMenu: ((NSEvent) -> Void)?
    /// The pointer left the board.
    var onPointerLeft: (() -> Void)?
    /// The board can no longer be seen (hidden, folded, covered or on another Space): what hangs on it goes too.
    var onConceal: (() -> Void)?
    /// A click (a press that never became a drag) at a point of the board (board points, y down).
    var onClick: ((CGPoint) -> Void)?
    /// Lays out the board's content; asked on `contentChanged()` while the board renders, and once when it renders
    /// again after being hidden or occluded (a board nobody sees lays out and rasterizes nothing).
    var contentProvider: (() -> [BoardContentItem])?
    /// The board can be seen, so content and effects are worth drawing.
    var isRendering: Bool { driver.canRender }
    /// Whether the system lets the board be seen now; tests supply their own.
    var canBeSeen: () -> Bool = { true }
    /// Keyboard navigation is on and the rows take focus: the panel may become key, the host takes the keys.
    var keyboardFocusable: Bool {
        get { panel.keyboardFocusable }
        set {
            guard newValue != panel.keyboardFocusable else { return }
            panel.keyboardFocusable = newValue
            host.keyboardFocusable = newValue
            panel.initialFirstResponder = newValue ? host : nil
        }
    }

    private let animator: OrbWindowAnimator
    private var visibility: OrbWindowVisibilityMonitor?
    private var drag: OrbDragSession?
    private var isTrackingMenu = false
    private var shown = false
    private var contentStale = true
    private var appliedOpacity: Double?
    /// What the way into or out of the edge handle leaves of the board's opacity.
    private var tuckShare: CGFloat = 1

    init(config: BoardConfig, center: CGPoint, dark: Bool, tuckClock: EdgeTuckClock = EdgeTuckSystemClock()) {
        self.config = config
        self.center = center
        self.dark = dark
        driver = BoardEffectsDriver(style: config.style, side: config.size.side)
        host = BoardHostView(warp: driver.warp.layer)
        animator = OrbWindowAnimator(center: center, diameter: CGFloat(config.size.side))
        tuck = EdgeTuck(window: panel, clock: tuckClock)
        panel.contentView = BoardStageView(board: host, effects: driver.overlay)
        animator.attach(to: host)
        animator.onChange = { [weak self] state in self?.place(at: state.center) }
        host.onHoverChange = { [weak self] hovered in self?.setHovered(hovered) }
        host.onMouseDown = { [weak self] _ in self?.beginDrag() }
        host.onMouseDragged = { [weak self] _ in self?.continueDrag() }
        host.onMouseUp = { [weak self] event in self?.endDrag(event) }
        host.onRightMouseDown = { [weak self] event in self?.showMenu(event) }
        panel.onMouseMoved = { [weak self] event in self?.host.mouseMoved(with: event) }
        pointer.onMove = { [weak self] _, isPlainMove in
            guard let self else { return }
            if isPlainMove, self.drag != nil { self.finishPendingDrag() }
            self.refreshPointer()
        }
        tuck.owner = self
        let visibility = OrbWindowVisibilityMonitor(window: panel)
        self.visibility = visibility
        canBeSeen = { [weak visibility] in visibility?.allowsVisibility ?? true }
        visibility.onChange = { [weak self] in self?.visibilityChanged() }
        applyLook()
        applyWindowOptions()
        place(at: center)
    }

    var side: CGFloat { CGFloat(config.size.side) }

    /// The board itself on screen; its window reaches past it for the effects.
    var frame: CGRect { panel.frame.insetBy(dx: BoardStageView.margin, dy: BoardStageView.margin) }

    var shape: FloatingShape {
        .board(center: center, side: side, corner: CGFloat(config.style.cornerRadius))
    }

    // MARK: Showing

    func show() {
        guard !shown else { return }
        shown = true
        place(at: center)
        setAlpha(windowAlpha, motion: nil)
        FloatingWindowSpaces.orderFront(panel)
        configureTuck()
        updateTracking()
        updateRendering()
    }

    func hide() {
        guard shown else { return }
        shown = false
        cancelDrag()
        setHovered(false)
        configureTuck()
        panel.orderOut(nil)
        updateTracking()
        updateRendering()
    }

    /// Out on the desktop or in its edge handle: other windows keep clear of its place.
    var holdsPlace: Bool { shown }

    /// A new board fades in where it was placed (DESIGN 2c `boards.add`, as a new orb appears).
    func fadeIn(duration: TimeInterval = 0.25) {
        let alpha = windowAlpha
        panel.alphaValue = 0
        NSAnimationContext.runAnimationGroup { context in
            context.duration = duration
            panel.animator().alphaValue = alpha
        }
    }

    func close() {
        hide()
        tuck.close()
        pointer.stop()
        animator.stop()
        driver.canRender = false
        panel.close()
    }

    /// Applies a changed configuration (style, size, sources, opacity, window toggles).
    func apply(_ newConfig: BoardConfig) {
        let old = config
        config = newConfig
        if newConfig.style != old.style || newConfig.size != old.size {
            driver.update { $0.setStyle(newConfig.style) }
            applyLook()
            if newConfig.size != old.size, newConfig.tuckAtEdge {
                keepDocked(from: CGFloat(old.size.side) / 2)
            } else {
                place(at: center)
            }
        }
        applyWindowOptions()
        if newConfig.visible != old.visible { newConfig.visible ? show() : hide() }
        configureTuck()
        updateRendering()
    }

    /// After a size change, a board that tucks stays docked to its edges, and so level with its handle.
    private func keepDocked(from oldHalf: CGFloat) {
        let target = animator.targetState.center
        let visible = visibleFrame(at: target)
        let resized = OrbSnap.resized(target, from: oldHalf, to: side / 2, in: visible)
        animator.setCenter(FloatingPlacement.resolveOverlap(shape.moved(to: resized), others: obstacles(), visible: visible))
    }

    func move(to target: CGPoint, animated: Bool, tuckEdge: OrbDockedEdge? = nil) {
        cancelDrag()
        self.tuckEdge = tuckEdge
        animator.animate(center: target, motion: animated ? (reduceMotion ? .reduced : .layout) : nil)
        configureTuck()
    }

    // MARK: Tuck into the edge

    /// Tells the tuck where the board rests and whether it may go there (DESIGN 2, *Tuck into the edge*). A click-through
    /// board never does: no pointer could bring it back.
    private func configureTuck() {
        tuck.update(place: tuckPlace, shown: shown)
    }

    private var tuckPlace: EdgeTuck.Place? {
        guard config.tuckAtEdge, !config.clickThrough else { return nil }
        let center = animator.targetState.center
        let visible = visibleFrame(at: center)
        guard let edge = EdgeTuckGeometry.edge(chosen: tuckEdge, center: center, half: side / 2, visible: visible) else { return nil }
        return EdgeTuck.Place(edge: edge, body: square(at: center), visible: visible)
    }

    private func dressTuck() {
        tuck.setWindow(alwaysOnTop: config.alwaysOnTop, allSpaces: config.allSpaces, opacity: CGFloat(config.opacity),
                       look: EdgeHandleLook(dark: dark, solid: reduceTransparency, increaseContrast: increaseContrast))
    }

    private func showMenu(_ event: NSEvent) {
        isTrackingMenu = true
        defer {
            isTrackingMenu = false
            refreshPointer()
        }
        onContextMenu?(event)
    }

    private func applyLook() {
        host.apply(style: config.style, side: side, dark: dark)
        driver.dark = dark
        driver.setBoard(side: Double(side), corner: CGFloat(config.style.cornerRadius))
        host.content.spring = .of(config.style)
        dressTuck()
    }

    private func applyWindowOptions() {
        panel.apply(alwaysOnTop: config.alwaysOnTop, allSpaces: config.allSpaces)
        dressTuck()
        if config.clickThrough { cancelDrag() }
        updateTracking()
        // Only a new opacity sets the alpha, so an unrelated change never cuts a fade short.
        if appliedOpacity != config.opacity {
            appliedOpacity = config.opacity
            setAlpha(windowAlpha, motion: nil)
        }
    }

    // MARK: Fade when idle

    private func setHovered(_ hovered: Bool) {
        guard interaction.isHovered != hovered else { return }
        interaction.isHovered = hovered
        if !hovered { onPointerLeft?() }
    }

    /// The board's opacity, × 45 % while it is faded when idle, × what its way into or out of its edge handle leaves.
    private var windowAlpha: CGFloat {
        CGFloat(min(max(config.opacity, 0), 1)) * (isDimmed ? IdleFade.alpha : 1) * tuckShare
    }

    /// Fades the board, its effects with it, to 45 % of its opacity or brings it back (DESIGN 2, 2c *Fade when idle*).
    func setDimmed(_ dimmed: Bool) {
        guard dimmed != isDimmed else { return }
        isDimmed = dimmed
        setAlpha(windowAlpha, motion: IdleFade.motion(dimming: dimmed, reduceMotion: reduceMotion))
    }

    /// The window at `alpha`, animated by the window server (no frames of the board's own), or at once.
    private func setAlpha(_ alpha: CGFloat, motion: IdleFade.Motion?) {
        guard let motion, motion.duration > 0, tuckShare == 1 else {
            if panel.alphaValue != alpha { panel.alphaValue = alpha }
            return
        }
        NSAnimationContext.runAnimationGroup { context in
            context.duration = motion.duration
            context.timingFunction = CAMediaTimingFunction(name: motion.timing)
            panel.animator().alphaValue = alpha
        }
    }

    /// The data behind the content changed (≤ 2 per second). `crossfade`: a live metrics switch changed (the hero
    /// crossfades, DESIGN 2c Live metrics).
    func contentChanged(animated: Bool = true, crossfade: Double? = nil) {
        guard isRendering, let contentProvider else {
            contentStale = true
            return
        }
        contentStale = false
        host.content.apply(contentProvider(), animated: animated, crossfade: crossfade)
    }

    private func updateRendering() {
        let seen = shown && panel.isVisible && config.visible && config.opacity > 0.01 && canBeSeen()
        let concealed = isRendering && !seen
        driver.canRender = seen
        if seen, contentStale { contentChanged(animated: false) }
        guard concealed else { return }
        setHovered(false)
        onConceal?()
    }

    /// The board was covered or uncovered, or the user went to another Space.
    func visibilityChanged() {
        updateRendering()
        refreshPointer()
    }

    /// The rounded square of a board centred on `point`, on whole points.
    private func square(at point: CGPoint) -> CGRect {
        CGRect(x: (point.x - side / 2).rounded(), y: (point.y - side / 2).rounded(), width: side, height: side)
    }

    private func place(at point: CGPoint) {
        center = point
        let frame = square(at: point).insetBy(dx: -BoardStageView.margin, dy: -BoardStageView.margin)
        if panel.frame != frame { panel.setFrame(frame, display: false) }
        panel.contentView?.frame = CGRect(origin: .zero, size: frame.size)
    }

    // MARK: Pointer

    /// The pointer on screen. Off-screen tests supply their own.
    var mouseLocation: () -> CGPoint = { NSEvent.mouseLocation }

    private var takesPointer: Bool { shown && !config.clickThrough && !tuck.isTucked }

    private func updateTracking() {
        if takesPointer { pointer.start() } else { pointer.stop() }
        refreshPointer()
    }

    private func refreshPointer() {
        updatePointer(at: mouseLocation())
    }

    /// Re-reads the pointer after a stretch in which no move reached the monitors (`PointerBlackoutMonitor`).
    func pointerMayHaveMoved() {
        refreshPointer()
    }

    /// Lets the window take the mouse only while the pointer is over the board; around it, where the effects reach, and
    /// everywhere on a click-through board, clicks go to what is behind.
    private func updatePointer(at location: CGPoint) {
        guard drag == nil else { return }
        let inside = takesPointer && canBeSeen() && !pointer.isForeignDragActive && host.contains(screenPoint: location)
        if panel.ignoresMouseEvents == inside { panel.ignoresMouseEvents = !inside }
        if !inside { setHovered(false) }
        tuck.pointerMoved(to: location)
        if interaction.isCalledOut != tuck.holdsPointer { interaction.isCalledOut = tuck.holdsPointer }
    }

    // MARK: Dragging

    var displays: () -> [OrbSnapScreen] = { NSScreen.screens.map(\.orbSnapScreen) }

    private func visibleFrame(at point: CGPoint) -> CGRect {
        let screen = displays().first { $0.frame.contains(point) } ?? (panel.screen ?? NSScreen.main)?.orbSnapScreen
        return screen?.visibleFrame ?? CGRect(x: 0, y: 0, width: 1440, height: 900)
    }

    private func beginDrag() {
        interaction.isDragging = true
        animator.freezeCenter()
        drag = OrbDragSession(pointer: mouseLocation(), center: animator.state.center)
    }

    private func cancelDrag() {
        guard drag != nil else { return }
        drag = nil
        interaction.isDragging = false
        refreshPointer()
    }

    private func continueDrag() {
        guard var session = drag, let raw = session.center(for: mouseLocation()) else { return }
        let half = side / 2
        let banded = OrbSnap.rubberBanded(raw, region: OrbSnap.dragRegion(screens: displays(), radius: half), radius: half)
        let result = FloatingMagnet.dragTarget(raw: banded, shape: shape.moved(to: banded), others: obstacles(),
                                               visible: visibleFrame(at: banded))
        animator.animate(center: result.target, motion: reduceMotion ? nil : .follow)
        session.record(result.target)
        drag = session
    }

    private func endDrag(_ event: NSEvent) {
        guard let session = drag else { return }
        defer { cancelDrag() }
        guard session.isMoving else {
            let local = host.convert(event.locationInWindow, from: nil)
            onClick?(CGPoint(x: local.x, y: side - local.y))
            return
        }
        release(velocity: session.releaseVelocity())
    }

    /// Ends a press whose mouse-up never came (a plain move arrived): a moved board settles from where it is.
    private func finishPendingDrag() {
        guard let session = drag else { return }
        if session.isMoving { release(velocity: .zero) }
        cancelDrag()
    }

    /// Settles the board where the drag left it: snapped to a screen edge, touching or clear of every other window.
    private func release(velocity: CGVector) {
        let current = animator.targetState.center
        let visible = visibleFrame(at: current)
        let target = FloatingMagnet.releaseTarget(raw: current, shape: shape.moved(to: current), others: obstacles(),
                                                  visible: visible)
        tuckEdge = EdgeTuckGeometry.chosenEdge(released: current, resting: target, half: side / 2, visible: visible)
        animator.animate(center: target, motion: reduceMotion ? .reduced : .snap, velocity: velocity)
        configureTuck()
        onMoved?(target)
    }
}

// MARK: - Tuck into the edge

extension BoardWindowController: EdgeTuckOwner {
    /// Dragged, under its menu, holding the keyboard focus, or with its score card or tooltip beside it.
    var staysOut: Bool { drag != nil || isTrackingMenu || panel.isKeyWindow || holdsCard() }

    func covers(_ point: CGPoint) -> Bool { host.contains(screenPoint: point) }

    func tuckChanged() {
        if tuck.isTucked { animator.finish() }
        updateTracking()
        updateRendering()
    }

    func setTuckAlpha(_ share: CGFloat) {
        guard share != tuckShare else { return }
        // A fade under way would go on writing its own values.
        tuckShare = share
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0
            panel.animator().alphaValue = windowAlpha
        }
    }

    var handleReading: EdgeHandleReading { handleReadingProvider() }
    var handleLabel: String { handleLabelProvider() }
    var accessibleContent: NSView { host }
}
