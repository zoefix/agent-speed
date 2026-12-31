import AgentSpeedCore
import AgentSpeedOrbModel
import AppKit

/// What a floating orb window needs from the window manager: the other orbs (magnetic snapping, placement), persistence
/// and the shared overlays.
@MainActor
protocol OrbWindowManaging: AnyObject {
    /// The other shown orbs on `screen`.
    func otherDiscs(excluding id: String, on screen: NSScreen) -> [OrbDisc]
    /// The shown leaderboard boards on `screen` (DESIGN 2c: boards and orbs never overlap).
    func boardShapes(on screen: NSScreen) -> [FloatingShape]
    /// The orb came to rest at `center` by the user's (or a programmatic) placement; store it for this arrangement.
    func orbSettled(_ id: String, center: CGPoint, radius: CGFloat, on screen: NSScreen)
    /// Pointer down, drag or menu on an orb: bring it to the front and keep its frame rate in a crowd.
    func orbInteracted(_ id: String)
    func orbHoverChanged(_ id: String, hovered: Bool)
    func showGuides(_ guides: [OrbGuide], on screen: NSScreen?)
    func orbMoved(_ id: String)
    /// An orb came to rest, or its plate's content changed: resolve the name plates' placement.
    func nameplatesNeedLayout()
}

/// One floating orb window (DESIGN 2, 2b): placement, drag with edge snapping and orb-to-orb magnetism, click-through
/// outside the disc, visibility, idle fading or hiding and tucking into a screen edge, its own style, size, opacity and
/// window options from its configuration, its source chip, accessibility and context menu.
@MainActor
final class OrbWindowController {
    private static let hoverScale: CGFloat = 1.03
    /// The source chip appears after this much hover (DESIGN 2b).
    private static let chipHoverDelay: TimeInterval = 0.35

    let id: String
    let runtime: OrbRuntime
    let host: OrbHostView
    let presenter: OrbPresenter
    private(set) var config: OrbConfig
    private let model: AppModel
    private weak var manager: OrbWindowManaging?
    let interaction: OrbInteraction
    private let panel: OrbPanel
    private let animator: OrbWindowAnimator
    let pointer = OrbWindowPointerTracker()
    let tuck: EdgeTuck
    /// The edge the last drag chose to dock to; nil: none, the orb's place tells.
    private(set) var tuckEdge: OrbDockedEdge?
    /// Screen-space inputs for dragging. Off-screen AppKit tests supply a virtual desktop and pointer.
    var screenGeometry: (NSScreen) -> OrbSnapScreen = { $0.orbSnapScreen }
    var mouseLocation: () -> CGPoint = { NSEvent.mouseLocation }
    let fader: OrbWindowFader
    private let visibility: OrbWindowVisibilityMonitor
    private let idleNow: @MainActor () -> TimeInterval
    private(set) var dimmer: OrbWindowIdleDimmer?
    private var reporter: OrbAccessibilityReporter?
    private var loops: [ObservationLoop] = []
    let chipPanel = OrbChipPanel(interactive: false)
    /// The name plate (DESIGN 2b, Name plate); while it shows, the source chip folds into it.
    private(set) lazy var nameplate = OrbNameplateController(parent: panel, delegate: self)
    private var chipTimer: Timer?
    private var chipUntil: TimeInterval = -.infinity
    private var hoverChipTimer: Timer?

    /// The click on the unit line (DESIGN 9) and its hover affordance.
    private let unitToggle = OrbUnitToggle()
    /// A single click on a living character (CHARACTERS 5, Behavior, `click`).
    private var figureClick = SingleClickRule(doubleClickInterval: NSEvent.doubleClickInterval)
    private var figureClickTimer: Timer?
    private var unitHovered = false
    private var unitHoverTimer: Timer?

    private var drag: OrbDragSession?
    private var dragInterruptedMotion = false
    private var dragRegion: [CGRect] = []
    private var cursorPushed = false
    private var appliedDiameter: CGFloat
    private var wantsShown = false
    /// False while the user is on a Space without the orb (`allSpaces` off): nothing under the pointer is the orb's
    /// then, and nothing of it may come up there.
    private(set) var isOnUsersSpace = true
    /// Off the screen after 60 s idle (DESIGN 2, hide when idle); never written to `visible`.
    private(set) var isHiddenWhileIdle = false
    /// Fading out while idle: it still takes the pointer, so a hover or a drag brings it back, until it is ordered out.
    private var isLeaving = false
    private var isClosing = false
    /// Waiting for a staggered entrance to start (the disc still sits at its origin).
    private var isEntering = false
    private var isTrackingMenu = false

