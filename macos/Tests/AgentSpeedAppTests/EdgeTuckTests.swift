import AgentSpeedCore
import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// DESIGN 2 *Tuck into the edge* with a window of its own, a pointer the test moves and a clock it steps: when a window
/// folds and comes out, that a fold turns back from where it is, and what its handle does meanwhile.
@Suite("Edge tuck", .serialized)
@MainActor
struct EdgeTuckTests {
    @MainActor
    final class Owner: EdgeTuckOwner {
        var mouseLocation: () -> CGPoint = { TuckArea.middle }
        var body = CGRect.zero
        var reduceMotion = false
        var staysOut = false
        var alpha: CGFloat = 1
        /// The controllers read the pointer again here.
        var onChange: () -> Void = {}
        let gauge = LiveGauge()
        let accessibleContent = NSView()

        var handleReading: EdgeHandleReading { EdgeHandleReading(gauge) }
        var handleLabel: String { "Show Work, 128 tokens per second" }
        func covers(_ point: CGPoint) -> Bool { body.contains(point) }
        func tuckChanged() { onChange() }
        func setTuckAlpha(_ share: CGFloat) { alpha = share }
    }

    @MainActor
    struct Stage {
        let clock = ManualTuckClock()
        let owner = Owner()
        let window = OrbPanel()
        let tuck: EdgeTuck
        let place: EdgeTuck.Place

        /// A window 148 pt wide, 12 pt from the middle of `edge`, with the pointer away from it.
        init(_ edge: OrbDockedEdge = .right) {
            _ = NSApplication.shared
            let center = TuckArea.center(at: edge, half: 74)
            let body = CGRect(x: center.x - 74, y: center.y - 74, width: 148, height: 148)
            place = EdgeTuck.Place(edge: edge, body: body, visible: TuckArea.visible)
            let content = NSView()
            content.wantsLayer = true
            window.contentView = content
            window.setFrame(body.insetBy(dx: -37, dy: -37), display: false)
            window.apply(alwaysOnTop: true, allSpaces: true)
            window.orderFrontRegardless()
            let tuck = EdgeTuck(window: window, clock: clock)
            self.tuck = tuck
            owner.body = body
            owner.onChange = { [weak tuck] in tuck?.refresh() }
            tuck.owner = owner
            tuck.isInSight = { _ in true }
            tuck.setWindow(alwaysOnTop: true, allSpaces: true, opacity: 0.8, look: EdgeHandleLook())
            tuck.update(place: place, shown: true)
        }

        func point(at location: CGPoint) {
            owner.mouseLocation = { location }
            tuck.refresh()
        }

        var layer: CALayer { window.contentView!.layer! }
        var onHandle: CGPoint { CGPoint(x: place.handle.midX, y: place.handle.midY) }

        func close() {
            tuck.close()
            window.close()
        }
    }

    // MARK: Folding

