using AgentSpeed.Presentation.Boards;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Tuck;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>
/// DESIGN 2, <i>Tuck into the edge</i>: which edge a window tucks into, and where its handle and the handle's pointer target
/// are, always on whole pixels inside the work area of the window's own display.
/// </summary>
public class EdgeTuckGeometryTests
{
    private const double Half = 74;

    /// <summary>The work area of a display left of the main one, smaller than the display on every side.</summary>
    private static readonly RectD Work = new(-1400, 30, 1360, 710);

    private static readonly double[] Scales = [1, 1.25, 1.5, 1.75, 2, 3];

    /// <summary>A window <paramref name="distance"/> pixels from an edge, in the middle of it.</summary>
    private static PointD At(OrbEdge edge, double distance, double half = Half) => edge switch
    {
        OrbEdge.Left => new PointD(Work.X + half + distance, Work.Center.Y),
        OrbEdge.Right => new PointD(Work.Right - half - distance, Work.Center.Y),
        OrbEdge.Top => new PointD(Work.Center.X, Work.Y + half + distance),
        _ => new PointD(Work.Center.X, Work.Bottom - half - distance),
    };

    private static RectD Box(PointD center, double half) => new(center.X - half, center.Y - half, 2 * half, 2 * half);

    /// <summary>The place of a window that rests in the middle of an edge, at the 12 DIP margin.</summary>
    private static EdgeTuckPlace Place(OrbEdge edge, double scale) =>
        EdgeTuckPlace.For(edge, Box(At(edge, 12 * scale, Half * scale), Half * scale), Work, scale)!.Value;

