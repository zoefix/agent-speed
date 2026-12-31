import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// A clock the test moves: delays come due and a running motion gets its frames, 60 a second.
@MainActor
final class ManualTuckClock: EdgeTuckClock {
    @MainActor
    private final class Item: EdgeTuckTask {
        let due: TimeInterval
        let run: @MainActor (TimeInterval) -> Void
        private(set) var isOver = false

        init(due: TimeInterval, run: @escaping @MainActor (TimeInterval) -> Void) {
            self.due = due
            self.run = run
        }

        func cancel() { isOver = true }
    }

    private(set) var now: TimeInterval = 1000
    private var delays: [Item] = []
    private var motions: [Item] = []
    private(set) var framesGiven = 0
    /// False: no display to animate on.
    var hasDisplay = true

    var isAnimating: Bool { motions.contains { !$0.isOver } }

    func after(_ seconds: TimeInterval, _ action: @escaping @MainActor () -> Void) -> EdgeTuckTask {
        let item = Item(due: now + seconds) { _ in action() }
        delays.append(item)
        return item
    }

    func frames(near point: CGPoint, _ frame: @escaping @MainActor (TimeInterval) -> Void) -> EdgeTuckTask? {
        guard hasDisplay else { return nil }
        let item = Item(due: now, run: frame)
        motions.append(item)
        return item
    }

    func advance(_ seconds: TimeInterval) {
        let end = now + seconds
        while now < end - 1e-9 {
            now = min(end, now + 1.0 / 60)
            for delay in delays where !delay.isOver && delay.due <= now + 1e-9 {
                delay.cancel()
                delay.run(now)
            }
            for motion in motions where !motion.isOver {
                framesGiven += 1
                motion.run(now)
            }
            delays.removeAll { $0.isOver }
            motions.removeAll { $0.isOver }
        }
    }

    /// Past the delay before a fold and the fold itself.
    func passFold() { advance(EdgeTuck.foldDelay + 0.3) }
    /// Past the handle's growth and the spring that brings the window out.
    func passUnfold() { advance(EdgeHandleView.growDuration + 1.2) }
}

/// Lets what an observation loop or a notification put on the main queue run.
@MainActor
func settleMainQueue() async {
    for _ in 0..<20 { await Task.yield() }
}

/// The usable area of a display that is far from every real one, so nothing shows on the desktop or meets the pointer.
enum TuckArea {
    static let visible = CGRect(x: -13_000, y: -13_000, width: 1400, height: 900)
    static let middle = CGPoint(x: visible.midX, y: visible.midY)
    /// Beside a window in the middle and one docked at any edge.
    static let clear = CGPoint(x: middle.x + 300, y: middle.y)

    /// Where a window rests against the middle of `edge`.
    static func center(at edge: OrbDockedEdge, half: CGFloat) -> CGPoint {
        let reach = half + OrbSnap.margin
        return switch edge {
        case .left: CGPoint(x: visible.minX + reach, y: visible.midY)
        case .right: CGPoint(x: visible.maxX - reach, y: visible.midY)
        case .top: CGPoint(x: visible.midX, y: visible.maxY - reach)
        case .bottom: CGPoint(x: visible.midX, y: visible.minY + reach)
        }
    }
}
