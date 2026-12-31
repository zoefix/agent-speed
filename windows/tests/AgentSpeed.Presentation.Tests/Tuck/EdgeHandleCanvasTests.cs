using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Orb.Gpu;
using AgentSpeed.Presentation.Tuck;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>
/// DESIGN 2, <i>Tuck into the edge</i>: the handle's pixels. A pill flush with its edge, round on the inside only, with the
/// bar filled from the middle, and an alpha that lets the whole target take the pointer.
/// </summary>
public class EdgeHandleCanvasTests
{
    private const uint Empty = 0x01000000;
    private const uint Blue = 0xFF0000FF;
    private const uint Red = 0xFFFF0000;
    private const uint White = 0xFFFFFFFF;
    private const uint Black = 0xFF000000;

    private static readonly RectD Work = new(0, 0, 1920, 1040);
    private static readonly EdgeHandleBar Idle = new(0, 0, 0);

    /// <summary>High contrast has neither shadow nor glow, so its pixels are exact: white, outlined black, with a blue bar, red at idle.</summary>
    private static readonly EdgeHandleLook Plain = new(OrbAppearance.Light, false,
        new OrbContrastColors(Rgba.Black, Rgba.White, Rgba.FromHex("#0000FF"), Rgba.FromHex("#FF0000")));

    /// <summary>The drawn handle, read by the distance from its edge and along it (both from 0, in pixels).</summary>
    private sealed class Picture(OrbEdge edge, double scale = 1)
    {
        private readonly EdgeHandleCanvas _canvas = new();

        public EdgeTuckPlace Place { get; } = EdgeTuckPlace.For(edge, BodyAt(edge, scale), Work, scale)!.Value;

        public uint[] Pixels { get; private set; } = [];

        public int Width => (int)Place.Target.Width;

        public int Height => (int)Place.Target.Height;

        public int Depth => OrbEdges.IsVertical(Place.Edge) ? Width : Height;

        public int Length => OrbEdges.IsVertical(Place.Edge) ? Height : Width;

        public uint this[int depth, int along]
        {
            get
            {
                var (x, y) = Place.Edge switch
                {
                    OrbEdge.Left => (depth, along),
                    OrbEdge.Right => (Width - 1 - depth, along),
                    OrbEdge.Top => (along, depth),
                    _ => (along, Height - 1 - depth),
                };
                return Pixels[y * Width + x];
            }
        }

        public Picture Draw(EdgeHandleLook look, EdgeHandleBar bar, double growth = 0, double opacity = 1)
        {
            Pixels = new uint[Width * Height];
            _canvas.Draw(Pixels, Width, Height, Place, growth, look, bar, opacity);
            return this;
        }

        private static RectD BodyAt(OrbEdge edge, double scale)
        {
            var side = 148 * scale;
            var near = 12 * scale;
            return edge switch
            {
                OrbEdge.Left => new RectD(near, 400, side, side),
                OrbEdge.Right => new RectD(1920 - near - side, 400, side, side),
                OrbEdge.Top => new RectD(800, near, side, side),
                _ => new RectD(800, 1040 - near - side, side, side),
            };
        }
    }

    private static uint Alpha(uint pixel) => pixel >> 24;

    [Theory]
    [InlineData(OrbEdge.Left)]
    [InlineData(OrbEdge.Right)]
    [InlineData(OrbEdge.Top)]
    [InlineData(OrbEdge.Bottom)]
    public void ThePillIsFlushWithItsEdgeAndRoundOnTheInside(OrbEdge edge)
    {
        var picture = new Picture(edge).Draw(Plain, Idle);
        Assert.Equal((16, 68), (picture.Depth, picture.Length));

        // From the edge to 10 DIP in, closed by the outline on every side but the edge's.
        Assert.Equal(White, picture[0, 34]);
        Assert.Equal(White, picture[8, 34]);
        Assert.Equal(Black, picture[9, 34]);
        Assert.Equal(Empty, picture[10, 34]);
        Assert.Equal((Black, Black), (picture[0, 6], picture[0, 61]));
        Assert.Equal((Empty, Empty), (picture[0, 5], picture[0, 62]));

        // The inner corners are round, the outer ones are not.
        Assert.Equal((Empty, Empty), (picture[9, 6], picture[9, 61]));
    }

