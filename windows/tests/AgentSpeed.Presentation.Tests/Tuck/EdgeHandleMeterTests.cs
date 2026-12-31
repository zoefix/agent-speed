using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.Tuck;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>
/// DESIGN 2, <i>Tuck into the edge</i>, Live bar: the window's heat in steps, at most two changes per second, each with a
/// 0.45 s tween, and nothing to draw in between.
/// </summary>
public class EdgeHandleMeterTests
{
    private static readonly EdgeHandleReading Half = EdgeHandleReading.Of(SpeedTier.Boost, 0.5);
    private static readonly EdgeHandleReading Full = EdgeHandleReading.Of(SpeedTier.Redline, 1);

    private static EdgeHandleMeter Meter(EdgeHandleReading reading)
    {
        var meter = new EdgeHandleMeter();
        meter.Reset(reading);
        return meter;
    }

    [Fact]
    public void AReadingIsTheHeatInHalfDipsAndGlowsFromOverdrive()
    {
        Assert.Equal(new EdgeHandleReading(17.0 / 56, false), EdgeHandleReading.Of(SpeedTier.Cruise, 0.3));
        Assert.Equal(EdgeHandleReading.Of(SpeedTier.Cruise, 0.3), EdgeHandleReading.Of(SpeedTier.Cruise, 0.302));
        Assert.False(EdgeHandleReading.Of(SpeedTier.Boost, 0.6).Glows);
        Assert.True(EdgeHandleReading.Of(SpeedTier.Overdrive, 0.8).Glows);
        Assert.True(Full.Glows);
        Assert.Equal(new EdgeHandleReading(1, true), EdgeHandleReading.Of(SpeedTier.Redline, 4));
        Assert.Equal(new EdgeHandleReading(0, false), EdgeHandleReading.Of(SpeedTier.Cruise, double.NaN));
        Assert.Equal(EdgeHandleReading.Idle, EdgeHandleReading.Of(SpeedTier.Idle, 0.4));
        Assert.Null(EdgeHandleReading.Idle.Heat);
    }

    [Fact]
    public void ItComesUpWithTheWindowsReading()
    {
        Assert.Equal(new EdgeHandleBar(0.5, 1, 0), Meter(Half).Sample(0));
        Assert.Equal(new EdgeHandleBar(1, 1, 1), Meter(Full).Sample(0));
        Assert.Equal(0, Meter(EdgeHandleReading.Idle).Sample(0).Activity);
        Assert.False(Meter(Full).IsMoving(0));
        Assert.Null(Meter(Full).NextChange);
    }

    [Fact]
    public void ItChangesAtMostTwicePerSecond()
    {
        var meter = Meter(EdgeHandleReading.Idle);
        meter.Take(Full, 10, animated: false);
        Assert.Equal(1, meter.Sample(10).Heat);
        Assert.Null(meter.NextChange);

        // Two more within half a second: one change, to the later of them.
        meter.Take(EdgeHandleReading.Of(SpeedTier.Cruise, 0.25), 10.1, animated: false);
        meter.Take(Half, 10.3, animated: false);
        Assert.Equal(1, meter.Sample(10.3).Heat);
        Assert.Equal(10.5, meter.NextChange!.Value, 6);
        meter.Advance(10.51, animated: false);
        Assert.Equal(new EdgeHandleBar(0.5, 1, 0), meter.Sample(10.51));
        Assert.Null(meter.NextChange);

        // Back to what it shows before it was due: nothing to do.
        meter.Take(Full, 10.6, animated: false);
        meter.Take(Half, 10.7, animated: false);
        Assert.Null(meter.NextChange);
    }

    [Fact]
    public void AChangeTweensInStepsAndThenRests()
    {
        var meter = Meter(EdgeHandleReading.Of(SpeedTier.Cruise, 0));
        meter.Take(Full, 10, animated: true);
        Assert.True(meter.IsMoving(10));
        Assert.Equal(0, meter.Sample(10).Heat);
        Assert.Equal(new EdgeHandleBar(0.875, 1, 0.875), meter.Sample(10.225));

        var steps = Enumerable.Range(0, 450).Select(i => meter.Sample(10 + i / 1000.0).Heat).ToArray();
        Assert.All(steps, heat => Assert.Equal(Math.Round(heat * EdgeHandleReading.Steps), heat * EdgeHandleReading.Steps, 6));
        Assert.True(steps.Zip(steps.Skip(1)).All(pair => pair.First <= pair.Second));
        Assert.False(meter.IsMoving(10.46));
        Assert.Equal(1, meter.Sample(10.46).Heat);
    }

    [Fact]
    public void GoingIdleItFadesWithItsLastFill()
    {
        var meter = Meter(Half);
        meter.Take(EdgeHandleReading.Idle, 10, animated: true);
        var between = meter.Sample(10.1);
        Assert.Equal(0.5, between.Heat);
        Assert.InRange(between.Activity, 0.01, 0.99);
        Assert.Equal(new EdgeHandleBar(0.5, 0, 0), meter.Sample(11));
    }

    [Fact]
    public void WithoutAnimationItCuts()
    {
        var meter = Meter(Half);
        meter.Take(Full, 10, animated: false);
        Assert.False(meter.IsMoving(10));
        Assert.Equal(new EdgeHandleBar(1, 1, 1), meter.Sample(10));
    }
}