    init(model: AppModel, runtime: OrbRuntime, manager: OrbWindowManaging,
         idleNow: @escaping @MainActor () -> TimeInterval = { Clock.now }, tuckClock: EdgeTuckClock = EdgeTuckSystemClock()) {
        self.idleNow = idleNow
        self.model = model
        self.runtime = runtime
        self.manager = manager
        id = runtime.id
        config = runtime.config
        let diameter = CGFloat(runtime.config.footprintDiameter)
        let interaction = OrbInteraction()
        let panel = OrbPanel()
        self.interaction = interaction
        self.panel = panel
        appliedDiameter = diameter
        let host = OrbHostView(diameter: diameter)
        self.host = host
        presenter = OrbPresenter(model: model, feed: runtime.feed, surface: .floating, style: runtime.config.style, diameter: diameter,
                                 dark: host.isDark, interaction: interaction, canvas: host.canvas)
        let orbID = runtime.id
        presenter.titleTheme = { [weak model] in
            guard let model else { return .preset(.vehicles) }
            return model.titles.theme(forOrb: model.orbs.orb(orbID))
        }
        animator = OrbWindowAnimator(center: .zero, diameter: diameter)
        fader = OrbWindowFader(panel: panel)
        tuck = EdgeTuck(window: panel, clock: tuckClock)
        visibility = OrbWindowVisibilityMonitor(window: panel)

        panel.contentView = host
        panel.ignoresMouseEvents = true
        runtime.feed.characterLive.window = panel
        host.delegate = self
        host.onAppearanceChange = { [weak self] dark in self?.appearanceChanged(dark: dark) }
        tuck.handleView.onAppearanceChange = { [weak self] dark in self?.appearanceChanged(dark: dark) }
        animator.attach(to: host)
        animator.onChange = { [weak self] state in self?.apply(state) }
        animator.onCenterSettled = { [weak self] in self?.manager?.nameplatesNeedLayout() }
        fader.follower = nameplate.window
        nameplate.chipItems = { [weak self] in
            guard let self else { return [] }
            return OrbNameplateContentBuilder.items(model: self.model, config: self.config)
        }
        pointer.onMove = { [weak self] location, isPlainMove in
            guard let self else { return }
            if isPlainMove, self.drag != nil { self.finishPendingDrag() }
            self.updatePointer(at: location)
        }
        visibility.onChange = { [weak self] in self?.visibilityChanged() }
        tuck.owner = self
        unitToggle.onToggle = { [weak self] in
            guard let self else { return }
            self.model.orbs.toggleUnit(of: self.id)
        }
        observe()
        applyConfiguration()
    }

    // MARK: Lifecycle

    private func observe() {
        loops.append(ObservationLoop { [weak self] in self?.refreshBody() })
        loops.append(ObservationLoop { [weak self] in
            guard let self else { return }
            let title = self.model.l10n("app.name")
            if self.panel.title != title { self.panel.title = title }
        })
        loops.append(ObservationLoop { [weak self] in
            guard let self else { return }
            let unavailable = self.runtime.feed.unavailableTitleKey != nil
            self.fader.setFactor(unavailable ? 0.55 : 1)
        })
        loops.append(ObservationLoop { [weak self] in
            guard let self else { return }
            // Both show beside the orb, so either brings it out of its edge handle.
            _ = (self.isHighlighted, self.anchorsUndo)
            self.tuck.refresh()
            self.host.setHighlighted(self.isHighlighted && self.isShown)
        })
        loops.append(ObservationLoop { [weak self] in
            guard let self else { return }
            _ = (self.model.l10n.language, self.runtime.feed.bezel, self.model.orbs.orbs.count)
            if self.chipPanel.isShown { self.showChip(refreshOnly: true) }
        })
        loops.append(ObservationLoop { [weak self] in self?.refreshNameplate() })
        dimmer = OrbWindowIdleDimmer(gauge: runtime.feed.gauge, enabled: { [weak self] in
            guard let self else { return false }
            return self.config.fadeWhenIdle || self.config.hideWhenIdle
        }, interaction: interaction, now: idleNow) { [weak self] idle in
            self?.applyIdle(idle)
        }
        reporter = OrbAccessibilityReporter(model: model, runtime: runtime, host: host)
        installAccessibilityActions()
    }

    /// Removes the window at once.
    func close() {
        isClosing = true
        tuck.close()
        unitToggle.cancel()
        unitHoverTimer?.invalidate()
        loops.forEach { $0.cancel() }
        loops.removeAll()
        dimmer?.cancel()
        reporter?.cancel()
        pointer.stop()
        animator.stop()
        presenter.stop()
        chipTimer?.invalidate()
        hoverChipTimer?.invalidate()
        chipPanel.close()
        nameplate.close()
        panel.orderOut(nil)
        panel.close()
    }

    /// Fades the window out (optionally flying toward `target`) and closes it (removed and merged orbs).
    func dismiss(flyingTo target: CGPoint?, reduceMotion: Bool, completion: @escaping @MainActor () -> Void) {
        isClosing = true
        tuck.close()
        pointer.stop()
        chipPanel.hide()
        if let target, !reduceMotion {
            animator.animate(center: target, motion: .ease(duration: 0.3))
            animator.animate(presence: 0.85, motion: .ease(duration: 0.3))
        }
        fader.fadeOut(duration: reduceMotion ? 0.2 : 0.3) { [weak self] in
            self?.close()
            completion()
        }
    }

    // MARK: Configuration

    /// Applies an edited configuration live (DESIGN 5: every change applies and persists immediately).
    func update(config: OrbConfig) {
        guard config != self.config else { return }
        let previous = self.config
        self.config = config
        applyConfiguration()
        if previous.sources != config.sources { showSourcesBriefly() }
        // Hide when idle turned either way starts the 60 s again (DESIGN 2).
        if previous.hideWhenIdle != config.hideWhenIdle {
            dimmer?.rearm()
        } else if previous.fadeWhenIdle != config.fadeWhenIdle {
            dimmer?.refresh()
        }
    }

