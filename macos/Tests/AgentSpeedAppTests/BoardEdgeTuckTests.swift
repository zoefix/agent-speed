import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// DESIGN 2 *Tuck into the edge* on a board's own window (2c), dragged and let go as a user does on a display far from
/// the desktop. Without its switch nothing about a docked board changes.
@Suite("Board edge tuck", .serialized)
@MainActor
struct BoardEdgeTuckTests {
    @MainActor
    final class Stage {
        let clock: ManualTuckClock
        let board: BoardWindowController
        var pointer = TuckArea.clear
        var saved: CGPoint?
        var concealed = 0

        /// Docked in the middle of `edge`, the pointer away from it.
        init(_ config: BoardConfig = BoardConfig(id: "b", style: .neon, tuckAtEdge: true), at edge: OrbDockedEdge = .right) {
            _ = NSApplication.shared
            let clock = ManualTuckClock()
            let center = TuckArea.center(at: edge, half: CGFloat(config.size.side) / 2)
            let board = BoardWindowController(config: config, center: center, dark: true, tuckClock: clock)
            self.clock = clock
            self.board = board
            board.displays = { [OrbSnapScreen(frame: TuckArea.visible, visibleFrame: TuckArea.visible)] }
            board.mouseLocation = { [weak self] in self?.pointer ?? TuckArea.clear }
            board.onMoved = { [weak self] in self?.saved = $0 }
            board.onConceal = { [weak self] in self?.concealed += 1 }
            board.canBeSeen = { true }
            board.tuck.isInSight = { _ in true }
            // Dragged, the board is where the pointer is, without a spring.
            board.reduceMotion = true
            board.show()
        }

        var tuck: EdgeTuck { board.tuck }

        func point(at place: CGPoint) {
            pointer = place
            board.pointerMayHaveMoved()
        }

        func pointAtHandle() {
            let handle = tuck.handleView.accessibilityFrame()
            point(at: CGPoint(x: handle.midX, y: handle.midY))
        }

        /// Drags the board by its center and lets go at `place`.
        func drag(to place: CGPoint) {
            pointer = board.center
            board.host.mouseDown(with: BoardIdleFadeTests.mouse(.leftMouseDown))
            pointer = place
            board.host.mouseDragged(with: BoardIdleFadeTests.mouse(.leftMouseDragged))
            board.host.mouseUp(with: BoardIdleFadeTests.mouse(.leftMouseUp))
        }
    }

    // MARK: The switch

