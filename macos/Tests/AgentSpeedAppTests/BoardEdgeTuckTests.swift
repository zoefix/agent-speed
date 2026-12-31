import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

@MainActor
@Suite("Board edge tuck")
struct BoardEdgeTuckTests {
    private func snapshot(_ view: NSView, name: String) throws {
        guard let directory = ProcessInfo.processInfo.environment["BOARD_TUCK_SNAPSHOTS"] else { return }
        let bitmap = try #require(view.bitmapImageRepForCachingDisplay(in: view.bounds))
        view.cacheDisplay(in: view.bounds, to: bitmap)
        let data = try #require(bitmap.representation(using: .png, properties: [:]))
        try data.write(to: URL(fileURLWithPath: directory).appendingPathComponent(name + ".png"))
    }

    // Real panels on a synthetic display outside the desktop. Never move the system pointer.
    @Test func dragFoldHoverAndDetach() async throws {
        _ = NSApplication.shared
        let frame = CGRect(x: (NSScreen.screens.map(\.frame.minX).min() ?? 0) - 3000, y: 0, width: 1440, height: 900)
        let visible = frame.insetBy(dx: 32, dy: 40)
        let middle = CGPoint(x: visible.midX, y: visible.midY)
        let board = BoardWindowController(config: BoardConfig(id: "test", style: .neon), center: middle, dark: true)
        defer { board.close() }
        board.displays = { [OrbSnapScreen(frame: frame, visibleFrame: visible)] }
        var mouse = middle
        board.pointer = { mouse }
        board.reduceMotion = true
        var saved: CGPoint?
        board.onMoved = { saved = $0 }
        board.show()
        let host = board.host
        let event = BoardIdleFadeTests.mouse
        host.mouseDown(with: event(.leftMouseDown))
        mouse.x = visible.minX + board.side / 2 + 24
        host.mouseDragged(with: event(.leftMouseDragged))
        host.mouseUp(with: event(.leftMouseUp))
        let resting = try #require(saved)
        #expect(resting.x == visible.minX + board.side / 2 + OrbSnap.margin)
        #expect(board.tuckEdge == .left)
        mouse = middle
        let left = ContinuousClock.now
        var foldedAt: ContinuousClock.Instant?
        board.onFold = { foldedAt = .now }
        host.mouseExited(with: event(.mouseMoved))
        #expect(!board.tuck.isFolded)
        try await Task.sleep(for: .milliseconds(650))
        let folded = try #require(foldedAt)
        #expect(left.duration(to: folded) >= .milliseconds(480))
        let handle = try #require(board.tuck.handle)
        #expect(board.tuck.isFolded && handle.isVisible && handle.ignoresMouseEvents)
        #expect(!board.panel.isVisible && !board.effectsPanel.isVisible && !board.isRendering)
        #expect(handle.frame.minX == visible.minX && visible.contains(handle.frame))
        try snapshot(try #require(handle.contentView), name: "board-handle")
        #expect(board.center == resting)
        mouse = CGPoint(x: handle.frame.midX, y: handle.frame.midY)
        board.tuck.pointer(at: mouse, overContent: false)
        #expect(!handle.isVisible && board.panel.isVisible && board.effectsPanel.parent === board.panel)
        if ProcessInfo.processInfo.environment["BOARD_TUCK_SNAPSHOTS"] != nil {
            let feed = BoardSimFeed(simulation: BoardSimulation(scenario: "team"), style: .neon, size: .medium,
                                    dark: true, l10n: BoardSimFeed.harnessLocalizer())
            for _ in 0..<40 { feed.step() }
            host.content.apply(feed.takeItems(), animated: false, crossfade: nil)
            try snapshot(host, name: "board-expanded")
        }
        mouse = resting
        host.mouseEntered(with: event(.mouseMoved))
        board.onContextMenu = { _ in #expect(board.tuck.isBusy) }
        host.rightMouseDown(with: event(.rightMouseDown))
        #expect(!board.tuck.isBusy)
        host.mouseDown(with: event(.leftMouseDown))
        mouse = middle
        host.mouseExited(with: event(.mouseMoved))
        host.mouseDragged(with: event(.leftMouseDragged))
        try await Task.sleep(for: .milliseconds(600))
        #expect(!board.tuck.isFolded && board.tuck.isBusy)
        host.mouseUp(with: event(.leftMouseUp))
        #expect(saved == middle && board.tuckEdge == nil)
        try await Task.sleep(for: .milliseconds(600))
        #expect(!handle.isVisible && board.panel.isVisible)
        try snapshot(host, name: "board-detached")
    }

    @Test func restoredEdgeFollowsResizeAndRespectsVisibility() async throws {
        _ = NSApplication.shared
        let x = (NSScreen.screens.map(\.frame.minX).min() ?? 0) - 3000
        let visible = CGRect(x: x, y: 40, width: 1200, height: 800)
        let center = OrbSnap.defaultCenter(radius: 170, in: visible)
        var config = BoardConfig(id: "test", style: .timing)
        let board = BoardWindowController(config: config, center: center, dark: false)
        defer { board.close() }
        board.displays = { [OrbSnapScreen(frame: visible, visibleFrame: visible)] }
        board.show()
        #expect(board.tuck.handle == nil)
        board.move(to: center, animated: false, tuckEdge: .top)
        try await Task.sleep(for: .milliseconds(850))
        let handle = try #require(board.tuck.handle)
        #expect(handle.isVisible && handle.frame.maxY == visible.maxY)
        // Other suites may hold the main actor past the fold timer's deadline.
        try await Task.sleep(for: .milliseconds(300))
        #expect(!board.panel.isVisible && !board.effectsPanel.isVisible)
        config.size = .large
        board.apply(config)
        #expect(handle.frame.midX == board.center.x && board.panel.frame.maxY == visible.maxY - OrbSnap.defaultInset)
        config.clickThrough = true
        board.apply(config)
        #expect(!handle.isVisible && board.panel.isVisible && board.panel.ignoresMouseEvents)
        config.clickThrough = false
        board.apply(config)
        // Interrupt the fold as soon as it starts, before the 180 ms fade has finished.
        try await OrbHideWhenIdleWindowTests.waitUntil(timeout: 3) { board.tuck.isFolded }
        #expect(handle.isVisible)
        #expect(board.panel.ignoresMouseEvents)
        board.hide()
        #expect(!handle.isVisible && !board.panel.isVisible && !board.effectsPanel.isVisible)
        board.show()
        try await Task.sleep(for: .milliseconds(250))
        #expect(board.tuckEdge == .top && board.panel.isVisible && !board.panel.ignoresMouseEvents)
        #expect(board.panel.alphaValue == 1)
        #expect(board.effectsPanel.alphaValue == 1)
    }
}