    private func applyConfiguration() {
        presenter.setStyle(config.style)
        host.setHitShape(config.style.hitShape)
        panel.apply(alwaysOnTop: config.alwaysOnTop, allSpaces: config.allSpaces)
        chipPanel.panel.level = panel.level
        chipPanel.panel.collectionBehavior = panel.collectionBehavior
        nameplate.setLevel(panel.level, behavior: panel.collectionBehavior)
        updateUsersSpace()
        fader.followerFactor = CGFloat(config.opacity)
        if isShown { fader.reorderIfShown() }
        resize(to: CGFloat(config.footprintDiameter))
        configureTuck()
        updateTracking()
        refreshBody()
        refreshNameplate()
    }

    /// The plate's content (nil when this orb shows none), material and motion settings.
    private func refreshNameplate() {
        let settings = model.settings
        _ = (model.l10n.language, runtime.feed.bezel)
        let wanted = NameplateVisibility.isDrawn(config, mode: settings.orbNames, shownOrbs: model.orbs.shownOrbs.count, isShown: true)
        let content = wanted ? OrbNameplateContentBuilder.content(model: model, config: config) : nil
        let changed = content != nameplate.content
        let accessibility = model.accessibility
        nameplate.setTokens(NameplateTokens(dark: presenter.dark, reduceTransparency: accessibility.reduceTransparency,
                                            increaseContrast: accessibility.increaseContrast),
                            reduceMotion: accessibility.reduceMotion)
        nameplate.setAppearance(host.effectiveAppearance)
        nameplate.setContent(content)
        nameplate.refreshExpansion()
        if changed { manager?.nameplatesNeedLayout() }
    }

    private func appearanceChanged(dark: Bool) {
        presenter.dark = dark
        refreshBody()
        refreshNameplate()
    }

    private func refreshBody() {
        let hideBlur = model.accessibility.reduceTransparency
        let opacity = CGFloat(config.opacity)
        if host.blurHidden != hideBlur { host.blurHidden = hideBlur }
        if host.blurView.alphaValue != opacity { host.blurView.alphaValue = opacity }
        let contrast = model.accessibility.increaseContrast
        let dark = presenter.dark
        let style = config.style
        let rim = runtime.feed.bezel == nil
        host.setBody { body in
            body = OrbBody(diameter: body.diameter, canvasSide: body.canvasSide, tokens: dark ? .dark : .light,
                           opacity: Double(opacity), solid: hideBlur, increaseContrast: contrast, style: style, rim: rim)
        }
        tuck.setWindow(alwaysOnTop: config.alwaysOnTop, allSpaces: config.allSpaces, opacity: opacity,
                       look: EdgeHandleLook(dark: dark, solid: hideBlur, increaseContrast: contrast))
    }

    // MARK: Placement

    var radius: CGFloat { animator.targetState.diameter / 2 }
    var center: CGPoint { animator.targetState.center }
    var disc: OrbDisc { OrbDisc(center: center, radius: radius) }
    /// Out on the desktop: neither hidden nor in its edge handle.
    var isShown: Bool { fader.isShown && !tuck.isTucked }
    /// Shown, in its edge handle or only hidden while idle: its place stays taken for placement, snapping, magnets and
    /// the plates.
    var holdsPlace: Bool { fader.isShown || (wantsShown && isHiddenWhileIdle && !isClosing) }
    var level: NSWindow.Level { panel.level }
    var screen: NSScreen? { Self.screen(containing: center) }

    var reduceMotion: Bool { model.accessibility.reduceMotion }

    /// Motion for a programmatic move: none while hidden, an ease under Reduce Motion.
    private func motion(_ preferred: OrbWindowMotion) -> OrbWindowMotion? {
        guard isShown else { return nil }
        return reduceMotion ? .reduced : preferred
    }

    static func screen(containing center: CGPoint) -> NSScreen? {
        let screens = NSScreen.screens
        guard let index = OrbSnap.screenIndex(for: center, in: screens.map(\.orbSnapScreen)) else { return nil }
        return screens[index]
    }

    /// Puts the disc at `center` at once (launch, arrangement changes while hidden).
    func jump(to center: CGPoint, edge: OrbDockedEdge? = nil) {
        animator.jump(center: center, diameter: appliedDiameter)
        tuckEdge = edge
        configureTuck()
    }

    /// Moves the disc to `center` (arrangement changes, pushes, a11y corner); `persist` stores it as placed.
    func move(to center: CGPoint, motion preferred: OrbWindowMotion = .layout, persist: Bool, edge: OrbDockedEdge? = nil) {
        if center != animator.targetState.center {
            animator.animate(center: center, motion: motion(preferred))
        }
        tuckEdge = edge
        configureTuck()
        if persist { settle(at: center) }
    }

    /// Stores the resting position for the current arrangement.
    private func settle(at center: CGPoint) {
        guard let screen = Self.screen(containing: center) else { return }
        manager?.orbSettled(id, center: center, radius: radius, on: screen)
    }

    /// A created or split orb springs in from 0.6 × (or 0.85 ×) scale and 0 opacity, optionally from `origin`.
    func animateEntrance(from origin: CGPoint?, to target: CGPoint, scale: CGFloat = 0.6, delay: TimeInterval = 0) {
        let reduceMotion = self.reduceMotion
        nameplate.delayNextAppearance(reduceMotion ? 0 : 0.28)
        isEntering = true
        if let origin, !reduceMotion { animator.jump(center: origin, diameter: appliedDiameter) } else { animator.jump(center: target, diameter: appliedDiameter) }
        if !reduceMotion { animator.setPresence(scale) }
        let start = { @MainActor [weak self] in
            guard let self, !self.isClosing else { return }
            self.isEntering = false
            self.manager?.nameplatesNeedLayout()
            self.setShown(self.wantsShown)
            if !reduceMotion {
                self.animator.animate(center: target, motion: .entrance)
                self.animator.animate(presence: 1, motion: .entrance)
            }
            self.configureTuck()
        }
        if delay > 0 {
            DispatchQueue.main.asyncAfter(deadline: .now() + delay) { MainActor.assumeIsolated { start() } }
        } else {
            start()
        }
    }

