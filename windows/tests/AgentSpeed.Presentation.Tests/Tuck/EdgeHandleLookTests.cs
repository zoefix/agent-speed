using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Orb.Gpu;
using AgentSpeed.Presentation.Tuck;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>DESIGN 2, <i>Tuck into the edge</i>, Handle and Contrast: the orb's own tokens, solid or in the system's colors.</summary>
public class EdgeHandleLookTests
{
    private static readonly OrbContrastColors Contrast = new(Rgba.White, Rgba.Black, Rgba.FromHex("#1AEBFF"), Rgba.FromHex("#3FF23F"));

    [Theory]
    [InlineData(OrbAppearance.Dark)]
    [InlineData(OrbAppearance.Light)]
    public void ItIsMadeOfTheOrbsTokens(OrbAppearance appearance)
    {
        var tokens = OrbTokens.For(appearance);
        var look = new EdgeHandleLook(appearance);

        Assert.Equal(tokens.BodyTop.WithAlpha(tokens.BodyAlpha), look.BodyTop);
        Assert.Equal(tokens.BodyBottom.WithAlpha(tokens.BodyAlpha), look.BodyBottom);
        Assert.Equal(tokens.RimTop, look.Rim);
        Assert.Equal(tokens.OuterStroke ?? Rgba.Transparent, look.Stroke);
        Assert.Equal(tokens.ShadowColor, look.Shadow);
        Assert.Equal(tokens.UnlitSegment, look.Track);
        Assert.Equal(tokens.SecondaryText.A * 0.35, look.IdleBar.A, 6);
        Assert.Equal(tokens.TierLabel(0.7), look.Fill(0.7));
        Assert.Equal(0, look.Outline.A);
        Assert.True(look.Glow > 0);
    }

    [Fact]
    public void TheBarStandsOutOnALightBodyToo()
    {
        Assert.Equal(HeatPalette.Sample(1), new EdgeHandleLook(OrbAppearance.Dark).Fill(1));
        var light = new EdgeHandleLook(OrbAppearance.Light);
        foreach (var heat in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
        {
            Assert.True(Rgba.ContrastRatio(light.Fill(heat), OrbTokens.For(OrbAppearance.Light).BodyTop) >= 3, $"at heat {heat}");
        }
    }

    [Fact]
    public void WithoutTransparencyEffectsItsBodyIsSolid()
    {
        var look = new EdgeHandleLook(OrbAppearance.Dark, Solid: true);
        Assert.Equal(1, look.BodyTop.A);
        Assert.Equal(1, look.BodyBottom.A);
        Assert.Equal(new EdgeHandleLook(OrbAppearance.Dark).Track, look.Track);
    }

    [Theory]
    [InlineData(OrbAppearance.Dark)]
    [InlineData(OrbAppearance.Light)]
    public void InHighContrastItTakesTheSystemColors(OrbAppearance appearance)
    {
        var look = new EdgeHandleLook(appearance, Solid: false, Contrast);
        Assert.Equal(Contrast.Window, look.BodyTop);
        Assert.Equal(Contrast.Window, look.BodyBottom);
        Assert.Equal(Contrast.WindowText, look.Outline);
        Assert.Equal(Contrast.Highlight, look.Fill(0.1));
        Assert.Equal(Contrast.Highlight, look.Fill(1));
        Assert.Equal(Contrast.GrayText, look.IdleBar);
        Assert.Equal(Contrast.GrayText.WithAlpha(0.6), look.Track);
        Assert.Equal(0, look.Glow);
        Assert.All(new[] { look.Shadow, look.Rim, look.Stroke }, color => Assert.Equal(0, color.A));
    }

    [Fact]
    public void EqualLooksCompareEqual()
    {
        Assert.Equal(new EdgeHandleLook(OrbAppearance.Dark, false, Contrast), new EdgeHandleLook(OrbAppearance.Dark, false, Contrast with { }));
        Assert.NotEqual(new EdgeHandleLook(OrbAppearance.Dark), new EdgeHandleLook(OrbAppearance.Light));
    }
}