    @Test func itFoldsHalfASecondAfterThePointerLeft() throws {
        let stage = Stage()
        defer { stage.close() }
        stage.point(at: stage.place.center)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && stage.tuck.handle == nil, "never under the pointer")
        stage.point(at: TuckArea.middle)
        stage.clock.advance(0.45)
        #expect(!stage.tuck.isTucked)
        stage.clock.advance(0.1)
        #expect(stage.tuck.isTucked && stage.tuck.isMoving && stage.window.isVisible)
        let handle = try #require(stage.tuck.handle)
        #expect(handle.isVisible)
        stage.clock.advance(0.3)
        #expect(!stage.tuck.isMoving && !stage.window.isVisible, "a tucked window is off the screen")
        #expect(stage.owner.alpha == 0 && abs(handle.alphaValue - 0.8) < 0.01, "the handle has the window's opacity")
        let frames = stage.clock.framesGiven
        #expect(frames <= 16, "0.22 s of motion")
        stage.clock.advance(10)
        #expect(stage.clock.framesGiven == frames, "and then no frames")
    }

    @Test func anythingGoingOnWithTheWindowStartsTheHalfSecondAgain() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.advance(0.4)
        stage.owner.staysOut = true
        stage.tuck.refresh()
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked)
        stage.owner.staysOut = false
        stage.tuck.refresh()
        stage.clock.advance(0.45)
        #expect(!stage.tuck.isTucked)
        stage.point(at: stage.place.center)
        stage.point(at: TuckArea.middle)
        stage.clock.advance(0.45)
        #expect(!stage.tuck.isTucked, "the pointer came back in between")
        stage.clock.advance(0.1)
        #expect(stage.tuck.isTucked)
    }

    @Test func nothingFoldsWithoutAPlaceOrWhileHidden() {
        let stage = Stage()
        defer { stage.close() }
        stage.tuck.update(place: nil, shown: true)
        stage.clock.advance(2)
        #expect(!stage.tuck.isTucked)
        stage.tuck.update(place: stage.place, shown: false)
        stage.clock.advance(2)
        #expect(!stage.tuck.isTucked && stage.tuck.handle == nil)
        stage.tuck.update(place: stage.place, shown: true)
        stage.clock.passFold()
        #expect(stage.tuck.isTucked, "the switch turned on while it is docked tucks it")
    }

    // MARK: Coming out

    @Test(arguments: OrbDockedEdge.allCases)
    func theHandleGrowsUnderThePointerThenTheWindowComesOut(edge: OrbDockedEdge) throws {
        let stage = Stage(edge)
        defer { stage.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(handle.ignoresMouseEvents && !stage.tuck.handleView.isGrown)
        #expect(TuckArea.visible.contains(handle.frame), "inside the usable area of its own display")
        // Only a pass over it: it shrinks again.
        stage.point(at: stage.onHandle)
        #expect(stage.tuck.handleView.isGrown && !handle.ignoresMouseEvents && stage.tuck.isTucked)
        stage.clock.advance(0.08)
        stage.point(at: TuckArea.middle)
        stage.clock.advance(1)
        #expect(stage.tuck.isTucked && !stage.tuck.handleView.isGrown && handle.ignoresMouseEvents)
        // The target reaches 16 pt in and 6 pt past the handle's ends.
        let target = stage.place.target
        stage.point(at: CGPoint(x: edge == .right ? target.minX : target.maxX, y: edge == .top ? target.minY : target.maxY))
        stage.clock.advance(0.13)
        #expect(!stage.tuck.isTucked && stage.window.isVisible && stage.tuck.isMoving)
        stage.clock.passUnfold()
        #expect(!stage.tuck.isMoving && !handle.isVisible && !stage.tuck.handleView.isGrown)
        #expect(stage.owner.alpha == 1 && CATransform3DIsIdentity(stage.layer.transform))
        stage.clock.advance(3)
        #expect(!stage.tuck.isTucked, "the pointer is between the handle and the window")
        stage.point(at: stage.place.center)
        stage.clock.advance(3)
        #expect(!stage.tuck.isTucked)
        stage.point(at: TuckArea.middle)
        stage.clock.passFold()
        #expect(stage.tuck.isTucked, "and away again it goes back")
    }

    @Test func aClickOnTheHandleDoesNotWaitForIt() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        stage.point(at: stage.onHandle)
        stage.tuck.handleView.mouseDown(with: BoardIdleFadeTests.mouse(.leftMouseDown))
        #expect(!stage.tuck.isTucked && stage.window.isVisible)
    }

    @Test func aFoldTurnsBackFromWhereItIsWhenThePointerReturns() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.advance(0.5 + 0.18)
        #expect(stage.tuck.isTucked && stage.tuck.isMoving)
        let folded = stage.layer.transform
        let alpha = stage.owner.alpha
        #expect(folded.m11 < 0.8 && alpha > 0 && alpha < 1, "well on its way")
        stage.point(at: stage.place.center)
        #expect(!stage.tuck.isTucked && stage.tuck.isMoving && stage.window.isVisible)
        #expect(abs(stage.layer.transform.m11 - folded.m11) < 0.02, "no jump")
        #expect(abs(stage.owner.alpha - alpha) < 0.05)
        stage.clock.advance(0.1)
        #expect(stage.layer.transform.m11 > folded.m11 && stage.owner.alpha > alpha)
        stage.clock.advance(1.2)
        #expect(!stage.tuck.isMoving && stage.owner.alpha == 1 && CATransform3DIsIdentity(stage.layer.transform))
        #expect(stage.window.isVisible && stage.tuck.handle?.isVisible == false)
    }

    @Test func aHandleOutOfSightDoesNotAnswerThePointer() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        stage.tuck.isInSight = { _ in false }
        stage.point(at: stage.onHandle)
        stage.clock.advance(1)
        #expect(stage.tuck.isTucked, "another window covers it")
        stage.tuck.isInSight = { _ in true }
        stage.tuck.refresh()
        stage.clock.advance(0.2)
        #expect(!stage.tuck.isTucked)
    }

    @Test func itComesOutWhenItMustNotTuckAnyMore() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        stage.owner.staysOut = true
        stage.tuck.refresh()
        #expect(!stage.tuck.isTucked && stage.window.isVisible, "ringed from Settings")
        stage.owner.staysOut = false
        stage.tuck.refresh()
        stage.clock.advance(3)
        #expect(stage.tuck.isTucked)
        stage.tuck.update(place: nil, shown: true)
        #expect(!stage.tuck.isTucked && stage.window.isVisible, "switched off")
        stage.clock.advance(3)
        #expect(!stage.tuck.isTucked && stage.tuck.handle?.isVisible == false)
    }

    @Test func hiddenTheHandleGoesAtOnceAndTheWindowStartsAfresh() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        stage.window.orderOut(nil)
        stage.tuck.update(place: stage.place, shown: false)
        #expect(!stage.tuck.isTucked && stage.tuck.handle?.isVisible == false)
        #expect(stage.owner.alpha == 1 && CATransform3DIsIdentity(stage.layer.transform))
        stage.point(at: stage.onHandle)
        stage.clock.advance(2)
        #expect(!stage.window.isVisible, "nothing under the pointer brings a hidden window back")
        // Mid-fold too.
        stage.window.orderFrontRegardless()
        stage.point(at: TuckArea.middle)
        stage.tuck.update(place: stage.place, shown: true)
        stage.clock.advance(0.6)
        #expect(stage.tuck.isMoving)
        stage.tuck.update(place: stage.place, shown: false)
        #expect(!stage.tuck.isMoving && !stage.clock.isAnimating && CATransform3DIsIdentity(stage.layer.transform))
    }

    // MARK: Motion

    @Test func theDrawingEndsUpOnTheHandleAndTheWindowStaysInItsPlace() {
        let stage = Stage(.left)
        defer { stage.close() }
        let frame = stage.window.frame
        stage.clock.passFold()
        #expect(stage.window.frame == frame, "its place never changes")
        let transform = stage.layer.transform
        #expect(abs(transform.m11 - 10.0 / 148) < 0.001 && abs(transform.m22 - 56.0 / 148) < 0.001)
        // A corner of the window's square lands on the same corner of the handle, whatever point the layer turns about.
        for anchor in [CGPoint.zero, CGPoint(x: 0.5, y: 0.5)] {
            let t = EdgeTuck.transform(drawing: stage.place.body, at: stage.place.handle, in: frame, anchor: anchor)
            let pivot = CGPoint(x: frame.minX + anchor.x * frame.width, y: frame.minY + anchor.y * frame.height)
            let corner = CGPoint(x: stage.place.body.maxX - pivot.x, y: stage.place.body.minY - pivot.y)
            #expect(abs(corner.x * t.m11 + t.m41 + pivot.x - stage.place.handle.maxX) < 0.001)
            #expect(abs(corner.y * t.m22 + t.m42 + pivot.y - stage.place.handle.minY) < 0.001)
        }
    }

    @Test func reduceMotionCrossfadesInPlace() {
        let stage = Stage()
        defer { stage.close() }
        stage.owner.reduceMotion = true
        stage.clock.advance(0.5 + 0.08)
        #expect(stage.tuck.isMoving && CATransform3DIsIdentity(stage.layer.transform))
        #expect(stage.owner.alpha > 0 && stage.owner.alpha < 1)
        stage.clock.advance(0.1)
        #expect(!stage.tuck.isMoving && stage.owner.alpha == 0 && !stage.window.isVisible)
        stage.point(at: stage.onHandle)
        stage.clock.advance(0.13 + 0.17)
        #expect(!stage.tuck.isMoving && stage.owner.alpha == 1 && stage.window.isVisible)
    }

    @Test func withoutADisplayToMoveOnItCuts() {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.hasDisplay = false
        stage.clock.advance(0.55)
        #expect(stage.tuck.isTucked && !stage.tuck.isMoving && !stage.window.isVisible)
        stage.point(at: stage.onHandle)
        stage.clock.advance(0.15)
        #expect(!stage.tuck.isTucked && stage.window.isVisible && stage.owner.alpha == 1)
    }

    // MARK: The handle's window

    @Test func theHandleFollowsTheWindowsOptionsAndPlace() throws {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(handle.level == .floating && handle.collectionBehavior == FloatingWindowSpaces.behavior(allSpaces: true))
        stage.tuck.setWindow(alwaysOnTop: false, allSpaces: false, opacity: 0.5, look: EdgeHandleLook(dark: false))
        #expect(handle.level == .normal && handle.collectionBehavior == FloatingWindowSpaces.behavior(allSpaces: false))
        #expect(abs(handle.alphaValue - 0.5) < 0.01 && !stage.tuck.handleView.look.dark)
        var moved = stage.place
        moved.body = moved.body.offsetBy(dx: 0, dy: -200)
        let before = handle.frame
        stage.tuck.update(place: moved, shown: true)
        #expect(handle.frame == before.offsetBy(dx: 0, dy: -200) && stage.tuck.isTucked)
    }

    // MARK: The live bar

    @Test func theBarFollowsTheHeatAtMostTwiceASecond() async {
        let stage = Stage()
        defer { stage.close() }
        let gauge = stage.owner.gauge
        gauge.redline = 100
        stage.clock.passFold()
        stage.clock.advance(0.5)
        let view = stage.tuck.handleView
        #expect(view.reading == .idle)
        gauge.snap(to: 100, now: Clock.now)
        await settleMainQueue()
        #expect(view.reading == EdgeHandleReading(heat: 1, glows: true))
        // Two more values within half a second of the clock: one update, with the later of them.
        gauge.snap(to: 10, now: Clock.now)
        await settleMainQueue()
        gauge.snap(to: 0, now: Clock.now)
        await settleMainQueue()
        #expect(view.reading.heat == 1)
        stage.clock.advance(0.55)
        #expect(view.reading == .idle)
    }

    // MARK: Accessibility

    @Test func theHandleIsAButtonThatKeepsTheWindowOutUntilTheFocusLeaves() async {
        let stage = Stage()
        defer { stage.close() }
        stage.clock.passFold()
        let view = stage.tuck.handleView
        #expect(view.isAccessibilityElement() && view.accessibilityRole() == .button)
        #expect(view.accessibilityLabel() == "Show Work, 128 tokens per second")
        #expect(view.accessibilityFrame() == stage.place.handle)
        #expect(view.accessibilityPerformPress())
        #expect(!stage.tuck.isTucked && stage.window.isVisible)
        stage.tuck.refresh()
        stage.clock.advance(20)
        #expect(!stage.tuck.isTucked, "the pointer is away, but the focus is here")
        NotificationCenter.default.post(name: NSWindow.didBecomeKeyNotification, object: stage.window)
        await settleMainQueue()
        stage.tuck.refresh()
        stage.clock.advance(2)
        #expect(!stage.tuck.isTucked, "the window itself took the keyboard")
        let other = NSWindow(contentRect: stage.place.body, styleMask: .borderless, backing: .buffered, defer: true)
        other.isReleasedWhenClosed = false
        NotificationCenter.default.post(name: NSWindow.didBecomeKeyNotification, object: other)
        await settleMainQueue()
        stage.clock.passFold()
        #expect(stage.tuck.isTucked, "another window took it")
        // The pointer decides again once it was on the window.
        _ = view.accessibilityPerformPress()
        stage.point(at: stage.place.center)
        stage.point(at: TuckArea.middle)
        stage.clock.passFold()
        #expect(stage.tuck.isTucked)
        other.close()
    }
}
