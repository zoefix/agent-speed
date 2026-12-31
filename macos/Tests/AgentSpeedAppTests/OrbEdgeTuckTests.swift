import AgentSpeedCore
import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// DESIGN 2 *Tuck into the edge* on an orb's own window, dragged and let go as a user does on a display far from the
/// desktop: its switch, the edge a drag chooses, what keeps it out, and what goes into the handle with it.
@Suite("Orb edge tuck", .serialized)
@MainActor
struct OrbEdgeTuckTests {
    @MainActor
    final class Pointer {
        var place = TuckArea.clear
    }

    @MainActor
    struct Stage {
        let base: OrbHideWhenIdleWindowTests.Stage
        let clock: ManualTuckClock
        let pointer: Pointer

        var window: OrbWindowController { base.window }
        var panel: NSWindow { base.panel }
        var tuck: EdgeTuck { base.window.tuck }

        /// Docked in the middle of the right edge, the pointer away from it.
        init(_ configure: (OrbsController, String) -> Void = { orbs, id in orbs.setTuckAtEdge(true, of: id) }) {
            let clock = ManualTuckClock()
            let pointer = Pointer()
            base = OrbHideWhenIdleWindowTests.stage(tuckClock: clock, configure)
            self.clock = clock
            self.pointer = pointer
            let window = base.window
            window.screenGeometry = { _ in OrbSnapScreen(frame: TuckArea.visible, visibleFrame: TuckArea.visible) }
            window.mouseLocation = { pointer.place }
            window.tuck.isInSight = { _ in true }
            window.jump(to: TuckArea.center(at: .right, half: window.radius))
        }

        func point(at place: CGPoint) {
            pointer.place = place
            window.pointerMayHaveMoved()
        }

        func pointAtHandle() {
            let handle = tuck.handleView.accessibilityFrame()
            point(at: CGPoint(x: handle.midX, y: handle.midY))
        }

