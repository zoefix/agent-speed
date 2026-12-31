import CoreGraphics

/// What the live bar of an edge handle shows.
struct EdgeHandleReading: Equatable {
    /// The window's heat, 0...1; nil while it is idle.
    var heat: Double?
    /// The bar glows from the overdrive tier up.
    var glows = false

    static let idle = EdgeHandleReading(heat: nil)
}

extension EdgeHandleReading {
    /// Read inside an observation loop, it follows every value the gauge takes in.
    @MainActor
    init(_ gauge: LiveGauge) {
        _ = gauge.revision
        self = gauge.tier == .idle ? .idle : EdgeHandleReading(heat: gauge.targetHeat, glows: gauge.tier >= .overdrive)
    }
}

/// The colors of an edge handle (DESIGN 2, *Tuck into the edge*): the orb's own body, rim, shadow and unlit token, so
/// the handle reads as a sliver of the window it stands for.
struct EdgeHandleLook: Equatable {
    var dark = true
    /// Reduce Transparency: the body is opaque.
    var solid = false
    /// Increase Contrast: an opaque body with a 1 pt outline, and no glow.
    var increaseContrast = false

    private var tokens: OrbTokens { dark ? .dark : .light }
    private var bodyOpacity: Double { solid || increaseContrast ? 1 : dark ? 0.88 : 0.94 }

    var bodyTop: RGBColor { tokens.bodyTop.opacity(bodyOpacity) }
    var bodyBottom: RGBColor { tokens.bodyBottom.opacity(bodyOpacity) }
    /// The highlight at the top of the rim; it fades out downwards.
    var rim: RGBColor { tokens.rimTop }
    var outline: RGBColor {
        if increaseContrast { return dark ? RGBColor.white.opacity(0.42) : RGBColor.black.opacity(0.45) }
        return tokens.outerStroke ?? RGBColor.black.opacity(0)
    }
    var outlineWidth: CGFloat { increaseContrast ? 1 : 0.5 }
    var shadowOpacity: Float { Float(tokens.shadow.alpha) }

    var track: RGBColor { increaseContrast ? tokens.secondaryText.opacity(0.5) : tokens.unlitSegment }
    var idleBar: RGBColor { increaseContrast ? tokens.secondaryText : tokens.secondaryText.opacity(0.35) }
    func fill(_ heat: Double) -> RGBColor { tokens.heat(heat) }
    var glowOpacity: Float { increaseContrast ? 0 : dark ? 0.9 : 0.55 }
}
