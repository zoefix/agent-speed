using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.Motion;

namespace AgentSpeed.Presentation.Tuck;

/// <summary>What the live bar of an edge handle shows.</summary>
/// <param name="Heat">The window's heat, 0–1, in the bar's steps; null while it is idle.</param>
/// <param name="Glows">The bar glows from the overdrive tier up.</param>
public readonly record struct EdgeHandleReading(double? Heat, bool Glows)
{
    /// <summary>Half DIPs of the 28 DIP bar: a heat that lights the same length is the same reading.</summary>
    public const int Steps = 56;

    public static EdgeHandleReading Idle => default;

    public static EdgeHandleReading Of(SpeedTier tier, double heat) => tier == SpeedTier.Idle
        ? Idle
        : new EdgeHandleReading(Math.Round(Easing.Clamp01(heat) * Steps) / Steps, tier >= SpeedTier.Overdrive);
}

/// <summary>The live bar as drawn at one moment.</summary>
/// <param name="Heat">Its color, and how much of the bar is filled from its center outwards.</param>
/// <param name="Activity">0 the neutral bar of an idle window, 1 the track with its fill.</param>
/// <param name="Glow">Strength of the glow around the fill.</param>
public readonly record struct EdgeHandleBar(double Heat, double Activity, double Glow);

/// <summary>
/// The motion of an edge handle's live bar (DESIGN 2, <i>Tuck into the edge</i>): it changes at most twice per second, each
/// time with a short tween, and rests in between, so the handle draws nothing while its window is idle.
/// </summary>
public sealed class EdgeHandleMeter
{
    public const double Interval = 0.5;
    public const double TweenSeconds = 0.45;

    private EdgeHandleReading _latest;
    private EdgeHandleReading _shown;
    private EdgeHandleBar _from;
    private EdgeHandleBar _to;
    private double _start = double.NegativeInfinity;
    private double _changed = double.NegativeInfinity;

    /// <summary>When a reading that came too soon is due, or null.</summary>
    public double? NextChange => _latest == _shown ? null : _changed + Interval;

    public bool IsMoving(double now) => now < _start + TweenSeconds;

    /// <summary>The handle comes up with its window's reading.</summary>
    public void Reset(EdgeHandleReading reading)
    {
        _latest = _shown = reading;
        _from = _to = Bar(reading, 0);
        _start = _changed = double.NegativeInfinity;
    }

    /// <summary>A new reading of the window.</summary>
    /// <param name="animated">False with Reduce Motion, and while nobody can see the tween.</param>
    public void Take(EdgeHandleReading reading, double now, bool animated)
    {
        _latest = reading;
        Advance(now, animated);
    }

    /// <summary>Shows the latest reading once the last change is <see cref="Interval"/> ago.</summary>
    public void Advance(double now, bool animated)
    {
        if (NextChange is not { } due || now < due)
        {
            return;
        }

        _from = Sample(now);
        _shown = _latest;
        _to = Bar(_shown, _from.Heat);
        _start = animated ? now : double.NegativeInfinity;
        _changed = now;
    }

    /// <summary>The bar now, in whole steps, so that a small change draws only a few frames.</summary>
    public EdgeHandleBar Sample(double now)
    {
        if (!IsMoving(now))
        {
            return _to;
        }

        var t = Easing.OutCubic((now - _start) / TweenSeconds);
        double Step(double from, double to) => Math.Round(Easing.Lerp(from, to, t) * EdgeHandleReading.Steps) / EdgeHandleReading.Steps;
        return new EdgeHandleBar(Step(_from.Heat, _to.Heat), Step(_from.Activity, _to.Activity), Step(_from.Glow, _to.Glow));
    }

    /// <summary>An idle bar keeps the last fill while it fades out.</summary>
    private static EdgeHandleBar Bar(EdgeHandleReading reading, double lastHeat) =>
        reading.Heat is { } heat ? new EdgeHandleBar(heat, 1, reading.Glows ? 1 : 0) : new EdgeHandleBar(lastHeat, 0, 0);
}