    @Test func withoutTheSwitchADockedBoardStaysOutAsItWas() {
        let stage = Stage(BoardConfig(id: "b", style: .neon))
        let board = stage.board
        defer { board.close() }
        let resting = TuckArea.center(at: .left, half: board.side / 2)
        stage.drag(to: resting)
        #expect(stage.saved == resting && board.tuckEdge == .left, "only remembered")
        stage.point(at: TuckArea.clear)
        stage.clock.advance(10)
        #expect(!stage.tuck.isTucked && stage.tuck.handle == nil && board.panel.isVisible && board.isRendering)
        board.apply(BoardConfig(id: "b", style: .neon, size: .small))
        #expect(board.center == resting, "a new size keeps its center")
        board.apply(BoardConfig(id: "b", style: .neon, size: .small, tuckAtEdge: true))
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && board.panel.isVisible, "smaller now, it is not docked any more")
    }

    // MARK: In and out

    @Test func letGoAtAnEdgeItFoldsThereAndComesBackFromItsHandle() throws {
        let stage = Stage()
        let board = stage.board
        defer { board.close() }
        let resting = TuckArea.center(at: .left, half: board.side / 2)
        stage.drag(to: CGPoint(x: resting.x + 10, y: resting.y))
        #expect(stage.saved == resting && board.tuckEdge == .left)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked, "the pointer is still on it")
        stage.point(at: TuckArea.clear)
        stage.clock.advance(0.45)
        #expect(!stage.tuck.isTucked)
        stage.clock.advance(0.1)
        #expect(stage.tuck.isTucked && stage.tuck.isMoving && board.isRendering, "it goes on living while it folds")
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(handle.isVisible && !board.panel.isVisible && !board.isRendering && !board.pointer.isRunning)
        #expect(stage.concealed == 1, "its tooltip and score card go with it")
        #expect(handle.frame.minX == TuckArea.visible.minX && TuckArea.visible.contains(handle.frame))
        #expect(board.center == resting && board.holdsPlace, "its place is still its own")

        stage.pointAtHandle()
        stage.clock.passUnfold()
        #expect(!stage.tuck.isTucked && board.panel.isVisible && board.isRendering && !handle.isVisible)
        #expect(board.interaction.isCalledOut && !board.interaction.isHovered)
        stage.drag(to: TuckArea.middle)
        #expect(stage.saved == TuckArea.middle && board.tuckEdge == nil)
        stage.point(at: TuckArea.clear)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && board.panel.isVisible, "dragged away from the edge it stays")
    }

    @Test func aNewSizeKeepsItDockedAndLevelWithItsHandle() throws {
        let stage = Stage(at: .top)
        let board = stage.board
        defer { board.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(stage.tuck.isTucked && handle.frame.maxY == TuckArea.visible.maxY && handle.frame.midX == board.center.x)
        board.apply(BoardConfig(id: "b", style: .neon, size: .large, tuckAtEdge: true))
        #expect(stage.tuck.isTucked && board.center == TuckArea.center(at: .top, half: 210))
        #expect(handle.frame.maxY == TuckArea.visible.maxY && handle.frame.midX == board.center.x)
    }

    @Test func itsCardKeepsItOut() {
        let stage = Stage()
        defer { stage.board.close() }
        var card = true
        stage.board.holdsCard = { card }
        stage.tuck.refresh()
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked)
        card = false
        stage.tuck.refresh()
        stage.clock.passFold()
        #expect(stage.tuck.isTucked)
    }

    // MARK: Hidden and click-through

    @Test func clickThroughAndHiddenBoardsHaveNoHandle() throws {
        let stage = Stage()
        let board = stage.board
        defer { board.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(stage.tuck.isTucked && handle.isVisible)
        board.apply(BoardConfig(id: "b", style: .neon, clickThrough: true, tuckAtEdge: true))
        #expect(!stage.tuck.isTucked && board.panel.isVisible && board.panel.ignoresMouseEvents)
        stage.clock.advance(5)
        #expect(!stage.tuck.isTucked && !handle.isVisible)
        board.apply(BoardConfig(id: "b", style: .neon, tuckAtEdge: true))
        stage.clock.passFold()
        #expect(stage.tuck.isTucked && handle.isVisible)

        board.hide()
        #expect(!stage.tuck.isTucked && !handle.isVisible && !board.panel.isVisible && !board.holdsPlace)
        stage.clock.advance(5)
        #expect(!handle.isVisible)
        board.show()
        #expect(board.panel.isVisible && board.isRendering && !handle.isVisible, "out first")
        stage.clock.passFold()
        #expect(stage.tuck.isTucked && handle.isVisible)
    }

    @Test func theHandleHasItsOpacityAndItComesBackAtItsOwn() throws {
        let stage = Stage(BoardConfig(id: "b", style: .neon, opacity: 0.8, fadeWhenIdle: true, tuckAtEdge: true))
        let board = stage.board
        defer { board.close() }
        stage.clock.passFold()
        let handle = try #require(stage.tuck.handle)
        #expect(abs(handle.alphaValue - 0.8) < 0.01 && board.panel.alphaValue < 0.01)
        board.setDimmed(true)
        #expect(abs(handle.alphaValue - 0.8) < 0.01 && board.panel.alphaValue < 0.01, "faded when idle, the handle stays as it is")
        board.setDimmed(false)
        stage.pointAtHandle()
        stage.clock.passUnfold()
        #expect(abs(board.panel.alphaValue - 0.8) < 0.01)
    }

    @Test func theHandleShowsTheBoardsSpeedAndSaysItsName() {
        let stage = Stage()
        defer { stage.board.close() }
        stage.board.handleReadingProvider = { EdgeHandleReading(heat: 0.4) }
        stage.board.handleLabelProvider = { "Show Leaderboard, 90 tokens per second" }
        stage.clock.passFold()
        #expect(stage.tuck.handleView.reading == EdgeHandleReading(heat: 0.4))
        #expect(stage.tuck.handleView.accessibilityLabel() == "Show Leaderboard, 90 tokens per second")
        #expect(stage.tuck.handleView.look == EdgeHandleLook(dark: true))
        stage.board.increaseContrast = true
        stage.board.reduceTransparency = true
        stage.board.dark = false
        #expect(stage.tuck.handleView.look == EdgeHandleLook(dark: false, solid: true, increaseContrast: true))
    }
}
