import AgentSpeedOrbModel
import AppKit

/// The orb or board an `EdgeTuck` tucks away.
@MainActor
protocol EdgeTuckOwner: AnyObject {
    /// The pointer on screen.
    var mouseLocation: () -> CGPoint { get }
    var reduceMotion: Bool { get }
    /// Something is going on with the window — a drag, a menu, a card, the keyboard focus, a highlight — so it stays out.
    var staysOut: Bool { get }
    /// Whether `point` is on the window where it rests.
    func covers(_ point: CGPoint) -> Bool
    /// The window starts to fold or to come out again (`isTucked`), or got there (`isMoving` false).
    func tuckChanged()
    /// The motion leaves the window this share of its own opacity.
    func setTuckAlpha(_ share: CGFloat)
    /// What the handle shows, what VoiceOver reads for it, and where its focus goes when the window comes out.
    var handleReading: EdgeHandleReading { get }
    var handleLabel: String { get }
    var accessibleContent: NSView { get }
}

/// Tucks a window that rests docked at a screen edge into a slim handle there, and brings it back (DESIGN 2, *Tuck into
/// the edge*). The owner says where the window may tuck, passes on the pointer and pauses the window while it is away;
/// the window's own place never changes. A tucked window is off the screen, so it draws nothing and takes no clicks.
@MainActor
final class EdgeTuck {
    /// The pointer has been away this long, and nothing went on with the window meanwhile.
    static let foldDelay: TimeInterval = 0.5
    /// The live bar changes at most this often.
    static let readingInterval: TimeInterval = 0.5

    /// Where a window tucks, in screen points.
    struct Place: Equatable {
        var edge: OrbDockedEdge
        /// The window's disc box or square at rest.
        var body: CGRect
        /// The usable area of its display.
        var visible: CGRect

        var center: CGPoint { CGPoint(x: body.midX, y: body.midY) }
        var handle: CGRect { EdgeTuckGeometry.handle(at: edge, center: center, visible: visible) }
        var target: CGRect { EdgeTuckGeometry.target(at: edge, center: center, visible: visible) }
        var corridor: CGRect { EdgeTuckGeometry.corridor(at: edge, center: center, visible: visible) }
    }

    weak var owner: EdgeTuckOwner?
    /// The window is in its handle, or on its way there.
    private(set) var isTucked = false
    /// The window is on its way in or out.
    var isMoving: Bool { frames != nil }
    /// The window is out, and the pointer on it or between it and its handle.
    var holdsPointer: Bool { isShown && !isTucked && isPointerOnWindow }
    /// The handle's window, made for the first fold.
    private(set) var handle: OrbPanel?
    let handleView = EdgeHandleView(frame: .zero)
    /// Whether the user can see any of the handle; a covered one never answers the pointer. Off-screen tests supply
    /// their own.
    var isInSight: (NSWindow) -> Bool = { $0.occlusionState.contains(.visible) }

    private let window: NSWindow
    private let clock: EdgeTuckClock
    private let tracker = OrbWindowPointerTracker()
    private var isShown = false
    /// Where the window may tuck now; nil while it must stay out.
    private var place: Place?
    /// Where it went in; kept until it is out again.
    private var tuckedPlace: Place?
    private var alwaysOnTop = true
    private var allSpaces = true
    private var opacity: CGFloat = 1
    private var location = CGPoint.zero

    private var progress = OrbWindowChannel(0, tolerance: 0.002)
    private var crossfades = false
    private var frames: EdgeTuckTask?
    private var pendingFold: EdgeTuckTask?
    private var pendingUnfold: EdgeTuckTask?
    private var hold: EdgeTuckHold?

    private var readings: ObservationLoop?
    private var pendingReading: EdgeTuckTask?
    private var readingShownAt: TimeInterval = -.infinity

