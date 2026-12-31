using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Tuck;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>
/// DESIGN 2, <i>Tuck into the edge</i>, Motion: 0.22 s in with the square of the time, a spring (0.35 s, 0.8) out, either
/// from where the other is, a 0.15 s crossfade with Reduce Motion, and the opacities in the last third.
/// </summary>
public class EdgeTuckMotionTests
{
    private static readonly RectD Body = new(100, 300, 148, 148);
    private static readonly RectD Handle = new(88, 346, 10, 56);

    private static EdgeTuckFrame Frame(double progress, bool crossfade = false) => EdgeTuckFrame.At(progress, Body, Handle, crossfade);

    // The way in and out

    [Fact]
    public void TheFoldFollowsTheSquareOfTheTime()
    {
        var motion = new EdgeTuckMotion();
        motion.Rest(false);
        motion.Fold(10, crossfade: false);

        Assert.Equal(0, motion.Value(10), 6);
        Assert.Equal(0.25, motion.Value(10.11), 6);
        Assert.False(motion.IsSettled(10.2));
        Assert.True(motion.IsSettled(10.23));
        Assert.Equal(1, motion.Value(10.23));
    }

    [Fact]
    public void ASpringBringsItOutAndSwingsALittlePastItsPlace()
    {
        var motion = new EdgeTuckMotion();
        motion.Rest(true);
        motion.Unfold(10, crossfade: false);

        Assert.Equal(1, motion.Value(10), 6);
        var last = 1.0;
        var least = 1.0;
        for (var step = 1; step <= 60; step++)
        {
            var value = motion.Value(10 + step / 100.0);
            Assert.InRange(Math.Abs(value - last), 0, 0.13);
            least = Math.Min(least, value);
            last = value;
        }

        Assert.InRange(least, -0.02, -0.01);
        Assert.True(motion.IsSettled(10.61));
        Assert.Equal(0, motion.Value(10.61));
    }

    [Fact]
    public void EitherStartsFromWhereTheOtherIs()
    {
        var motion = new EdgeTuckMotion();
        motion.Rest(false);
        motion.Fold(0, crossfade: false);
        var folded = motion.Value(0.15);
        Assert.Equal(0.15 / 0.22 * (0.15 / 0.22), folded, 6);

        motion.Unfold(0.15, crossfade: false);
        Assert.Equal(folded, motion.Value(0.15), 6);
        var back = motion.Value(0.2);
        Assert.InRange(back, 0.01, folded);

        motion.Fold(0.2, crossfade: false);
        Assert.Equal(back, motion.Value(0.2), 6);
        Assert.True(motion.Value(0.3) > back);
        Assert.Equal(1, motion.Value(0.43), 6);
    }

    [Fact]
    public void ReduceMotionCrossfades()
    {
        var motion = new EdgeTuckMotion();
        motion.Rest(true);
        Assert.False(motion.Crossfades);
        motion.Unfold(5, crossfade: true);

        Assert.True(motion.Crossfades);
        Assert.Equal(0.125, motion.Value(5.075), 6);
        Assert.False(motion.IsSettled(5.14));
        Assert.True(motion.IsSettled(5.16));
        Assert.Equal(0, motion.Value(5.16));
    }

    // One moment

    [Fact]
    public void TheWindowShrinksIntoTheHandleAndFadesInTheLastThird()
    {
        Assert.Equal(new EdgeTuckFrame(Body, Body, 1, 0, 1), Frame(0));
        Assert.Equal(new EdgeTuckFrame(Body, Handle, 0, 1, 0), Frame(1));

        // Progress is the square of the time: two thirds of the time are four ninths of the way.
        Assert.Equal(1, Frame(4.0 / 9).WindowOpacity, 6);
        Assert.Equal(0.5, Frame(13.0 / 18).WindowOpacity, 6);
        Assert.Equal(0.5, Frame(13.0 / 18).HandleOpacity, 6);

        var last = Body.X;
        for (var step = 1; step <= 20; step++)
        {
            var x = Frame(step / 20.0).Rect.X;
            Assert.InRange(x, Handle.X, last);
            last = x;
        }
    }

    [Fact]
    public void TheNamePlateGoesInTheFirstThirdAndComesBackLast()
    {
        Assert.Equal(0.5, Frame(1.0 / 18).CompanionOpacity, 6);
        Assert.Equal(0, Frame(1.0 / 9).CompanionOpacity, 6);
        Assert.Equal(1, Frame(1.0 / 9).WindowOpacity);
        Assert.Equal(0, Frame(0.6).CompanionOpacity);
    }

    [Fact]
    public void PastItsPlaceTheSpringSwingsAwayFromTheEdge()
    {
        var past = Frame(-0.02);
        Assert.True(past.Rect.X > Body.X);
        Assert.Equal((1.0, 0.0, 1.0), (past.WindowOpacity, past.HandleOpacity, past.CompanionOpacity));
    }

    [Fact]
    public void ACrossfadeStaysInPlace() => Assert.Equal(new EdgeTuckFrame(Body, Body, 0.75, 0.25, 0.75), Frame(0.25, crossfade: true));

    [Fact]
    public void TheWholePictureMovesWithItsDisc()
    {
        // An orb's window: a quarter of the disc around it on every side.
        var window = new RectD(63, 263, 222, 222);
        Assert.Equal(new RectD(0, 0, 222, 222), Frame(0).Canvas(window));

        var tucked = Frame(1).Canvas(window);
        Assert.Equal(15, tucked.Width, 6);
        Assert.Equal(84, tucked.Height, 6);

        // The disc starts 37 pixels into the window.
        Assert.Equal(Handle.X, window.X + tucked.X + 37 * tucked.Width / 222, 6);
        Assert.Equal(Handle.Y, window.Y + tucked.Y + 37 * tucked.Height / 222, 6);
        Assert.Equal(new RectD(0, 0, 222, 222), EdgeTuckFrame.At(0.5, default, Handle, crossfade: false).Canvas(window));
    }
}
