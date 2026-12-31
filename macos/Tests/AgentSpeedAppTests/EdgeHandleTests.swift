import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

/// DESIGN 2 *Tuck into the edge*, the handle: a sliver of the orb's own body in both appearances, a live bar from idle to
/// the redline, 4 pt more under the pointer, and what Reduce Transparency and Increase Contrast change.
@Suite("Edge handle")
@MainActor
struct EdgeHandleTests {
    // MARK: Colors

    @Test func itsBodyIsTheOrbs() {
        let dark = EdgeHandleLook(dark: true)
        let light = EdgeHandleLook(dark: false)
        #expect(dark.bodyTop == RGBColor(hex: 0x1B2030, alpha: 0.88) && dark.bodyBottom == RGBColor(hex: 0x090B10, alpha: 0.88))
        #expect(light.bodyTop == RGBColor(hex: 0xFFFFFF, alpha: 0.94) && light.bodyBottom == RGBColor(hex: 0xE7EBF3, alpha: 0.94))
        #expect(dark.rim == OrbTokens.dark.rimTop && light.rim == OrbTokens.light.rimTop)
        #expect(dark.track == OrbTokens.dark.unlitSegment && light.track == OrbTokens.light.unlitSegment)
        #expect(dark.fill(0.5) == OrbTokens.dark.heat(0.5) && light.fill(0.5) == OrbTokens.light.heat(0.5))
    }

    @Test(arguments: [true, false])
    func reduceTransparencyAndIncreaseContrastMakeItSolid(dark: Bool) {
        let usual = EdgeHandleLook(dark: dark)
        let solid = EdgeHandleLook(dark: dark, solid: true)
        #expect(solid.bodyTop.alpha == 1 && solid.bodyBottom.alpha == 1 && solid.glowOpacity == usual.glowOpacity)
        let contrast = EdgeHandleLook(dark: dark, increaseContrast: true)
        #expect(contrast.bodyTop.alpha == 1 && contrast.bodyBottom.alpha == 1)
        #expect(contrast.outlineWidth == 1 && contrast.outline.alpha > usual.outline.alpha)
        #expect(contrast.glowOpacity == 0 && contrast.idleBar.alpha > usual.idleBar.alpha)
    }

    // MARK: Shape

    private static func view(at edge: OrbDockedEdge) -> (view: EdgeHandleView, handle: CGRect) {
        let visible = CGRect(x: 0, y: 0, width: 1400, height: 900)
        let center = CGPoint(x: visible.midX, y: visible.midY)
        let window = EdgeTuckGeometry.handleWindow(at: edge, center: center, visible: visible, margin: EdgeHandleView.margin)
        let handle = EdgeTuckGeometry.handle(at: edge, center: center, visible: visible).offsetBy(dx: -window.minX, dy: -window.minY)
        let view = EdgeHandleView(frame: CGRect(origin: .zero, size: window.size))
        view.place(handle, at: edge)
        return (view, handle)
    }

    @Test(arguments: OrbDockedEdge.allCases)
    func thePillIsCutOffAtTheEdgeAndGrowsInwards(edge: OrbDockedEdge) throws {
        let (view, handle) = Self.view(at: edge)
        let pill = try #require(view.layer?.sublayers?.first)
        func shown() -> CGRect { pill.frame.intersection(view.bounds) }
        #expect(shown() == handle && !view.bounds.contains(pill.frame), "only its inner corners show")
        view.setGrown(true, animated: false)
        #expect(shown().contains(handle))
        #expect(shown().size == (edge.isVertical ? CGSize(width: 14, height: 56) : CGSize(width: 56, height: 14)))
        view.setGrown(false, animated: false)
        #expect(shown() == handle)
    }

    // MARK: Live bar

    @Test func theBarFillsUpToTheRedline() {
        let (view, _) = Self.view(at: .right)
        let lengths: [(Double, CGFloat)] = [(0, 3), (0.02, 3), (0.5, 14), (0.999, 28), (1, 28)]
        for (heat, length) in lengths {
            view.show(EdgeHandleReading(heat: heat), animated: false)
            #expect(view.fillLength == length, "at heat \(heat)")
        }
    }

    @Test func aNewReadingIsATweenOfTheRenderServer() throws {
        let (view, _) = Self.view(at: .top)
        let fill = try #require(view.layer?.sublayers?.last)
        #expect(fill.opacity == 0, "a neutral bar while idle")
        view.show(EdgeHandleReading(heat: 0.5), animated: true)
        let tween = try #require(fill.animation(forKey: "bounds"))
        #expect(tween.duration < EdgeTuck.readingInterval && tween.preferredFrameRateRange.maximum == 30)
        #expect(fill.bounds.size == CGSize(width: 14, height: 3) && fill.opacity == 1 && fill.shadowOpacity == 0)
        view.show(EdgeHandleReading(heat: 1, glows: true), animated: false)
        #expect(fill.animation(forKey: "bounds") == nil && fill.bounds.width == 28 && fill.shadowOpacity > 0)
        view.look = EdgeHandleLook(increaseContrast: true)
        #expect(fill.shadowOpacity == 0 && fill.bounds.width == 28)
        view.show(.idle, animated: false)
        #expect(fill.opacity == 0)
    }
}
