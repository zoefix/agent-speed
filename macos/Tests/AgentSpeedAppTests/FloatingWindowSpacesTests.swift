import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// DESIGN 2b *Spaces*: with `allSpaces` off an orb or a board keeps to the Space it was shown on, other windows may
/// cover it, and what belongs to it goes with it. A board and its effects are one window (issue #137), so no glow stays
/// in front of a covered board, and a board nobody sees leaves an empty canvas.
@Suite("Floating windows and Spaces", .serialized)
@MainActor
struct FloatingWindowSpacesTests {
    /// Records how it was ordered in.
    private final class SpyPanel: NSPanel {
        var orderedInWith: [NSWindow.CollectionBehavior] = []

        override func orderFrontRegardless() {
            orderedInWith.append(collectionBehavior)
            super.orderFrontRegardless()
        }
    }

    /// An orb's window on a Space that no display shows while `elsewhere`.
    private final class ElsewherePanel: NSPanel {
        var elsewhere = false

        override var isOnActiveSpace: Bool { !elsewhere }
        override var occlusionState: NSWindow.OcclusionState { elsewhere ? [] : .visible }
    }

    private static let frame = NSRect(origin: OrbHideWhenIdleWindowTests.away, size: NSSize(width: 80, height: 80))

    private static func board(_ config: BoardConfig = BoardConfig(id: "b", style: .neon)) -> BoardWindowController {
        _ = NSApplication.shared
        return BoardWindowController(config: config, center: OrbHideWhenIdleWindowTests.away, dark: true)
    }

    private static func check(_ window: NSWindow, alwaysOnTop: Bool, allSpaces: Bool, _ name: Comment) {
        let level: NSWindow.Level = alwaysOnTop ? .floating : .normal
        let behavior = window.collectionBehavior
        #expect(window.level == level, name)
        #expect(behavior.contains(.canJoinAllSpaces) == allSpaces, name)
        #expect(behavior.contains(.fullScreenAuxiliary) == allSpaces, name)
        #expect(behavior.contains(.transient) == allSpaces, name)
        #expect(behavior.contains(.managed) != allSpaces, name)
        #expect(!behavior.contains(.moveToActiveSpace), name)
    }

    // MARK: The switch

    @Test(arguments: [true, false], [true, false])
    func aBoardAndItsEffectsAreOneWindowOnTheSpacesItsSwitchesSay(alwaysOnTop: Bool, allSpaces: Bool) {
        let board = Self.board(BoardConfig(id: "b", style: .neon, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces))
        defer { board.close() }
        board.show()
        Self.check(board.panel, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces, "shown")
        #expect(board.host.window === board.panel && board.driver.overlay.window === board.panel)
        #expect(board.panel.childWindows?.isEmpty ?? true, "nothing rides above the board in a window of its own")
        board.keyboardFocusable = true
        Self.check(board.panel, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces, "with keyboard navigation")
        #expect(!board.panel.collectionBehavior.contains(.ignoresCycle))
        board.apply(BoardConfig(id: "b", style: .neon, alwaysOnTop: !alwaysOnTop, allSpaces: !allSpaces))
        Self.check(board.panel, alwaysOnTop: !alwaysOnTop, allSpaces: !allSpaces, "both switches turned")
        board.hide()
        board.show()
        Self.check(board.panel, alwaysOnTop: !alwaysOnTop, allSpaces: !allSpaces, "shown again")
    }

    @Test(arguments: [true, false], [true, false])
    func anOrbsPlateAndChipShareItsSpaces(alwaysOnTop: Bool, allSpaces: Bool) {
        let stage = OrbHideWhenIdleWindowTests.stage { orbs, id in
            orbs.setAlwaysOnTop(alwaysOnTop, of: id)
            orbs.setAllSpaces(allSpaces, of: id)
        }
        defer { stage.window.close() }
        let window = stage.window
        func check(_ alwaysOnTop: Bool, _ allSpaces: Bool) {
            Self.check(stage.panel, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces, "the orb")
            Self.check(window.nameplate.window, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces, "its name plate")
            Self.check(window.chipPanel.panel, alwaysOnTop: alwaysOnTop, allSpaces: allSpaces, "its source chip")
        }
        check(alwaysOnTop, allSpaces)
        // A sources change shows the chip for 2 s.
        stage.edit { orbs, id in orbs.setSources(.explicit([.codex]), of: id) }
        #expect(window.chipPanel.isShown == window.isOnUsersSpace)
        check(alwaysOnTop, allSpaces)
        stage.edit { orbs, id in orbs.setAllSpaces(!allSpaces, of: id) }
        stage.edit { orbs, id in orbs.setAlwaysOnTop(!alwaysOnTop, of: id) }
        check(!alwaysOnTop, !allSpaces)
        window.setShown(false)
        window.setShown(true)
        check(!alwaysOnTop, !allSpaces)
    }

    // MARK: Coming up

