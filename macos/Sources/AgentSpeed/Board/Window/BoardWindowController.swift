import AgentSpeedOrbModel
import AppKit

/// One floating board (DESIGN 2c): its window with the content layers and the effects above them, the effects driver,
/// the drag with magnetism and edge snapping shared with the orbs (boards and orbs avoid each other), and the fade when
/// idle. The center is in screen points (AppKit, y up).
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
    private(set) var tuckEdge: OrbDockedEdge?
    let tuck = EdgeTuck()
    private var trackingMenu = false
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
    private var shown = false
    private var contentStale = true
    private var appliedOpacity: Double?

    init(config: BoardConfig, center: CGPoint, dark: Bool) {
        self.config = config
        self.center = center
        self.dark = dark
        driver = BoardEffectsDriver(style: config.style, side: config.size.side)
        host = BoardHostView(warp: driver.warp.layer)
        animator = OrbWindowAnimator(center: center, diameter: CGFloat(config.size.side))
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
        tuck.onChange = { [weak self] folded in self?.foldChanged(folded) }
        tuck.containsContent = { [weak self] point in self?.host.contains(screenPoint: point) == true }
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
        orderIn()
        configureTuck()
    }

    private func orderIn() {
        setAlpha(windowAlpha, motion: nil)
        FloatingWindowSpaces.orderFront(panel)
        updateTracking()
        updateRendering()
    }

    func hide() {
        guard shown else { return }
        shown = false
        cancelDrag()
        setHovered(false)
        if tuck.isFolded {
            // A pending window-server fade can still write zero after a rapid hide/show.
            // Retarget the animator even if the current alpha still reads as fully visible.
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0
                panel.animator().alphaValue = windowAlpha
            }
        }
        configureTuck()
        tuck.animate(host: host, center: center, folded: false, duration: 0)
        orderOut()
    }

    private func orderOut() {
        panel.orderOut(nil)
        updateTracking()
        updateRendering()
    }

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
            if newConfig.size != old.size, tuckEdge != nil {
                let target = animator.targetState.center
                let visible = visibleFrame(at: target)
                let resized = OrbSnap.resized(target, from: CGFloat(old.size.side) / 2, to: side / 2, in: visible)
                animator.setCenter(FloatingPlacement.resolveOverlap(shape.moved(to: resized), others: obstacles(), visible: visible))
            } else {
                place(at: center)
            }
        }
        applyWindowOptions()
        if newConfig.visible != old.visible { newConfig.visible ? show() : hide() }
        else { configureTuck() }
        updateRendering()
    }

    func move(to target: CGPoint, animated: Bool, tuckEdge: OrbDockedEdge? = nil) {
        cancelDrag()
        self.tuckEdge = tuckEdge
        animator.animate(center: target, motion: animated ? (reduceMotion ? .reduced : .layout) : nil)
        configureTuck()
    }

    // MARK: Edge tuck

    private func configureTuck() {
        guard tuckEdge != nil || tuck.handle != nil else { return }
        let target = animator.targetState.center
        tuck.configure(edge: tuckEdge, center: target, half: side / 2, visible: visibleFrame(at: target), panel: panel,
                       enabled: shown && config.visible && !config.clickThrough)
        refreshPointer()
    }

    private func foldChanged(_ folded: Bool) {
        guard shown else { return }
        let duration = reduceMotion ? 0.0 : 0.18
        if folded {
            animator.setCenter(animator.targetState.center)
            animator.stop()
            updateTracking()
            updateRendering()
            guard duration > 0 else { return orderOut() }
            NSAnimationContext.runAnimationGroup { context in
                context.duration = duration
                context.timingFunction = CAMediaTimingFunction(name: .easeIn)
                panel.animator().alphaValue = 0
            } completionHandler: { [weak self] in
                MainActor.assumeIsolated {
                    guard let self, self.shown, self.tuck.isFolded else { return }
                    self.orderOut()
                }
            }
        } else {
            orderIn()
            if duration > 0 { fadeIn(duration: duration) }
        }
        tuck.animate(host: host, center: center, folded: folded, duration: duration)
    }

    func updateTuckActivity() {
        let busy = interaction.isDragging || trackingMenu || panel.isKeyWindow
        if busy != tuck.isBusy { tuck.isBusy = busy }
        if !tuck.isBusy { refreshPointer() }
    }

    private func showMenu(_ event: NSEvent) {
        trackingMenu = true
        updateTuckActivity()
        defer {
            trackingMenu = false
            updateTuckActivity()
        }
        onContextMenu?(event)
    }

    private func applyLook() {
        host.apply(style: config.style, side: side, dark: dark)
        driver.dark = dark
        driver.setBoard(side: Double(side), corner: CGFloat(config.style.cornerRadius))
        host.content.spring = .of(config.style)
    }

    private func applyWindowOptions() {
        panel.apply(alwaysOnTop: config.alwaysOnTop, allSpaces: config.allSpaces)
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

    /// The board's opacity, × 45 % while it is faded when idle.
    private var windowAlpha: CGFloat {
        CGFloat(min(max(config.opacity, 0), 1)) * (isDimmed ? IdleFade.alpha : 1)
    }

    /// Fades the board, its effects with it, to 45 % of its opacity or brings it back (DESIGN 2, 2c *Fade when idle*).
    func setDimmed(_ dimmed: Bool) {
        guard dimmed != isDimmed else { return }
        isDimmed = dimmed
        setAlpha(windowAlpha, motion: IdleFade.motion(dimming: dimmed, reduceMotion: reduceMotion))
    }

    /// The window at `alpha`, animated by the window server (no frames of the board's own), or at once.
    private func setAlpha(_ alpha: CGFloat, motion: IdleFade.Motion?) {
        guard !tuck.isFolded else { return }
        guard let motion, motion.duration > 0 else {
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
        let seen = shown && !tuck.isFolded && panel.isVisible && config.visible && config.opacity > 0.01 && canBeSeen()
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

    private func place(at point: CGPoint) {
        center = point
        let square = NSRect(x: (point.x - side / 2).rounded(), y: (point.y - side / 2).rounded(), width: side, height: side)
        let frame = square.insetBy(dx: -BoardStageView.margin, dy: -BoardStageView.margin)
        if panel.frame != frame { panel.setFrame(frame, display: false) }
        panel.contentView?.frame = CGRect(origin: .zero, size: frame.size)
    }

    // MARK: Pointer

    /// The pointer on screen. Off-screen tests supply their own.
    var mouseLocation: () -> CGPoint = { NSEvent.mouseLocation }

    private var takesPointer: Bool { shown && !config.clickThrough && !tuck.isFolded }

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
        if tuckEdge != nil, takesPointer { tuck.pointer(at: location, overContent: inside) }
    }

    // MARK: Dragging

    var displays: () -> [OrbSnapScreen] = { NSScreen.screens.map(\.orbSnapScreen) }

    private func visibleFrame(at point: CGPoint) -> CGRect {
        let screen = displays().first { $0.frame.contains(point) } ?? (panel.screen ?? NSScreen.main)?.orbSnapScreen
        return screen?.visibleFrame ?? CGRect(x: 0, y: 0, width: 1440, height: 900)
    }

    private func beginDrag() {
        interaction.isDragging = true
        updateTuckActivity()
        animator.freezeCenter()
        drag = OrbDragSession(pointer: mouseLocation(), center: animator.state.center)
    }

    private func cancelDrag() {
        guard drag != nil else { return }
        drag = nil
        interaction.isDragging = false
        updateTuckActivity()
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
        tuckEdge = EdgeTuck.edge(raw: current, target: target, half: side / 2, visible: visible)
        animator.animate(center: target, motion: reduceMotion ? .reduced : .snap, velocity: velocity)
        configureTuck()
        onMoved?(target)
    }
}