    /// The merged orb springs from 0.85 back to 1; the split original dips to 0.85 and back.
    func pop(from scale: CGFloat) {
        guard !reduceMotion, isShown else { return }
        animator.setPresence(scale)
        animator.animate(presence: 1, motion: .entrance)
    }

    private func resize(to diameter: CGFloat) {
        guard diameter != appliedDiameter else { return }
        let oldRadius = appliedDiameter / 2
        appliedDiameter = diameter
        let animation: OrbWindowMotion? = isShown && !reduceMotion ? .layout : nil
        animator.animate(diameter: diameter, motion: animation)
        guard drag == nil else { return }
        let current = animator.targetState.center
        guard let screen = Self.screen(containing: current) else { return }
        let center = OrbSnap.resized(current, from: oldRadius, to: diameter / 2, in: screenGeometry(screen).visibleFrame)
        animator.animate(center: center, motion: animation)
        settle(at: center)
    }

    private func apply(_ state: OrbWindowAnimator.State) {
        let side = OrbPanel.side(for: state.diameter)
        let scale = max(1, panel.screen?.backingScaleFactor ?? panel.backingScaleFactor)
        let origin = NSPoint(
            x: ((state.center.x - side / 2) * scale).rounded() / scale,
            y: ((state.center.y - side / 2) * scale).rounded() / scale
        )
        let frame = NSRect(origin: origin, size: NSSize(width: side, height: side))
        if panel.frame.size != frame.size {
            panel.setFrame(frame, display: true)
        } else if panel.frame.origin != origin {
            panel.setFrameOrigin(origin)
        }
        host.setDisc(diameter: state.diameter, hoverScale: state.scale)
        presenter.diameter = state.diameter
        presenter.hoverScale = state.scale
        if drag == nil { refreshPointer() }
        if chipPanel.isShown { repositionChip() }
        let area = Self.screen(containing: state.center)?.visibleFrame ?? .zero
        nameplate.follow(disc: OrbDisc(center: state.center, radius: state.diameter * state.scale / 2), area: area)
        manager?.orbMoved(id)
    }

    // MARK: Visibility

    /// Tells the tuck where the orb rests and whether it may go there (DESIGN 2, *Tuck into the edge*). A click-through
    /// orb never does: no pointer could bring it back.
    private func configureTuck() {
        guard !isClosing else { return }
        tuck.update(place: tuckPlace, shown: wantsOnScreen)
    }

    private var tuckPlace: EdgeTuck.Place? {
        guard config.tuckAtEdge, !config.clickThrough, let visible = screen.map(screenGeometry)?.visibleFrame,
              let edge = EdgeTuckGeometry.edge(chosen: tuckEdge, center: center, half: radius, visible: visible) else { return nil }
        let body = CGRect(x: center.x - radius, y: center.y - radius, width: 2 * radius, height: 2 * radius)
        return EdgeTuck.Place(edge: edge, body: body, visible: visible)
    }

    private var isHighlighted: Bool { model.orbs.highlightedOrb == id }
    private var anchorsUndo: Bool { model.orbs.undoBanner?.anchorOrb == id }

    /// Shows or hides the window (its `visible` flag and the master switch). Shown again, an orb that hides when idle
    /// starts its 60 s again.
    func setShown(_ shown: Bool) {
        if shown, !wantsShown, config.hideWhenIdle { dimmer?.rearm() }
        wantsShown = shown
        configureTuck()
        present()
    }

    /// The idle verdict: "hide when idle" takes the window off the screen and replaces "fade when idle".
    private func applyIdle(_ idle: Bool) {
        let hide = idle && config.hideWhenIdle
        let dim = idle && config.fadeWhenIdle && !hide
        guard hide != isHiddenWhileIdle else {
            fader.setDimmed(dim, reduceMotion: reduceMotion)
            return
        }
        isHiddenWhileIdle = hide
        configureTuck()
        let motion = IdleFade.motion(dimming: hide, reduceMotion: reduceMotion)
        // The dimmed state changes while the panel is off, so its alpha animates once.
        if hide {
            present(motion: motion)
            fader.setDimmed(dim, reduceMotion: reduceMotion)
        } else {
            fader.setDimmed(dim, reduceMotion: reduceMotion)
            present(motion: motion)
        }
    }

    private var wantsOnScreen: Bool { wantsShown && !isHiddenWhileIdle }

    private func present(motion: IdleFade.Motion? = nil) {
        let shown = wantsOnScreen
        guard !isClosing else { return }
        guard shown != fader.isShown else {
            // Hidden by the user during the idle fade: the pointer goes at once.
            if !wantsShown { endLeaving() }
            return
        }
        if shown {
            isLeaving = false
            fader.setShown(true, motion: motion)
        } else {
            animator.finish()
            // An orb in its edge handle has no window on screen that a hover could bring back.
            isLeaving = wantsShown && panel.isVisible && (motion?.duration ?? 0) > 0
            fader.setShown(false, motion: motion) { [weak self] in self?.endLeaving() }
            chipPanel.hide()
        }
        shownChanged()
    }

