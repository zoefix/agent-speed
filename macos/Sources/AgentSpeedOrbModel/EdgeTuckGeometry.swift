import CoreGraphics

/// Which screen edge a floating window tucks into and where its handle goes (DESIGN 2, *Tuck into the edge*). A window is
/// its center and `half`, a disc's radius or half a square's side; `visible` is the usable area of its display, which
/// the handle never leaves. Global screen points, y up.
public enum EdgeTuckGeometry {
    /// How far the handle reaches in from the edge, at rest and under the pointer, and its length along the edge.
    public static let depth: CGFloat = 10
    public static let grownDepth: CGFloat = 14
    public static let length: CGFloat = 56
    /// The pointer finds the handle this deep from the edge and this far past each of its ends.
    public static let targetDepth: CGFloat = 16
    public static let targetOverhang: CGFloat = 6

    // MARK: Which edge

    /// The edge a drag chose: of those the window was released at and came to rest docked to, the one nearest before it
    /// snapped. Nil when it rests elsewhere.
    public static func chosenEdge(released: CGPoint, resting: CGPoint, half: CGFloat, visible: CGRect) -> OrbDockedEdge? {
        OrbDockedEdge.allCases
            .filter { isDocked(released, half: half, to: $0, visible: visible) && isDocked(resting, half: half, to: $0, visible: visible) }
            .min { distance(released, half: half, to: $0, visible: visible) < distance(released, half: half, to: $1, visible: visible) }
    }

    /// The edge a resting window tucks into: the chosen one while it is docked there, else left or right before top or
    /// bottom; nil when it is not docked.
    public static func edge(chosen: OrbDockedEdge?, center: CGPoint, half: CGFloat, visible: CGRect) -> OrbDockedEdge? {
        if let chosen, isDocked(center, half: half, to: chosen, visible: visible) { return chosen }
        return OrbPlacement.dockedEdge(of: OrbDisc(center: center, radius: half), visible: visible)
    }

    private static func isDocked(_ center: CGPoint, half: CGFloat, to edge: OrbDockedEdge, visible: CGRect) -> Bool {
        distance(center, half: half, to: edge, visible: visible) <= OrbSnap.threshold
    }

    private static func distance(_ center: CGPoint, half: CGFloat, to edge: OrbDockedEdge, visible: CGRect) -> CGFloat {
        switch edge {
        case .left: center.x - half - visible.minX
        case .right: visible.maxX - center.x - half
        case .top: visible.maxY - center.y - half
        case .bottom: center.y - half - visible.minY
        }
    }

    // MARK: The handle

    /// The handle, flush with the edge and level with the window's center.
    public static func handle(at edge: OrbDockedEdge, center: CGPoint, visible: CGRect) -> CGRect {
        strip(at: edge, center: center, visible: visible, depth: depth, length: length)
    }

    /// Where the pointer brings the window back.
    public static func target(at edge: OrbDockedEdge, center: CGPoint, visible: CGRect) -> CGRect {
        strip(at: edge, center: center, visible: visible, depth: targetDepth, length: length + 2 * targetOverhang)
    }

    /// The way from the handle to the window: a pointer here keeps the window out.
    public static func corridor(at edge: OrbDockedEdge, center: CGPoint, visible: CGRect) -> CGRect {
        target(at: edge, center: center, visible: visible).union(CGRect(x: center.x, y: center.y, width: 1, height: 1))
    }

    /// The handle's window: the handle grown under the pointer with `margin` around it for its shadow and glow, except
    /// past the edge, where another display may begin.
    public static func handleWindow(at edge: OrbDockedEdge, center: CGPoint, visible: CGRect, margin: CGFloat) -> CGRect {
        strip(at: edge, center: center, visible: visible, depth: grownDepth + margin, length: length + 2 * margin)
    }

    /// Whether `point` is in `rect`, its border included: a pointer pushed to the end of a display is on the border.
    public static func covers(_ rect: CGRect, _ point: CGPoint) -> Bool {
        point.x >= rect.minX && point.x <= rect.maxX && point.y >= rect.minY && point.y <= rect.maxY
    }

    private static func strip(at edge: OrbDockedEdge, center: CGPoint, visible: CGRect, depth: CGFloat, length: CGFloat) -> CGRect {
        let width = min(visible.width, edge.isVertical ? depth : length)
        let height = min(visible.height, edge.isVertical ? length : depth)
        let x: CGFloat = switch edge {
        case .left: visible.minX
        case .right: visible.maxX - width
        case .top, .bottom: min(max(visible.minX, (center.x - width / 2).rounded()), visible.maxX - width)
        }
        let y: CGFloat = switch edge {
        case .bottom: visible.minY
        case .top: visible.maxY - height
        case .left, .right: min(max(visible.minY, (center.y - height / 2).rounded()), visible.maxY - height)
        }
        return CGRect(x: x, y: y, width: width, height: height)
    }
}

/// One moment between a window out on the desktop (`progress` 0) and in its handle (1). The motion eases in, so its
/// progress is the square of the time; a spring brings the window out and may swing a little past 0.
public struct EdgeTuckFrame: Equatable, Sendable {
    /// Where the window's disc or square is drawn: it shrinks into the handle, never past the edge it is docked to.
    public var rect: CGRect
    /// How much of their opacity the window and the handle have.
    public var windowAlpha: CGFloat
    public var handleAlpha: CGFloat

    /// The progress after two thirds of the fold: the window fades, and the handle appears, in the last third.
    static let fadeStart: CGFloat = 4.0 / 9

    /// `crossfade` (Reduce Motion): the window stays where it is and only the opacities change.
    public init(progress: CGFloat, body: CGRect, handle: CGRect, crossfade: Bool) {
        let start = crossfade ? 0 : Self.fadeStart
        let faded = ((progress - start) / (1 - start)).clampedToRange(0...1)
        windowAlpha = 1 - faded
        handleAlpha = faded
        guard !crossfade else {
            rect = body
            return
        }
        func mix(_ from: CGFloat, _ to: CGFloat) -> CGFloat { from + (to - from) * progress }
        rect = CGRect(x: mix(body.minX, handle.minX), y: mix(body.minY, handle.minY),
                      width: mix(body.width, handle.width), height: mix(body.height, handle.height))
    }
}