    init(window: NSWindow, clock: EdgeTuckClock) {
        self.window = window
        self.clock = clock
        tracker.onMove = { [weak self] _, isPlainMove in if isPlainMove { self?.refresh() } }
        handleView.onClick = { [weak self] in self?.unfold(toFront: true) }
        handleView.onPress = { [weak self] in self?.expandForAccessibility() }
        handleView.label = { [weak self] in self?.owner?.handleLabel ?? "" }
    }

    // MARK: The owner's side

    /// `place` is nil while the window must not tuck: the switch is off, it is not docked, or it lets clicks through and
    /// could not be brought back. `shown` is false while the window is hidden: its handle goes with it, and the window
    /// is no longer tucked, without a `tuckChanged()`.
    func update(place: Place?, shown: Bool) {
        self.place = place
        isShown = shown
        guard shown else { return reset() }
        if let place, let tuckedPlace, place != tuckedPlace {
            self.tuckedPlace = place
            placeHandle()
            draw()
        }
        refresh()
    }

    /// The handle has the window's level, Spaces and opacity, in the look of its appearance.
    func setWindow(alwaysOnTop: Bool, allSpaces: Bool, opacity: CGFloat, look: EdgeHandleLook) {
        self.alwaysOnTop = alwaysOnTop
        self.allSpaces = allSpaces
        self.opacity = opacity
        handleView.look = look
        handle?.apply(alwaysOnTop: alwaysOnTop, allSpaces: allSpaces)
        draw()
    }

    /// Reads the pointer and the owner again: something began or ended, or the user went to another Space.
    func refresh() {
        guard let owner else { return }
        pointerMoved(to: owner.mouseLocation())
    }

    func pointerMoved(to point: CGPoint) {
        location = point
        guard isShown else { return }
        if hold?.ends(pointerOnWindow: isPointerOnWindow) == true { hold = nil }
        if isTucked { refreshTucked() } else { refreshOut() }
    }

    func close() {
        isShown = false
        reset()
        handle?.close()
        handle = nil
        owner = nil
    }

    // MARK: Deciding

    /// On the window where it rests, or between it and its handle.
    private var isPointerOnWindow: Bool {
        guard let place = tuckedPlace ?? place else { return false }
        return owner?.covers(location) == true || EdgeTuckGeometry.covers(place.corridor, location)
    }

    private var mayFold: Bool { place != nil && hold == nil && owner?.staysOut == false && !isPointerOnWindow }

    private func refreshOut() {
        guard mayFold else {
            pendingFold?.cancel()
            pendingFold = nil
            return
        }
        guard pendingFold == nil else { return }
        pendingFold = clock.after(Self.foldDelay) { [weak self] in
            guard let self else { return }
            self.pendingFold = nil
            // While the user is on another Space the window waits: ordered in now, its handle would come up there.
            if self.mayFold, self.isOnUsersSpace(self.window) { self.fold() }
        }
    }

    private func refreshTucked() {
        guard let handle, let tuckedPlace else { return }
        let mustComeOut = place == nil || hold != nil || owner?.staysOut == true
        // During the fold the pointer comes back to the window, afterwards to the handle.
        let isBack = isMoving && isPointerOnWindow
        let pointsAtHandle = EdgeTuckGeometry.covers(tuckedPlace.target, location)
        guard mustComeOut || isBack || pointsAtHandle, isOnUsersSpace(handle) else { return leaveHandle() }
        if mustComeOut || isBack { return unfold(toFront: !mustComeOut) }
        guard isInSight(handle) else { return leaveHandle() }
        guard pendingUnfold == nil else { return }
        handle.ignoresMouseEvents = false
        handleView.setGrown(true, animated: !reduceMotion)
        pendingUnfold = clock.after(EdgeHandleView.growDuration) { [weak self] in self?.unfold(toFront: true) }
    }

    private func leaveHandle() {
        guard pendingUnfold != nil else { return }
        handle?.ignoresMouseEvents = true
        pendingUnfold?.cancel()
        pendingUnfold = nil
        handleView.setGrown(false, animated: !reduceMotion)
    }

    private func isOnUsersSpace(_ window: NSWindow) -> Bool { allSpaces || window.isOnVisibleSpace }