    /// The orb came out on the desktop or left it: what goes along follows.
    private func shownChanged() {
        presenter.isPaused = tuck.isTucked
        updateUsersSpace()
        host.setHighlighted(isHighlighted && isShown)
        nameplate.setOrbShown(isShown)
        manager?.nameplatesNeedLayout()
        updateTracking()
        updateVisibleOnScreen()
    }

    private func endLeaving() {
        guard isLeaving else { return }
        isLeaving = false
        updateTracking()
    }

    /// Shown, or still fading out while idle.
    private var takesPointer: Bool { isShown || isLeaving }

    private func updateVisibleOnScreen() {
        let visible = isShown && visibility.allowsVisibility
        if interaction.isVisibleOnScreen != visible { interaction.isVisibleOnScreen = visible }
    }

    /// The orb was covered or uncovered, or the user went to another Space.
    private func visibilityChanged() {
        updateUsersSpace()
        updateVisibleOnScreen()
        nameplate.spaceChanged()
        refreshPointer()
    }

    private func updateUsersSpace() {
        isOnUsersSpace = config.allSpaces || !panel.isVisible || panel.isOnVisibleSpace
    }

    /// Re-applies front ordering (z-order: the last dragged or clicked orb in front).
    func orderFront() {
        guard isShown else { return }
        panel.orderFrontRegardless()
        if chipPanel.isShown { chipPanel.panel.orderFrontRegardless() }
    }

    // MARK: Pointer

    private func updateTracking() {
        if takesPointer, !config.clickThrough {
            pointer.start()
        } else {
            pointer.stop()
        }
        refreshPointer()
    }

    private func refreshPointer() {
        updatePointer(at: mouseLocation())
    }

    /// Re-reads the pointer after a stretch in which no move reached the monitors: a menu or modal session of the
    /// app took every mouse event, so the pointer may now rest on this orb (or have left it) unseen.
    func pointerMayHaveMoved() {
        refreshPointer()
    }

    /// Lets the panel take the mouse only while the pointer is over the disc, and the plate only over its capsule;
    /// everything else clicks through.
    private func updatePointer(at location: NSPoint) {
        guard drag == nil else { return }
        let interactive = takesPointer && isOnUsersSpace && !config.clickThrough && !pointer.isForeignDragActive && !isClosing
        let live = runtime.feed.characterLive
        if live.pointerAllowed != interactive { live.pointerAllowed = interactive }
        let inside = interactive && host.discContains(screenPoint: location)
        let onPlate = interactive && !inside && nameplate.contains(screenPoint: location)
        let nearPlate = onPlate || (interactive && interaction.isHovered
            && nameplate.contains(screenPoint: location, slack: nameplate.hoverSlack))
        if panel.ignoresMouseEvents == inside {
            panel.ignoresMouseEvents = !inside
            OrbWindowLog.debug("\(id.prefix(8)) takes the mouse: \(inside) at \(OrbWindowLog.describe(location))")
        }
        nameplate.setAcceptsMouse(onPlate)
        setHovered(inside || nearPlate)
        setUnitHovered(inside && isOnUnit(screenPoint: location))
        tuck.pointerMoved(to: location)
        if interaction.isCalledOut != tuck.holdsPointer { interaction.isCalledOut = tuck.holdsPointer }
    }

    // MARK: Unit toggle (DESIGN 9)

    /// The unit's hit area in the host view; nil when the readout shows only the value at thumbnail size.
    private var unitHitRect: NSRect? {
        let content = presenter.content
        guard content.showsReadout, !content.valueOnly, content.unavailableTitle == nil else { return nil }
        return OrbUnitToggle.hitRect(
            layout: presenter.animator.renderer.readoutLayout.at(diameter: host.discDiameter),
            discDiameter: host.discDiameter * host.hoverScale,
            in: host.bounds, unit: content.unit, value: presenter.animator.readout.odometer.current
        )
    }

    private func isOnUnit(local point: NSPoint) -> Bool {
        guard let rect = unitHitRect else { return false }
        return OrbUnitToggle.contains(point, rect: rect, discDiameter: host.discDiameter * host.hoverScale, in: host.bounds)
    }

    private func isOnUnit(screenPoint point: NSPoint) -> Bool {
        guard let window = host.window else { return false }
        return isOnUnit(local: host.convert(window.convertPoint(fromScreen: point), from: nil))
    }