    @Test func aWindowTiedToOneSpaceComesUpOnTheUsers() throws {
        _ = NSApplication.shared
        let panel = SpyPanel(contentRect: Self.frame, styleMask: .borderless, backing: .buffered, defer: true)
        panel.isReleasedWhenClosed = false
        defer { panel.close() }
        let oneSpace = FloatingWindowSpaces.behavior(allSpaces: false)
        panel.collectionBehavior = oneSpace
        FloatingWindowSpaces.orderFront(panel)
        #expect(panel.isVisible)
        #expect(try #require(panel.orderedInWith.last).contains(.canJoinAllSpaces), "whatever Space it was last on")
        #expect(panel.collectionBehavior == oneSpace, "and it stays there")

        let everySpace = FloatingWindowSpaces.behavior(allSpaces: true)
        panel.collectionBehavior = everySpace
        FloatingWindowSpaces.orderFront(panel)
        #expect(panel.orderedInWith.last == everySpace && panel.collectionBehavior == everySpace)
    }

    @Test func aPlateWaitsForItsOrbsSpace() {
        let stage = OrbHideWhenIdleWindowTests.stage { orbs, id in
            orbs.setName("Work", of: id)
            orbs.setShowName(true, of: id)
        }
        defer { stage.window.close() }
        let orb = ElsewherePanel(contentRect: Self.frame, styleMask: .borderless, backing: .buffered, defer: true)
        orb.isReleasedWhenClosed = false
        let plate = OrbNameplateController(parent: orb, delegate: stage.window)
        defer {
            plate.close()
            orb.close()
        }
        orb.orderFrontRegardless()
        orb.elsewhere = true
        plate.setContent(stage.window.nameplate.content)
        plate.setSlot(NameplateSlot(side: .below, budget: 180, rect: CGRect(x: Self.frame.minX, y: Self.frame.minY - 30,
                                                                              width: 140, height: 30)))
        plate.setOrbShown(true)
        #expect(plate.isPresenting && !plate.window.isVisible, "ordered in now it would come up without its orb")
        plate.spaceChanged()
        #expect(!plate.window.isVisible, "another Space, but still not the orb's")
        orb.elsewhere = false
        plate.spaceChanged()
        #expect(plate.window.isVisible && plate.window.parent === orb)
    }

    // MARK: A board nobody sees

    @Test func aBoardThatIsNotSeenLeavesNoGlowBehind() {
        let driver = BoardEffectsDriver(style: .neon, side: BoardSize.medium.side)
        driver.update { $0.setHeat(0.8, overdrive: 0, active: true) }
        func drawn() -> Int {
            var scene = OrbScene(capacity: 64)
            driver.overlay.sceneProvider?(&scene, CGSize(width: 420, height: 420), 2, 1000)
            return scene.instanceCount
        }
        #expect(drawn() > 0 && driver.overlay.request.frameClass != .none)
        driver.canRender = false
        #expect(drawn() == 0, "its last frame is empty")
        #expect(driver.overlay.request.frameClass == .none, "and no more follow")
        driver.canRender = true
        #expect(drawn() > 0 && driver.overlay.request.frameClass != .none)
    }

    @Test func aCoveredBoardStopsDrawingUntilItIsSeenAgain() {
        let board = Self.board()
        defer { board.close() }
        var seen = true
        var concealed = 0
        board.canBeSeen = { seen }
        board.mouseLocation = { OrbHideWhenIdleWindowTests.away }
        board.onConceal = { concealed += 1 }
        board.show()
        board.host.mouseEntered(with: BoardIdleFadeTests.mouse(.mouseMoved))
        #expect(board.isRendering && board.interaction.isHovered && concealed == 0)
        seen = false
        board.visibilityChanged()
        #expect(!board.isRendering && concealed == 1, "its tooltip and score card go")
        #expect(!board.interaction.isHovered && board.panel.ignoresMouseEvents)
        board.visibilityChanged()
        #expect(concealed == 1)
        seen = true
        board.visibilityChanged()
        #expect(board.isRendering && !board.panel.ignoresMouseEvents && concealed == 1)
        board.hide()
        #expect(!board.isRendering && concealed == 2)
    }

    // MARK: The pointer

    @Test func clicksBesideTheBoardGoToWhatIsBehindIt() throws {
        let board = Self.board()
        defer { board.close() }
        var mouse = board.center
        func point(at place: CGPoint) {
            mouse = place
            board.pointer.onMove?(place, true)
        }
        board.canBeSeen = { true }
        board.mouseLocation = { mouse }
        #expect(board.panel.ignoresMouseEvents, "nothing takes the pointer before the board shows")
        board.show()
        #expect(!board.panel.ignoresMouseEvents, "the pointer already rests on it")
        point(at: CGPoint(x: board.frame.maxX + 10, y: board.center.y))
        #expect(board.panel.frame.contains(mouse) && board.panel.ignoresMouseEvents, "over the effects beside it")
        point(at: CGPoint(x: board.frame.minX + 4, y: board.center.y))
        #expect(!board.panel.ignoresMouseEvents)
        point(at: CGPoint(x: board.frame.minX + 2, y: board.frame.minY + 2))
        #expect(board.panel.ignoresMouseEvents, "outside its rounded corner")
        point(at: board.center)
        board.apply(BoardConfig(id: "b", style: .neon, clickThrough: true))
        #expect(board.panel.ignoresMouseEvents && !board.pointer.isRunning)

        let stage = try #require(board.panel.contentView)
        let margin = BoardStageView.margin
        #expect(stage.hitTest(NSPoint(x: margin / 2, y: stage.bounds.midY)) == nil)
        #expect(stage.hitTest(NSPoint(x: stage.bounds.midX, y: stage.bounds.midY)) === board.host)
    }
}