    private var reduceMotion: Bool { owner?.reduceMotion ?? false }

    // MARK: Folding

    private func fold() {
        guard !isTucked, let place else { return }
        isTucked = true
        tuckedPlace = place
        let handle = handle ?? makeHandle()
        placeHandle()
        handleView.setGrown(false, animated: false)
        followReadings()
        tracker.start()
        owner?.tuckChanged()
        handle.alphaValue = 0
        // Right above the window: what covers the window covers its handle.
        FloatingWindowSpaces.orderIn(handle) { $0.order(.above, relativeTo: window.windowNumber) }
        run(to: 1, by: reduceMotion ? .reduced : .tuck)
    }

    /// `toFront`: the user went for the handle, so the window comes to the front of its level.
    private func unfold(toFront: Bool) {
        guard isTucked else { return }
        isTucked = false
        pendingUnfold?.cancel()
        pendingUnfold = nil
        tracker.stop()
        handle?.ignoresMouseEvents = true
        if !window.isVisible {
            draw()
            FloatingWindowSpaces.orderIn(window) { $0.order(.above, relativeTo: handle?.windowNumber ?? 0) }
        }
        if toFront { window.orderFrontRegardless() }
        run(to: 0, by: reduceMotion ? .reduced : .untuck)
        owner?.tuckChanged()
    }

    /// The window is hidden: its handle goes at once, and shown again the window starts out on the desktop.
    private func reset() {
        for task in [frames, pendingFold, pendingUnfold] { task?.cancel() }
        frames = nil
        pendingFold = nil
        pendingUnfold = nil
        hold = nil
        tracker.stop()
        isTucked = false
        progress.set(0)
        draw()
        putHandleAway()
    }

    private func putHandleAway() {
        tuckedPlace = nil
        readings?.cancel()
        readings = nil
        pendingReading?.cancel()
        pendingReading = nil
        handle?.orderOut(nil)
        handle?.ignoresMouseEvents = true
        handleView.setGrown(false, animated: false)
    }

    // MARK: Motion

    /// Moves the window in (1) or out (0) from where it is.
    private func run(to target: Double, by motion: OrbWindowMotion) {
        crossfades = reduceMotion
        progress.animate(to: target, motion: motion, velocity: 0, at: clock.now)
        frames?.cancel()
        frames = clock.frames(near: tuckedPlace?.center ?? .zero) { [weak self] time in self?.step(at: time) }
        guard frames != nil else {
            progress.set(target)
            return settled()
        }
        draw()
    }

    private func step(at time: TimeInterval) {
        guard progress.settle(at: time) else { return settled() }
        draw(at: time)
    }

    private func settled() {
        frames?.cancel()
        frames = nil
        draw()
        if isTucked { window.orderOut(nil) } else { putHandleAway() }
        owner?.tuckChanged()
    }

    /// Draws the window between its place and the handle. Only its drawing moves: the window, and what it says of its
    /// place, stay where they are.
    private func draw(at time: TimeInterval? = nil) {
        guard let place = tuckedPlace else { return }
        let value = CGFloat(progress.value(at: time ?? clock.now))
        let frame = EdgeTuckFrame(progress: value, body: place.body, handle: place.handle, crossfade: crossfades)
        handle?.alphaValue = opacity * frame.handleAlpha
        owner?.setTuckAlpha(frame.windowAlpha)
        guard let layer = window.contentView?.layer else { return }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        layer.transform = frame.rect == place.body ? CATransform3DIdentity
            : Self.transform(drawing: place.body, at: frame.rect, in: window.frame, anchor: layer.anchorPoint)
        CATransaction.commit()
    }