    /// Over the unit: the pointing hand, the unit raised from 55 % to 85 % with a faint underline (0.15 s) and the
    /// `orbs.unit.toggleHint` tooltip.
    private func setUnitHovered(_ hovered: Bool) {
        guard hovered != unitHovered else { return }
        unitHovered = hovered
        if interaction.isHovered {
            let cursor: NSCursor = hovered ? .pointingHand : .openHand
            host.cursor = cursor
            cursor.set()
        }
        host.removeAllToolTips()
        if hovered, let rect = unitHitRect { host.addToolTip(rect, owner: model.l10n("orbs.unit.toggleHint") as NSString, userData: nil) }
        let readout = presenter.animator.readout
        let start = readout.unitHoverAmount
        let target = hovered ? 1.0 : 0.0
        let began = Clock.now
        unitHoverTimer?.invalidate()
        guard !reduceMotion else {
            readout.unitHoverAmount = target
            presenter.canvas.setNeedsFrame()
            return
        }
        let timer = Timer(timeInterval: 1.0 / 60, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                let progress = ((Clock.now - began) / 0.15).clamped(to: 0...1)
                readout.unitHoverAmount = start + (target - start) * Easing.easeOut(progress)
                self.presenter.canvas.setNeedsFrame()
                if progress >= 1 {
                    self.unitHoverTimer?.invalidate()
                    self.unitHoverTimer = nil
                }
            }
        }
        RunLoop.main.add(timer, forMode: .common)
        unitHoverTimer = timer
    }

    private func setHovered(_ hovered: Bool) {
        guard interaction.isHovered != hovered else { return }
        interaction.isHovered = hovered
        host.cursor = hovered ? .openHand : nil
        nameplate.cursor = host.cursor
        if hovered {
            NSCursor.openHand.set()
        } else {
            NSCursor.arrow.set()
        }
        let scale = hovered && !reduceMotion ? Self.hoverScale : 1
        animator.animate(hoverScale: scale, motion: reduceMotion ? nil : .hover)
        manager?.orbHoverChanged(id, hovered: hovered)
        hoverChipTimer?.invalidate()
        hoverChipTimer = nil
        if hovered {
            let timer = Timer(timeInterval: Self.chipHoverDelay, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated {
                    guard let self, self.interaction.isHovered else { return }
                    self.showChip()
                }
            }
            RunLoop.main.add(timer, forMode: .common)
            hoverChipTimer = timer
        } else {
            updateChipVisibility()
        }
    }

    private func beginDragging() {
        interaction.isDragging = true
        runtime.feed.characterLive.isDragging = true
        figureClick.cancel()
        host.cursor = .closedHand
        nameplate.cursor = .closedHand
        NSCursor.closedHand.push()
        cursorPushed = true
        showChip()
    }

    private func endDragging() {
        drag = nil
        dragInterruptedMotion = false
        if interaction.isDragging { interaction.isDragging = false }
        runtime.feed.characterLive.isDragging = false
        if cursorPushed {
            NSCursor.pop()
            cursorPushed = false
        }
        manager?.showGuides([], on: nil)
        refreshPointer()
        host.cursor = interaction.isHovered ? .openHand : nil
        nameplate.cursor = host.cursor
        (interaction.isHovered ? NSCursor.openHand : NSCursor.arrow).set()
        updateChipVisibility()
        manager?.nameplatesNeedLayout()
    }

    /// Ends a tracked press that will not see its mouse-up (a plain move arrived, or a menu took over).
    private func finishPendingDrag() {
        guard let session = drag else { return }
        if session.isMoving || dragInterruptedMotion { release(velocity: .zero, dragged: session.isMoving) }
        endDragging()
    }

    /// Snaps the disc on release: screen edge first, then touching another orb, then alignment; never overlapping
    /// another orb and always fully on screen (DESIGN 2b, Creating, placing and snapping).
    private func release(velocity: CGVector, dragged: Bool) {
        let current = animator.targetState.center
        guard let screen = Self.screen(containing: current) else { return }
        let others = manager?.otherDiscs(excluding: id, on: screen) ?? []
        let visible = screenGeometry(screen).visibleFrame
        var target = OrbMagnet.releaseTarget(raw: current, radius: radius, others: others, visible: visible)
        let boards = manager?.boardShapes(on: screen) ?? []
        let shape = FloatingShape(OrbDisc(center: target, radius: radius))
        if !FloatingPlacement.isFree(shape, others: boards) {
            target = FloatingMagnet.releaseTarget(raw: target, shape: shape, others: others.map(FloatingShape.init) + boards,
                                                  visible: visible)
        }
        if dragged {
            tuckEdge = EdgeTuckGeometry.chosenEdge(released: current, resting: target, half: radius, visible: visible)
        }
        animator.animate(center: target, motion: motion(.snap), velocity: reduceMotion ? .zero : velocity)
        configureTuck()
        settle(at: target)
    }

    /// The a11y action `a11y.orb.moveCorner`: the next corner of its display, placed as a drag release.
    func moveToNextCorner() {
        guard let screen = Self.screen(containing: center) else { return }
        let others = manager?.otherDiscs(excluding: id, on: screen) ?? []
        let target = OrbPlacement.cornerCycle(current: disc, visible: screen.visibleFrame, others: others)
        move(to: target, motion: .snap, persist: true)
    }

    // MARK: Source chip

    private var chipVisibleByTimer: Bool { Clock.now < chipUntil }

    /// Shows the chip for 2 s after create, split or merge; an orb with a name plate shows its plate instead, which
    /// fades in after landing and stays (DESIGN 2b, Name plate, Chip and undo).
    func showChipBriefly(after delay: TimeInterval = 0) {
        guard !nameplate.wantsPlate else { return }
        showSourcesBriefly(after: delay)
    }

    /// Shows the chip, or widens the plate to it, for 2 s (also after a sources change).
    private func showSourcesBriefly(after delay: TimeInterval = 0) {
        let show = { @MainActor [weak self] in
            guard let self, self.fader.isShown || self.wantsOnScreen else { return }
            self.chipUntil = Clock.now + 2
            self.showChip()
            self.chipTimer?.invalidate()
            let timer = Timer(timeInterval: 2.05, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.updateChipVisibility() }
            }
            RunLoop.main.add(timer, forMode: .common)
            self.chipTimer = timer
        }
        if delay > 0 {
            DispatchQueue.main.asyncAfter(deadline: .now() + delay) { MainActor.assumeIsolated { show() } }
        } else {
            show()
        }
    }

    private func updateChipVisibility() {
        let showing = chipPanel.isShown || nameplate.isExpanded
        let wanted = isShown && (interaction.isDragging || chipVisibleByTimer || (interaction.isHovered && showing))
        if !wanted {
            chipPanel.hide()
            nameplate.setExpanded(false)
            tuck.refresh()
        }
    }

    private func showChip(refreshOnly: Bool = false) {
        guard !tuck.isTucked, isOnUsersSpace else { return }
        if nameplate.foldsChip {
            chipPanel.hide()
            if !refreshOnly { nameplate.setExpanded(true) }
            return
        }
        guard fader.isShown || wantsOnScreen, let items = chipItems() else {
            chipPanel.hide()
            return
        }
        if refreshOnly, !chipPanel.isShown { return }
        let appearance = host.effectiveAppearance
        chipPanel.show(OrbChipView(items: items), level: panel.level, allSpaces: config.allSpaces,
                       appearance: appearance) { [weak self] size in
            self?.chipFrame(size) ?? .zero
        }
    }

    private func repositionChip() {
        chipPanel.reposition { [weak self] size in self?.chipFrame(size) ?? .zero }
    }

    private func chipFrame(_ size: CGSize) -> CGRect {
        let state = animator.state
        let disc = OrbDisc(center: state.center, radius: state.diameter * state.scale / 2)
        guard let screen = Self.screen(containing: state.center) else { return CGRect(origin: .zero, size: size) }
        let others = manager?.otherDiscs(excluding: id, on: screen) ?? []
        return OrbChipPlacement.frame(size: size, disc: disc, visible: screen.visibleFrame, others: others)
    }

    /// Chip content (DESIGN 2b): dot + name for up to two sources, else the first and `+n`; unavailable sources in
    /// the secondary color with their status. An all-sources orb shows `orbs.sources.all` only with several orbs.
    private func chipItems() -> [OrbChipItem]? {
        let l10n = model.l10n
        if config.sources.isAll {
            guard model.orbs.orbs.count > 1 else { return nil }
            return [OrbChipItem(id: "all", color: nil, text: l10n("orbs.sources.all"), secondary: false)]
        }
        let dots = model.orbs.dots(of: id)
        guard !dots.isEmpty else { return nil }
        let status = runtime.feed.unavailableTitleKey
        func item(_ dot: (source: SourceKind, available: Bool)) -> OrbChipItem {
            let name = l10n(dot.source.titleKey)
            guard !dot.available else { return OrbChipItem(id: dot.source.rawValue, color: dot.source.tint, text: name, secondary: false) }
            let reason = model.snapshot.sources.first { $0.kind == dot.source }.map { $0.enabled ? "source.notFound" : "source.disabled" }
                ?? status ?? "source.notFound"
            return OrbChipItem(id: dot.source.rawValue, color: dot.source.tint, text: name + " · " + l10n(reason), secondary: true)
        }
        if dots.count <= 2 { return dots.map(item) }
        var first = item(dots[0])
        first.text += "  +\(dots.count - 1)"
        return [first]
    }

    // MARK: Accessibility

    private func installAccessibilityActions() {
        let l10n = model.l10n
        func action(_ key: String, _ handler: @escaping @MainActor () -> Void) -> NSAccessibilityCustomAction {
            NSAccessibilityCustomAction(name: l10n(key)) {
                MainActor.assumeIsolated { handler() }
                return true
            }
        }
        host.accessibilityActions = [
            action("menu.dashboard") { [weak self] in self?.model.commands?.showDashboard() },
            action("a11y.orb.showMenu") { [weak self] in self?.hostShowMenu(nil) },
            action("a11y.orb.toggleUnit") { [weak self] in
                guard let self else { return }
                self.model.orbs.toggleUnit(of: self.id)
            },
            action("a11y.orb.moveCorner") { [weak self] in self?.moveToNextCorner() },
            action("menu.orb.settings") { [weak self] in
                guard let self else { return }
                self.model.commands?.showOrbSettings(self.id)
            },
        ]
    }

    func refreshAccessibilityActions() {
        installAccessibilityActions()
    }

    #if DEBUG
    /// `--orbs-demo`: drags the disc to `raw` as a pointer drag would (magnet, guides, chip).
    func debugDrag(to raw: CGPoint) {
        if !interaction.isDragging {
            animator.freezeCenter()
            dragRegion = OrbSnap.dragRegion(screens: NSScreen.screens.map(\.orbSnapScreen), radius: radius)
            interaction.isDragging = true
            showChip()
        }
        let banded = OrbSnap.rubberBanded(raw, region: dragRegion, radius: radius)
        guard let screen = Self.screen(containing: banded) else { return }
        let others = manager?.otherDiscs(excluding: id, on: screen) ?? []
        let magnet = OrbMagnet.dragTarget(raw: banded, radius: radius, others: others, visible: screen.visibleFrame)
        manager?.showGuides(magnet.guides, on: screen)
        animator.animate(center: magnet.target, motion: .follow)
    }

    /// `--orbs-demo`: releases a debug drag.
    func debugRelease() {
        release(velocity: .zero, dragged: true)
        interaction.isDragging = false
        manager?.showGuides([], on: nil)
        updateChipVisibility()
    }
    #endif
}