        func send(_ type: NSEvent.EventType) throws {
            let event = try #require(NSEvent.mouseEvent(
                with: type, location: panel.convertPoint(fromScreen: pointer.place), modifierFlags: [],
                timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber, context: nil, eventNumber: 1,
                clickCount: 1, pressure: 1
            ))
            switch type {
            case .leftMouseDown: window.host.mouseDown(with: event)
            case .leftMouseDragged: window.host.mouseDragged(with: event)
            default: window.host.mouseUp(with: event)
            }
        }

        /// Drags the orb by its center and lets go at `place`.
        func drag(to place: CGPoint) throws {
            pointer.place = window.center
            try send(.leftMouseDown)
            pointer.place = place
            try send(.leftMouseDragged)
            try send(.leftMouseUp)
        }

        func close() { window.close() }
    }

    // MARK: The switch

    @Test func withoutTheSwitchADockedOrbStaysOut() throws {
        let stage = Stage { _, _ in }
        defer { stage.close() }
        try stage.drag(to: TuckArea.center(at: .left, half: stage.window.radius))
        #expect(stage.window.tuckEdge == .left, "only remembered")
        stage.point(at: TuckArea.clear)
        stage.clock.advance(10)
        #expect(!stage.tuck.isTucked && stage.tuck.handle == nil && stage.panel.isVisible && stage.window.isShown)

        stage.base.edit { $0.setTuckAtEdge(true, of: $1) }
        stage.clock.passFold()
        #expect(stage.tuck.isTucked, "turned on while it is docked")
        stage.base.edit { $0.setTuckAtEdge(false, of: $1) }
        #expect(!stage.tuck.isTucked && stage.panel.isVisible)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && stage.tuck.handle?.isVisible == false)
    }

    // MARK: In and out

    @Test func letGoAtAnEdgeItFoldsThereAndComesBackFromItsHandle() throws {
        let stage = Stage()
        defer { stage.close() }
        let window = stage.window
        window.jump(to: TuckArea.middle)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked, "not docked")

        let resting = TuckArea.center(at: .left, half: window.radius)
        try stage.drag(to: CGPoint(x: resting.x + 8, y: resting.y))
        #expect(window.tuckEdge == .left && window.center == resting)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked, "the pointer is still on it")
        stage.point(at: TuckArea.clear)
        stage.clock.advance(0.45)
        #expect(!stage.tuck.isTucked)
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(stage.tuck.isTucked && handle.isVisible && !stage.panel.isVisible)
        #expect(handle.frame.minX == TuckArea.visible.minX && TuckArea.visible.contains(handle.frame))
        #expect(window.center == resting && window.holdsPlace && !window.isShown, "its place is still its own")
        #expect(window.presenter.isPaused && !window.interaction.isVisibleOnScreen && !window.pointer.isRunning)

        stage.pointAtHandle()
        stage.clock.passUnfold()
        #expect(!stage.tuck.isTucked && stage.panel.isVisible && !handle.isVisible)
        #expect(window.isShown && !window.presenter.isPaused && window.pointer.isRunning)
        stage.clock.advance(3)
        #expect(!stage.tuck.isTucked, "the pointer is on its way to the orb")
        try stage.drag(to: TuckArea.middle)
        #expect(window.tuckEdge == nil)
        stage.point(at: TuckArea.clear)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && window.center == TuckArea.middle, "dragged away from the edge it stays")
    }

    @Test func theRestoredEdgeDecidesInACornerAndTheHandleFollowsThePlace() throws {
        let stage = Stage()
        defer { stage.close() }
        let corner = OrbSnap.defaultCenter(radius: stage.window.radius, in: TuckArea.visible)
        stage.window.jump(to: corner)
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(handle.frame.maxX == TuckArea.visible.maxX && handle.frame.height > handle.frame.width, "left and right first")
        stage.window.jump(to: corner, edge: .top)
        #expect(stage.tuck.isTucked && handle.frame.maxY == TuckArea.visible.maxY && handle.frame.width > handle.frame.height)

        stage.window.jump(to: TuckArea.center(at: .right, half: stage.window.radius))
        stage.base.edit { $0.setSize(196, of: $1) }
        #expect(stage.tuck.isTucked && stage.window.center == TuckArea.center(at: .right, half: 98))
        #expect(handle.frame.midY == stage.window.center.y)
    }

    // MARK: What keeps it out

    @Test func aDragOrItsSourceChipKeepsItOut() throws {
        let stage = Stage()
        defer { stage.close() }
        let window = stage.window
        stage.pointer.place = window.center
        try stage.send(.leftMouseDown)
        stage.pointer.place.y += 40
        try stage.send(.leftMouseDragged)
        #expect(window.staysOut)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked)
        try stage.send(.leftMouseUp)
        #expect(!window.staysOut)

        stage.point(at: TuckArea.clear)
        stage.base.edit { $0.setSources(.explicit([.codex]), of: $1) }
        #expect(window.chipPanel.isShown && window.staysOut)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked)
        window.chipPanel.hide()
        stage.tuck.refresh()
        stage.clock.passFold()
        #expect(stage.tuck.isTucked)
        stage.base.edit { $0.setSources(.explicit([.claudeCode]), of: $1) }
        #expect(stage.tuck.isTucked && !window.chipPanel.isShown, "nothing beside an orb that is not there")
    }

    @Test func itsHighlightFromSettingsBringsItOut() async {
        let stage = Stage()
        defer { stage.close() }
        let orbs = stage.base.model.orbs
        stage.clock.passFold()
        #expect(stage.tuck.isTucked)
        orbs.highlightedOrb = stage.window.id
        await settleMainQueue()
        #expect(!stage.tuck.isTucked && stage.panel.isVisible)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked)
        orbs.highlightedOrb = nil
        await settleMainQueue()
        stage.clock.passFold()
        #expect(stage.tuck.isTucked)
    }

    // MARK: Hidden and click-through

    @Test func clickThroughAndHiddenOrbsHaveNoHandle() throws {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(stage.tuck.isTucked && handle.isVisible)
        stage.base.edit { $0.setClickThrough(true, of: $1) }
        #expect(!stage.tuck.isTucked && stage.panel.isVisible, "no pointer could bring it back")
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && !handle.isVisible)
        stage.base.edit { $0.setClickThrough(false, of: $1) }
        stage.clock.passFold()
        #expect(stage.tuck.isTucked && handle.isVisible)

        // `OrbWindowManager` does this for its `visible` and for the master switch.
        stage.window.setShown(false)
        #expect(!stage.tuck.isTucked && !handle.isVisible && !stage.window.holdsPlace)
        stage.clock.advance(5)
        #expect(!handle.isVisible)
        stage.window.setShown(true)
        #expect(stage.window.isShown && stage.panel.isVisible && !handle.isVisible, "out first")
        #expect(!stage.window.presenter.isPaused, "and drawing")
        stage.clock.passFold()
        #expect(stage.tuck.isTucked && handle.isVisible)
    }

    @Test func hiddenWhileIdleItsHandleGoesTooAndActivityBringsItBack() throws {
        let stage = Stage { orbs, id in
            orbs.setTuckAtEdge(true, of: id)
            orbs.setHideWhenIdle(true, of: id)
        }
        defer { stage.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(stage.tuck.isTucked && handle.isVisible && stage.tuck.handleView.reading == .idle)
        stage.base.pass(60)
        #expect(stage.window.isHiddenWhileIdle && !handle.isVisible && !stage.panel.isVisible && stage.window.holdsPlace)
        stage.pointAtHandle()
        stage.clock.advance(2)
        #expect(!handle.isVisible && !stage.panel.isVisible, "nothing under the pointer brings it back")
        stage.point(at: TuckArea.clear)
        stage.base.work()
        #expect(stage.window.isShown && stage.panel.isVisible && !stage.window.presenter.isPaused)
        stage.clock.passFold()
        #expect(stage.tuck.isTucked && handle.isVisible)
        #expect(stage.tuck.handleView.reading.heat != nil, "tucked again, its bar shows the work")
    }

    @Test func fadedWhenIdleItComesOutInFull() throws {
        let stage = Stage { orbs, id in
            orbs.setTuckAtEdge(true, of: id)
            orbs.setFadeWhenIdle(true, of: id)
            orbs.setOpacity(0.6, of: id)
        }
        defer { stage.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        stage.base.pass(61)
        #expect(stage.window.fader.isDimmed && abs(handle.alphaValue - 0.6) < 0.01, "the handle keeps the orb's opacity")
        stage.pointAtHandle()
        stage.clock.passUnfold()
        #expect(!stage.window.interaction.isHovered && stage.window.interaction.isCalledOut)
        stage.base.pass(0)
        #expect(!stage.window.fader.isDimmed, "pointing at the handle is as good as pointing at the orb")
        stage.point(at: TuckArea.clear)
        #expect(!stage.window.interaction.isCalledOut)
    }

    // MARK: What goes with it

    @Test func itsNamePlateGoesWithIt() {
        let stage = Stage { orbs, id in
            orbs.setTuckAtEdge(true, of: id)
            orbs.setName("Work", of: id)
            orbs.setShowName(true, of: id)
        }
        defer { stage.close() }
        let plate = stage.window.nameplate
        let center = stage.window.center
        plate.setSlot(NameplateSlot(side: .below, budget: 180, rect: CGRect(x: center.x - 70, y: center.y - 110, width: 140, height: 30)))
        #expect(plate.isPresenting)
        stage.clock.passFold()
        #expect(stage.tuck.isTucked && !plate.isPresenting)
        stage.pointAtHandle()
        stage.clock.passUnfold()
        #expect(!stage.tuck.isTucked && plate.isPresenting)
    }

    @Test func aTuckedOrbFollowsTheAppearanceOfItsHandle() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        let view = stage.tuck.handleView
        for dark in [true, false, true] {
            view.onAppearanceChange?(dark)
            #expect(view.look.dark == dark && stage.window.presenter.dark == dark)
        }
    }

    @Test func theHandleSaysTheOrbsNameAndSpeed() {
        let stage = Stage()
        defer { stage.close() }
        let model = stage.base.model
        func label(_ name: String) -> String { model.l10n("a11y.tuck.handle", name, SpeedFormat.speed(128)) }
        // Names are written in the model's language.
        model.orbs.activate(model: model)
        stage.base.gauge.snap(to: 128, now: Clock.now)
        #expect(stage.tuck.handleView.accessibilityLabel() == label(model.l10n("app.name")))
        model.orbs.add(copying: stage.window.id)
        model.orbs.setName("Work", of: stage.window.id)
        #expect(stage.tuck.handleView.accessibilityLabel() == label("Work"))
    }
}