    [Theory]
    [InlineData(OrbEdge.Left)]
    [InlineData(OrbEdge.Right)]
    [InlineData(OrbEdge.Top)]
    [InlineData(OrbEdge.Bottom)]
    public void TheBarFillsFromTheMiddle(OrbEdge edge)
    {
        var picture = new Picture(edge);
        Assert.Equal(28, Filled(1));
        Assert.Equal(14, Filled(0.5));
        Assert.Equal(8, Filled(8.0 / 28));

        // Never less than a dot, and none at all while the window is idle.
        picture.Draw(Plain, new EdgeHandleBar(0, 1, 0));
        Assert.Equal((Blue, Blue), (picture[4, 33], picture[4, 34]));
        Assert.NotEqual(Blue, picture[4, 31]);
        Assert.NotEqual(Blue, picture[4, 36]);
        picture.Draw(Plain, Idle);
        Assert.Equal(Enumerable.Repeat(Red, 28), Enumerable.Range(20, 28).Select(i => picture[4, i]));

        // The fill along the bar's middle line, which lies 4 pixels from the edge.
        int Filled(double heat)
        {
            picture.Draw(Plain, new EdgeHandleBar(heat, 1, 0));
            var line = Enumerable.Range(0, picture.Length).Where(i => picture[4, i] == Blue).ToArray();
            Assert.Equal(picture.Length - 1, line[0] + line[^1]);
            Assert.Equal(line.Length, line[^1] - line[0] + 1);
            return line.Length;
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TheWholeTargetTakesThePointerAndEveryPixelIsPremultiplied(double scale)
    {
        foreach (var edge in OrbEdges.All)
        {
            foreach (var look in new[] { new EdgeHandleLook(OrbAppearance.Dark), new EdgeHandleLook(OrbAppearance.Light), Plain })
            {
                foreach (var opacity in new[] { 1, 0.4, 0 })
                {
                    var picture = new Picture(edge, scale).Draw(look, new EdgeHandleBar(0.8, 1, 1), growth: 0.6, opacity);
                    Assert.DoesNotContain(picture.Pixels, p => Alpha(p) == 0);
                    Assert.DoesNotContain(picture.Pixels, p => ((p >> 16) & 0xFF) > Alpha(p) || ((p >> 8) & 0xFF) > Alpha(p) || (p & 0xFF) > Alpha(p));
                }
            }
        }
    }

    [Fact]
    public void InvisibleItStillTakesThePointer() =>
        Assert.All(new Picture(OrbEdge.Left).Draw(new EdgeHandleLook(OrbAppearance.Dark), new EdgeHandleBar(1, 1, 1), opacity: 0).Pixels,
            pixel => Assert.Equal(Empty, pixel));

    [Fact]
    public void ItsOpacityIsTheWindows()
    {
        var solid = new EdgeHandleLook(OrbAppearance.Dark, Solid: true);
        Assert.Equal(255u, Alpha(new Picture(OrbEdge.Right).Draw(solid, Idle)[2, 34]));
        Assert.Equal(127u, Alpha(new Picture(OrbEdge.Right).Draw(solid, Idle, opacity: 0.5)[2, 34]));
    }

    [Fact]
    public void TheGlowReachesPastTheFill()
    {
        var look = new EdgeHandleLook(OrbAppearance.Dark, Solid: true);
        var picture = new Picture(OrbEdge.Left);
        var plain = picture.Draw(look, new EdgeHandleBar(1, 1, 0))[7, 34];
        var glowing = picture.Draw(look, new EdgeHandleBar(1, 1, 1))[7, 34];
        Assert.True(((glowing >> 16) & 0xFF) > ((plain >> 16) & 0xFF), $"{glowing:X8} is no brighter than {plain:X8}");
    }

    [Fact]
    public void ANewBarLeavesNothingOfTheLastOne()
    {
        var look = new EdgeHandleLook(OrbAppearance.Dark);
        var picture = new Picture(OrbEdge.Top, 1.5);
        var first = picture.Draw(look, Idle).Pixels;
        picture.Draw(look, new EdgeHandleBar(1, 1, 1));
        Assert.Equal(first, picture.Draw(look, Idle).Pixels);

        // Grown and back at rest too.
        picture.Draw(look, Idle, growth: 1);
        Assert.Equal(first, picture.Draw(look, Idle).Pixels);
    }

    [Fact]
    public void PixelsThatDoNotCoverTheWindowAreRefused()
    {
        var picture = new Picture(OrbEdge.Left);
        Assert.Throws<ArgumentException>(() =>
            new EdgeHandleCanvas().Draw(new uint[picture.Width * picture.Height - 1], picture.Width, picture.Height, picture.Place, 0, Plain, Idle, 1));
    }
}