    /// For a layer that fills `window` and turns about its `anchor`: the transform that draws what is at `body` at
    /// `rect` (screen points, y up like the layer's).
    static func transform(drawing body: CGRect, at rect: CGRect, in window: CGRect, anchor: CGPoint) -> CATransform3D {
        guard body.width > 0, body.height > 0 else { return CATransform3DIdentity }
        let scaleX = rect.width / body.width
        let scaleY = rect.height / body.height
        let pivot = CGPoint(x: window.minX + anchor.x * window.width, y: window.minY + anchor.y * window.height)
        let move = CATransform3DMakeTranslation(rect.midX - pivot.x - scaleX * (body.midX - pivot.x),
                                                rect.midY - pivot.y - scaleY * (body.midY - pivot.y), 0)
        return CATransform3DScale(move, scaleX, scaleY, 1)
    }

    // MARK: The handle

    private func makeHandle() -> OrbPanel {
        let panel = OrbPanel()
        panel.contentView = handleView
        panel.ignoresMouseEvents = true
        panel.apply(alwaysOnTop: alwaysOnTop, allSpaces: allSpaces)
        handle = panel
        return panel
    }

    private func placeHandle() {
        guard let handle, let place = tuckedPlace else { return }
        let frame = EdgeTuckGeometry.handleWindow(at: place.edge, center: place.center, visible: place.visible,
                                                  margin: EdgeHandleView.margin)
        handle.setFrame(frame, display: true)
        handleView.place(place.handle.offsetBy(dx: -frame.minX, dy: -frame.minY), at: place.edge)
    }

    /// The live bar follows the window's heat while the handle is up; the first reading is there when it comes up.
    private func followReadings() {
        readingShownAt = -.infinity
        readings?.cancel()
        readings = ObservationLoop { [weak self] in
            guard let self, let reading = self.owner?.handleReading else { return }
            self.take(reading)
        }
    }

    private func take(_ reading: EdgeHandleReading) {
        guard pendingReading == nil else { return }
        let wait = readingShownAt + Self.readingInterval - clock.now
        guard wait > 0.01 else {
            handleView.show(reading, animated: readingShownAt.isFinite && !reduceMotion)
            readingShownAt = clock.now
            return
        }
        pendingReading = clock.after(wait) { [weak self] in
            guard let self else { return }
            self.pendingReading = nil
            if let latest = self.owner?.handleReading { self.take(latest) }
        }
    }

    // MARK: Accessibility

    /// The handle's button action: the window comes out and stays for someone who may not point at it.
    private func expandForAccessibility() {
        guard isTucked, let owner else { return }
        hold = EdgeTuckHold(window: window) { [weak self] in
            self?.hold = nil
            self?.refresh()
        }
        refresh()
        let content = owner.accessibleContent
        NSAccessibility.post(element: content, notification: .layoutChanged, userInfo: [.uiElements: [content]])
    }
}

/// Keeps a window out that an assistive app brought from its handle, until the focus leaves it: another app or window
/// of the app takes it, or the pointer came to the window and went.
@MainActor
final class EdgeTuckHold {
    private var pointerCame = false
    nonisolated(unsafe) private var tokens: [(NotificationCenter, NSObjectProtocol)] = []

    init(window: NSWindow, onEnd: @escaping @MainActor () -> Void) {
        let held = ObjectIdentifier(window)
        let process = ProcessInfo.processInfo.processIdentifier
        let center = NotificationCenter.default
        tokens.append((center, center.addObserver(forName: NSWindow.didBecomeKeyNotification, object: nil,
                                                  queue: .main) { note in
            guard let key = note.object as? NSWindow, ObjectIdentifier(key) != held else { return }
            MainActor.assumeIsolated { onEnd() }
        }))
        let workspace = NSWorkspace.shared.notificationCenter
        tokens.append((workspace, workspace.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil,
                                                        queue: .main) { note in
            let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
            guard app?.processIdentifier != process else { return }
            MainActor.assumeIsolated { onEnd() }
        }))
    }

    deinit {
        for (center, token) in tokens { center.removeObserver(token) }
    }

    /// Whether the pointer ends it: it was on the window and is not any more.
    func ends(pointerOnWindow: Bool) -> Bool {
        if pointerOnWindow { pointerCame = true }
        return pointerCame && !pointerOnWindow
    }
}
