using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Orb.Gpu;

namespace AgentSpeed.Presentation.Tuck;

/// <summary>
/// The colors of an edge handle (DESIGN 2, <i>Tuck into the edge</i>): the orb's own body, rim, shadow and unlit token, so it
/// reads as a sliver of the window it stands for.
/// </summary>
/// <param name="Solid">Transparency effects are off: the body is opaque.</param>
/// <param name="Contrast">The Windows high-contrast colors: a solid body with an outline and no glow; null when off.</param>
public sealed record EdgeHandleLook(OrbAppearance Appearance, bool Solid = false, OrbContrastColors? Contrast = null)
{
    private OrbTokens Tokens => OrbTokens.For(Appearance);

    public Rgba BodyTop => Contrast?.Window ?? Tokens.BodyTop.WithAlpha(BodyAlpha);

    public Rgba BodyBottom => Contrast?.Window ?? Tokens.BodyBottom.WithAlpha(BodyAlpha);

    /// <summary>The highlight along the inside of the outline, from the top down to nothing at the bottom.</summary>
    public Rgba Rim => Contrast is null ? Tokens.RimTop : Rgba.Transparent;

    /// <summary>High contrast: the line along the inside of the outline.</summary>
    public Rgba Outline => Contrast?.WindowText ?? Rgba.Transparent;

    /// <summary>The line around the outside of the outline (light appearance).</summary>
    public Rgba Stroke => Contrast is null ? Tokens.OuterStroke ?? Rgba.Transparent : Rgba.Transparent;

    public Rgba Shadow => Contrast is null ? Tokens.ShadowColor : Rgba.Transparent;

    public Rgba Track => Contrast?.GrayText.WithAlpha(0.6) ?? Tokens.UnlitSegment;

    /// <summary>The whole bar of an idle window.</summary>
    public Rgba IdleBar => Contrast?.GrayText ?? Tokens.SecondaryText.MultiplyAlpha(0.35);

    /// <summary>Opacity of the glow at the edge of the fill.</summary>
    public double Glow => Contrast is not null ? 0 : Appearance == OrbAppearance.Dark ? 0.45 : 0.3;

    private double BodyAlpha => Solid ? 1 : Tokens.BodyAlpha;

    /// <summary>The heat color, on the light body darkened like the title label so that it stands out.</summary>
    public Rgba Fill(double heat) => Contrast?.Highlight ?? Tokens.TierLabel(heat);
}