    private static bool Covers(RectD outer, RectD inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    private static bool Meet(RectD a, RectD b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    // Which edge

    [Theory]
    [InlineData(OrbEdge.Left)]
    [InlineData(OrbEdge.Right)]
    [InlineData(OrbEdge.Top)]
    [InlineData(OrbEdge.Bottom)]
    public void ADragChoosesTheEdgeItSnapsTo(OrbEdge edge)
    {
        foreach (var distance in new double[] { 25, 23, 12, 1, -10 })
        {
            var released = At(edge, distance);
            var resting = OrbGeometry.SnapToEdges(released, Half, Work, 1);
            OrbEdge? expected = distance < OrbGeometry.SnapThreshold ? edge : null;
            Assert.Equal(expected, EdgeTuckGeometry.ChosenEdge(released, resting, Half, Work, 1));
        }
    }

    [Fact]
    public void InACornerTheNearerEdgeWinsUnlessTheWindowRestsElsewhere()
    {
        var released = new PointD(Work.X + Half + 10, Work.Y + Half + 1);
        var resting = OrbGeometry.SnapToEdges(released, Half, Work, 1);
        Assert.Equal(OrbEdge.Top, EdgeTuckGeometry.ChosenEdge(released, resting, Half, Work, 1));

        // Another window kept it from the corner, or pushed it down along the left edge.
        Assert.Null(EdgeTuckGeometry.ChosenEdge(released, Work.Center, Half, Work, 1));
        Assert.Equal(OrbEdge.Left, EdgeTuckGeometry.ChosenEdge(released, new PointD(resting.X, Work.Center.Y), Half, Work, 1));
    }

    [Fact]
    public void TheChosenEdgeCountsWhileTheWindowIsDockedThere()
    {
        var corner = new PointD(Work.Right - 12 - Half, Work.Y + 12 + Half);
        static OrbEdge? Edge(OrbEdge? chosen, PointD center) => EdgeTuckGeometry.Edge(chosen, center, Half, Work, 1);

        Assert.Equal(OrbEdge.Top, Edge(OrbEdge.Top, corner));
        Assert.Equal(OrbEdge.Right, Edge(null, corner));
        Assert.Equal(OrbEdge.Right, Edge(OrbEdge.Left, corner));
        Assert.Equal(OrbEdge.Bottom, Edge(null, At(OrbEdge.Bottom, 24)));
        Assert.Null(Edge(null, At(OrbEdge.Bottom, 25)));
        Assert.Null(Edge(OrbEdge.Bottom, Work.Center));

        // The default place of a new orb is docked.
        Assert.Equal(OrbEdge.Right, Edge(null, OrbGeometry.DefaultCenter(Work, Half, 1)));
    }

    [Fact]
    public void TheThresholdIsInDips()
    {
        Assert.Equal(OrbEdge.Left, EdgeTuckGeometry.Edge(null, At(OrbEdge.Left, 48), Half, Work, 2));
        Assert.Null(EdgeTuckGeometry.Edge(null, At(OrbEdge.Left, 48), Half, Work, 1));
        Assert.Null(EdgeTuckPlace.For(null, Box(Work.Center, Half), Work, 1));
    }

    [Fact]
    public void WithoutAUsableDisplayNothingTucks()
    {
        Assert.Null(EdgeTuckPlace.For(OrbEdge.Left, Box(new PointD(0, 0), Half), new RectD(0, 0, 0, 0), 1));
        Assert.Equal(1, EdgeTuckPlace.For(null, Box(At(OrbEdge.Left, 12), Half), Work, double.NaN)!.Value.Scale);
    }

    [Fact]
    public void EdgesHaveKeysAndAnyOtherTextIsNone()
    {
        foreach (var edge in OrbEdges.All)
        {
            Assert.Equal(edge, OrbEdges.Parse(OrbEdges.Key(edge)));
        }

        Assert.Equal(["left", "right", "top", "bottom"], OrbEdges.All.Select(OrbEdges.Key));
        Assert.Null(OrbEdges.Parse("middle"));
        Assert.Null(OrbEdges.Parse("Left"));
        Assert.Null(OrbEdges.Parse(null));
    }

    // The handle

    [Theory]
    [InlineData(OrbEdge.Left)]
    [InlineData(OrbEdge.Right)]
    [InlineData(OrbEdge.Top)]
    [InlineData(OrbEdge.Bottom)]
    public void TheHandleIsFlushWithItsEdgeAndLevelWithTheWindow(OrbEdge edge)
    {
        foreach (var scale in Scales)
        {
            var place = Place(edge, scale);
            var center = place.Body.Center;
            AssertSize(place.Handle, 10, 56);
            AssertSize(place.Target, 16, 68);
            Assert.True(Covers(place.Target, place.Handle), $"{place.Handle} is not inside {place.Target}");
            foreach (var rect in new[] { place.Handle, place.Target })
            {
                Assert.True(Covers(Work, rect), $"{rect} leaves {Work}");
                Assert.Equal((Math.Round(rect.X), Math.Round(rect.Y)), (rect.X, rect.Y));
                switch (edge)
                {
                    case OrbEdge.Left:
                        Assert.Equal(Work.X, rect.X);
                        break;
                    case OrbEdge.Right:
                        Assert.Equal(Work.Right, rect.Right);
                        break;
                    case OrbEdge.Top:
                        Assert.Equal(Work.Y, rect.Y);
                        break;
                    default:
                        Assert.Equal(Work.Bottom, rect.Bottom);
                        break;
                }

                var off = OrbEdges.IsVertical(edge) ? rect.Center.Y - center.Y : rect.Center.X - center.X;
                Assert.InRange(off, -0.5, 0.5);
            }

            void AssertSize(RectD rect, double depth, double length)
            {
                var across = Math.Round(depth * scale, MidpointRounding.AwayFromZero);
                var along = Math.Round(length * scale, MidpointRounding.AwayFromZero);
                Assert.Equal(OrbEdges.IsVertical(edge) ? (across, along) : (along, across), (rect.Width, rect.Height));
            }
        }
    }

    [Theory]
    [InlineData(OrbEdge.Left)]
    [InlineData(OrbEdge.Right)]
    [InlineData(OrbEdge.Top)]
    [InlineData(OrbEdge.Bottom)]
    public void TheWayFromTheHandleToTheWindowKeepsItOut(OrbEdge edge)
    {
        var place = Place(edge, 1.5);
        var handle = place.Handle.Center;
        var center = place.Body.Center;

        Assert.True(Covers(place.Corridor, place.Target));
        Assert.True(place.Corridor.Contains(new PointD((handle.X + center.X) / 2, (handle.Y + center.Y) / 2)));
        Assert.False(place.Corridor.Contains(new PointD(2 * center.X - handle.X, 2 * center.Y - handle.Y)), "the far side of the window");
    }

    [Fact]
    public void TheHandleNeverPassesAnEndOfTheWorkArea()
    {
        var above = new EdgeTuckPlace(OrbEdge.Right, Box(new PointD(Work.Right - 40, Work.Y + 10), 32), Work, 1);
        Assert.Equal(new RectD(Work.Right - 10, Work.Y, 10, 56), above.Handle);
        Assert.Equal(new RectD(Work.Right - 16, Work.Y, 16, 68), above.Target);

        // A work area shorter than the handle.
        var tiny = new EdgeTuckPlace(OrbEdge.Left, Box(new PointD(20, 20), 10), new RectD(0, 0, 200, 40), 1);
        Assert.Equal(new RectD(0, 0, 10, 40), tiny.Handle);
        Assert.Equal(new RectD(0, 0, 16, 40), tiny.Target);
    }

    [Fact]
    public void UnderThePointerItGrowsAwayFromTheEdge()
    {
        Assert.Equal(new RectD(0, 6, 10, 56), Place(OrbEdge.Left, 1).Pill(0));
        Assert.Equal(new RectD(0, 6, 14, 56), Place(OrbEdge.Left, 1).Pill(1));
        Assert.Equal(new RectD(6, 6, 10, 56), Place(OrbEdge.Right, 1).Pill(0));
        Assert.Equal(new RectD(4, 6, 12, 56), Place(OrbEdge.Right, 1).Pill(0.5));
        Assert.Equal(new RectD(2, 6, 14, 56), Place(OrbEdge.Right, 1).Pill(1));
        Assert.Equal(new RectD(6, 0, 56, 14), Place(OrbEdge.Top, 1).Pill(1));
        Assert.Equal(new RectD(6, 6, 56, 10), Place(OrbEdge.Bottom, 1).Pill(0));
        Assert.Equal(new RectD(6, 2, 56, 14), Place(OrbEdge.Bottom, 1).Pill(7));
    }

    /// <summary>
    /// Windows keep 12 DIP apart, so neither their handles nor the areas in which those answer ever meet: two of the smallest
    /// orbs and a board around a corner, each docked closer to its edge or farther from it.
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void HandlesOfWindowsThatKeepApartNeverMeet(double scale)
    {
        var small = 32 * scale;
        var gap = OrbGeometry.Gap * scale;
        var board = BoardPlacement.HalfSide(BoardSize.S, scale);
        foreach (var inset in new[] { 0, 12 * scale, 24 * scale })
        {
            foreach (var other in new[] { 0, 12 * scale, 24 * scale })
            {
                // As close below it as the gap allows: nearer along the edge when one is docked farther in.
                var along = Math.Sqrt((2 * small + gap) * (2 * small + gap) - (inset - other) * (inset - other));
                var corner = new PointD(Work.Right - inset - small, Work.Y + inset + small);
                var below = new PointD(Work.Right - other - small, corner.Y + along);
                var beside = new PointD(Math.Min(corner.X, below.X) - small - gap - board, Work.Y + other + board);
                Assert.True(OrbGeometry.IsClear(below, small, new OrbDisc(corner, small), scale));

                var others = new[] { Target(OrbEdge.Right, below, small), Target(OrbEdge.Top, beside, board) };
                Assert.False(Meet(others[0], others[1]));
                foreach (var edge in new[] { OrbEdge.Right, OrbEdge.Top })
                {
                    Assert.DoesNotContain(others, o => Meet(o, Target(edge, corner, small)));
                }
            }
        }

        RectD Target(OrbEdge edge, PointD center, double half) => new EdgeTuckPlace(edge, Box(center, half), Work, scale).Target;
    }
}