// MARK: - Name plate placement

extension OrbWindowController: OrbNameplateHost {
    var isMovingForNameplate: Bool { drag != nil || interaction.isDragging || isEntering || animator.isMovingCenter }
}

// MARK: - Tuck into the edge

extension OrbWindowController: EdgeTuckOwner {
    /// Dragged, under its menu, coming in, ringed from Settings, or with its chip or the undo chip beside it.
    var staysOut: Bool {
        drag != nil || interaction.isDragging || isTrackingMenu || isEntering || isHighlighted || anchorsUndo
            || chipPanel.isShown || nameplate.isExpanded
    }

    func covers(_ point: CGPoint) -> Bool {
        host.discContains(screenPoint: point)
            || nameplate.contains(screenPoint: point, slack: interaction.isHovered ? nameplate.hoverSlack : 0)
    }

    func tuckChanged() {
        if tuck.isTucked { animator.finish() }
        shownChanged()
    }

    func setTuckAlpha(_ share: CGFloat) {
        fader.tuckShare = share
    }

    var handleReading: EdgeHandleReading { EdgeHandleReading(runtime.feed.gauge) }

    /// Named like the orb: a single orb tracking all sources is the app.
    var handleLabel: String {
        let single = model.orbs.orbs.count == 1 && config.sources.isAll
        let name = single ? model.l10n("app.name") : model.orbs.displayName(of: id)
        return model.l10n("a11y.tuck.handle", name, SpeedFormat.speed(runtime.feed.gauge.readoutValue))
    }

