import AgentSpeedOrbModel
import QuartzCore

/// The neon warp as the render server draws it, for the offscreen frames: a `BoardWarpLayer` showing the look the
/// effects' heat asks for, one second after it starts (every streak in flight).
@MainActor
enum BoardWarpSnapshot {
    static func image(_ fx: BoardEffects, side: Double, corner: CGFloat, dark: Bool, scale: CGFloat = 2) -> CGImage? {
        guard fx.warpRequested, dark else { return nil }
        let pixels = (CGFloat(side) * scale).rounded()
        let root = CALayer()
        root.anchorPoint = .zero
        root.frame = CGRect(x: 0, y: 0, width: pixels, height: pixels)
        root.sublayerTransform = CATransform3DMakeScale(scale, scale, 1)
        // The image's first row is the layer tree's bottom: flipped, the tree reads top to bottom as the frames do.
        root.isGeometryFlipped = true
        let warp = BoardWarpLayer()
        root.addSublayer(warp.layer)
        warp.setBoard(side: CGFloat(side), corner: corner)
        return LayerSnapshot.image(root, after: 1) { warp.update(BoardWarpLayer.Look(fx), running: true) }
    }
}
