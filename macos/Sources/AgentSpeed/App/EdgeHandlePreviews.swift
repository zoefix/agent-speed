import AgentSpeedOrbModel
import AppKit

/// `--render-previews` group `tuck` (DESIGN 2, *Tuck into the edge*): the edge handle in light and dark, with and without
/// Increase Contrast, over a dark and a light wallpaper — idle, three speeds and the redline, under the pointer, then
/// at the other three edges.
@MainActor
enum EdgeHandlePreviews {
    private typealias Case = (reading: EdgeHandleReading, grown: Bool, edge: OrbDockedEdge)

    private static let scale: CGFloat = 2
    private static let screen = CGSize(width: 96, height: 104)
    private static let wallpapers = [[RGBColor(hex: 0x141E30), RGBColor(hex: 0x3A5A80)], [RGBColor(hex: 0xC9D6E6), RGBColor(hex: 0xF3F6FA)]]
    private static let cases: [Case] = [
        (.idle, false, .right),
        (EdgeHandleReading(heat: 0.15), false, .right),
        (EdgeHandleReading(heat: 0.4), false, .right),
        (EdgeHandleReading(heat: 0.7, glows: true), false, .right),
        (EdgeHandleReading(heat: 1, glows: true), false, .right),
        (EdgeHandleReading(heat: 0.7, glows: true), true, .right),
        (EdgeHandleReading(heat: 0.4), false, .left),
        (EdgeHandleReading(heat: 0.4), false, .top),
        (EdgeHandleReading(heat: 0.4), false, .bottom),
    ]

    static func render(into directory: URL) {
        for dark in [false, true] {
            for contrast in [false, true] {
                guard let image = sheet(EdgeHandleLook(dark: dark, increaseContrast: contrast)) else { continue }
                let name = "tuck-handles-\(dark ? "dark" : "light")\(contrast ? "-contrast" : "").png"
                PreviewSnapshot.write(image, to: directory.appendingPathComponent(name))
            }
        }
    }

    private static func sheet(_ look: EdgeHandleLook) -> CGImage? {
        let size = CGSize(width: screen.width * CGFloat(cases.count), height: screen.height * CGFloat(wallpapers.count))
        let root = CALayer()
        root.anchorPoint = .zero
        root.frame = CGRect(x: 0, y: 0, width: size.width * scale, height: size.height * scale)
        // The image's first row is the layer tree's bottom, so the tree is drawn upside down.
        root.sublayerTransform = CATransform3DScale(CATransform3DMakeTranslation(0, size.height * scale, 0), scale, -scale, 1)
        var views: [EdgeHandleView] = []
        for (row, wallpaper) in wallpapers.enumerated() {
            for (column, state) in cases.enumerated() {
                let display = CAGradientLayer()
                display.frame = CGRect(origin: CGPoint(x: screen.width * CGFloat(column), y: screen.height * CGFloat(row)), size: screen)
                    .insetBy(dx: 1, dy: 1)
                display.colors = wallpaper.map(\.cgColor)
                display.masksToBounds = true
                root.addSublayer(display)
                let view = handle(state, look: look, on: display.bounds)
                if let layer = view.layer { display.addSublayer(layer) }
                views.append(view)
            }
        }
        return withExtendedLifetime(views) { LayerSnapshot.image(root) }
    }

    private static func handle(_ state: Case, look: EdgeHandleLook, on visible: CGRect) -> EdgeHandleView {
        let center = CGPoint(x: visible.midX, y: visible.midY)
        let window = EdgeTuckGeometry.handleWindow(at: state.edge, center: center, visible: visible, margin: EdgeHandleView.margin)
        let rect = EdgeTuckGeometry.handle(at: state.edge, center: center, visible: visible)
        let view = EdgeHandleView(frame: window)
        view.layer?.frame = window
        view.look = look
        view.place(rect.offsetBy(dx: -window.minX, dy: -window.minY), at: state.edge)
        view.show(state.reading, animated: false)
        view.setGrown(state.grown, animated: false)
        return view
    }
}