    var accessibleContent: NSView { host }
}

// MARK: - Host input

extension OrbWindowController: OrbHostViewDelegate {
    func hostPointerMoved() {
        refreshPointer()
    }

    func hostMouseDown(_ event: NSEvent) {
        manager?.orbInteracted(id)
        if event.modifierFlags.contains(.control) {
            hostShowMenu(event)
            return
        }
        unitToggle.mouseDown(event, onUnit: event.window === panel && isOnUnit(local: host.convert(event.locationInWindow, from: nil)))
        let press = mouseLocation()
        figureClick.doubleClickInterval = NSEvent.doubleClickInterval
        figureClick.down(time: event.timestamp, x: press.x, y: press.y, clickCount: event.clickCount,
                         armed: config.style == .character && event.window === panel)
        if event.clickCount >= 2 {
            endDragging()
            model.commands?.showDashboard()
            return
        }
        dragInterruptedMotion = animator.isMovingCenter
        animator.freezeCenter()
        drag = OrbDragSession(pointer: press, center: animator.state.center)
        dragRegion = OrbSnap.dragRegion(screens: NSScreen.screens.map(screenGeometry), radius: radius)
    }

    func hostMouseDragged(_ event: NSEvent) {
        guard var session = drag else { return }
        guard let raw = session.center(for: mouseLocation()) else { return }
        if !interaction.isDragging { beginDragging() }
        let banded = OrbSnap.rubberBanded(raw, region: dragRegion, radius: radius)
        var target = banded
        var guides: [OrbGuide] = []
        if let screen = Self.screen(containing: banded) {
            let others = manager?.otherDiscs(excluding: id, on: screen) ?? []
            if !others.isEmpty {
                let magnet = OrbMagnet.dragTarget(raw: banded, radius: radius, others: others, visible: screenGeometry(screen).visibleFrame)
                target = magnet.target
                guides = magnet.guides
            }
            manager?.showGuides(guides, on: screen)
        }
        if reduceMotion || (target == banded && !animator.isMovingCenter) {
            animator.setCenter(target)
        } else {
            animator.animate(center: target, motion: .follow)
        }
        session.record(target)
        drag = session
    }

    func hostMouseUp(_ event: NSEvent) {
        guard let session = drag else { return }
        let moved = session.isMoving || dragInterruptedMotion
        unitToggle.mouseUp(event, moved: moved)
        let lift = mouseLocation()
        if let delay = figureClick.up(time: event.timestamp, x: lift.x, y: lift.y, moved: moved) {
            scheduleFigureClick(after: delay)
        }
        let velocity = session.releaseVelocity()
        drag = nil
        if moved { release(velocity: velocity, dragged: session.isMoving) }
        endDragging()
    }

    func hostShowMenu(_ event: NSEvent?) {
        finishPendingDrag()
        isTrackingMenu = true
        defer {
            isTrackingMenu = false
            refreshPointer()
        }
        manager?.orbInteracted(id)
        let menu = MenuFactory.orbContextMenu(model: model, orbId: id)
        // At the pointer for a right-click on the disc or the name plate; at the disc's centre from accessibility.
        let point = event.map { $0.window?.convertPoint(toScreen: $0.locationInWindow) ?? NSEvent.mouseLocation }
            ?? NSPoint(x: panel.frame.midX, y: panel.frame.midY)
        menu.popUpDetached(at: point, appearance: host.effectiveAppearance)
    }

    func hostPress() {
        model.commands?.showDashboard()
    }

    /// Hands a single click on the orb to her renderer once the double-click time passed without a second click; the
    /// renderer tells whether it landed on her drawn figure.
    private func scheduleFigureClick(after delay: TimeInterval) {
        figureClickTimer?.invalidate()
        let timer = Timer(timeInterval: delay, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.figureClickTimer = nil
                guard let point = self.figureClick.take(now: ProcessInfo.processInfo.systemUptime) else { return }
                self.runtime.feed.characterLive.click(at: NSPoint(x: point.x, y: point.y))
                self.presenter.canvas.setNeedsFrame()
            }
        }
        RunLoop.main.add(timer, forMode: .common)
        figureClickTimer = timer
    }
}
