import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// Real panels and host callbacks in a virtual usable area outside the desktop. No posted system events.
@MainActor
@Suite(.serialized)
struct OrbEdgeWindowTests {
    private let area = CGRect(x: -12000, y: -12000, width: 1200, height: 800)

    @Test func releaseHoverAndDragAway() async throws {
        let stage = OrbHideWhenIdleWindowTests.stage { _, _ in }
        let window = stage.window
        defer { window.close() }
        let screen = OrbSnapScreen(frame: area, visibleFrame: area)
        window.screenGeometry = { _ in screen }
        var point = CGPoint(x: area.midX, y: area.midY)
        window.mouseLocation = { point }
        window.jump(to: point)
        let panel = stage.panel
        let tuck = window.tuck
        func send(_ type: NSEvent.EventType) throws {
            let event = try #require(NSEvent.mouseEvent(with: type, location: panel.convertPoint(fromScreen: point),
                modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber,
                context: nil, eventNumber: 1, clickCount: 1, pressure: 1))
            switch type {
            case .leftMouseDown: window.host.mouseDown(with: event)
            case .leftMouseDragged: window.host.mouseDragged(with: event)
            case .leftMouseUp: window.host.mouseUp(with: event)
            default: window.host.mouseMoved(with: event)
            }
        }
        try send(.leftMouseDown)
        point.x = area.minX + window.radius + 12
        try send(.leftMouseDragged)
        #expect(tuck.isBusy && window.interaction.isDragging)
        // The main actor can resume a sleeping test after the fold timer has already fired.
        // Measure the transition itself, preserving the window's real callback.
        let transition = tuck.onChange
        var firstFold: ContinuousClock.Instant?
        tuck.onChange = { folded in
            if folded, firstFold == nil { firstFold = .now }
            transition?(folded)
        }
        let released = ContinuousClock.now
        try send(.leftMouseUp)
        #expect(window.tuckEdge == .left)
        let expanded = window.center
        point.x = area.midX
        try send(.mouseMoved)
        #expect(!tuck.isFolded)
        try await OrbHideWhenIdleWindowTests.waitUntil(timeout: 3) { tuck.isFolded && !panel.isVisible }
        let folded = try #require(firstFold)
        #expect(released.duration(to: folded) >= .milliseconds(500))
        let handle = try #require(tuck.handle)
        #expect(tuck.isFolded && handle.isVisible && !panel.isVisible)
        #expect(handle.ignoresMouseEvents && panel.ignoresMouseEvents)
        #expect(window.holdsPlace && window.center == expanded)
        #expect(area.contains(handle.frame))
        try capture(handle.contentView, name: "folded")
        point = CGPoint(x: handle.frame.midX, y: handle.frame.midY)
        tuck.pointer(at: point, overContent: false)
        #expect(!tuck.isFolded && panel.isVisible && !handle.isVisible)
        try send(.mouseMoved)
        try await Task.sleep(for: .milliseconds(600))
        #expect(!tuck.isFolded && panel.ignoresMouseEvents)
        point = expanded
        try send(.mouseMoved)
        #expect(!panel.ignoresMouseEvents)
        try capture(window.host, name: "expanded")
        try send(.leftMouseDown)
        point.x = area.midX
        try send(.leftMouseDragged)
        try send(.leftMouseUp)
        #expect(window.tuckEdge == nil)
        point.x = area.maxX
        try send(.mouseMoved)
        try await Task.sleep(for: .milliseconds(650))
        #expect(!tuck.isFolded && panel.isVisible)
        #expect(window.center.x == area.midX)
    }

    private func capture(_ view: NSView?, name: String) throws {
        guard let path = ProcessInfo.processInfo.environment["ORB_TUCK_PREVIEW"] else { return }
        let view = try #require(view)
        view.layoutSubtreeIfNeeded()
        let bitmap = try #require(view.bitmapImageRepForCachingDisplay(in: view.bounds))
        view.cacheDisplay(in: view.bounds, to: bitmap)
        // cacheDisplay captures the AppKit body but not the CAMetalLayer. Render that same canvas offscreen.
        if let host = view as? OrbHostView {
            let scale = CGFloat(bitmap.pixelsWide) / host.bounds.width
            var scene = OrbScene(capacity: 2048)
            host.canvas.sceneProvider?(&scene, host.bounds.size, scale, Clock.now)
            let image = try #require(OrbSnapshot.image(scene, side: host.bounds.width, scale: scale))
            let context = try #require(NSGraphicsContext(bitmapImageRep: bitmap))
            context.cgContext.draw(image, in: host.bounds)
        }
        let bytes = try #require(bitmap.representation(using: .png, properties: [:]))
        try bytes.write(to: URL(fileURLWithPath: path).appendingPathComponent("\(name).png"))
    }
}
