import AppKit
import QuartzCore

/// A pending delay or a running series of frames.
@MainActor
protocol EdgeTuckTask: AnyObject {
    func cancel()
}

/// Time as `EdgeTuck` uses it: its delays and the frames of its motion. Tests step one of their own.
@MainActor
protocol EdgeTuckClock: AnyObject {
    var now: TimeInterval { get }
    func after(_ seconds: TimeInterval, _ action: @escaping @MainActor () -> Void) -> EdgeTuckTask
    /// Calls `frame` with the time of every refresh of the display nearest to `point`; nil without a display.
    func frames(near point: CGPoint, _ frame: @escaping @MainActor (TimeInterval) -> Void) -> EdgeTuckTask?
}

/// Timers on the main run loop and a display link that runs only while a window moves.
@MainActor
final class EdgeTuckSystemClock: EdgeTuckClock {
    @MainActor
    private final class Delay: EdgeTuckTask {
        private let timer: Timer

        init(_ seconds: TimeInterval, _ action: @escaping @MainActor () -> Void) {
            timer = Timer(timeInterval: seconds, repeats: false) { _ in MainActor.assumeIsolated { action() } }
            RunLoop.main.add(timer, forMode: .common)
        }

        func cancel() { timer.invalidate() }
    }

    @MainActor
    private final class Frames: NSObject, EdgeTuckTask {
        private let frame: @MainActor (TimeInterval) -> Void
        private var link: CADisplayLink?

        init(on screen: NSScreen, _ frame: @escaping @MainActor (TimeInterval) -> Void) {
            self.frame = frame
            super.init()
            let link = screen.displayLink(target: self, selector: #selector(tick(_:)))
            link.add(to: .main, forMode: .common)
            self.link = link
        }

        /// The link keeps its target until it is invalidated.
        func cancel() {
            link?.invalidate()
            link = nil
        }

        @objc private func tick(_ link: CADisplayLink) { frame(link.targetTimestamp) }
    }

    var now: TimeInterval { CACurrentMediaTime() }

    func after(_ seconds: TimeInterval, _ action: @escaping @MainActor () -> Void) -> EdgeTuckTask {
        Delay(seconds, action)
    }

    func frames(near point: CGPoint, _ frame: @escaping @MainActor (TimeInterval) -> Void) -> EdgeTuckTask? {
        OrbWindowController.screen(containing: point).map { Frames(on: $0, frame) }
    }
}
