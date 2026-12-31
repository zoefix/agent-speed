using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Motion;

namespace AgentSpeed.Presentation.Tuck;

/// <summary>
/// The way of a window into its handle (progress 1) and out of it (0), sampled in closed form (DESIGN 2, <i>Tuck into the
/// edge</i>): the fold eases in, a spring brings the window out, and Reduce Motion crossfades. Either starts from where the
/// other is.
/// </summary>
public struct EdgeTuckMotion
{
    public const double FoldSeconds = 0.22;
    public const double UnfoldResponse = 0.35;
    public const double UnfoldDamping = 0.8;
    public const double CrossfadeSeconds = 0.15;

    /// <summary>The spring is within <see cref="Tolerance"/> of its rest well before this.</summary>
    private const double UnfoldSeconds = 0.6;
    private const double Tolerance = 0.002;

    private double _from;
    private double _start;
    private bool _in;

    /// <summary>The window stays where it is and only the opacities change (Reduce Motion).</summary>
    public bool Crossfades { get; private set; }

    /// <summary>When the motion has ended at the latest.</summary>
    public readonly double End => _start + (Crossfades ? CrossfadeSeconds : _in ? FoldSeconds : UnfoldSeconds);

    public void Fold(double now, bool crossfade) => Begin(true, now, crossfade);

    public void Unfold(double now, bool crossfade) => Begin(false, now, crossfade);

    /// <summary>At rest in the handle or out of it, without a motion.</summary>
    public void Rest(bool tucked)
    {
        _in = tucked;
        _from = tucked ? 1 : 0;
        _start = double.NegativeInfinity;
    }

    public readonly double Value(double now)
    {
        var target = _in ? 1.0 : 0;
        var t = Math.Max(0, now - _start);
        if (now >= End)
        {
            return target;
        }

        if (Crossfades)
        {
            return _from + (target - _from) * Easing.OutCubic(t / CrossfadeSeconds);
        }

        if (_in)
        {
            var share = t / FoldSeconds;
            return _from + (target - _from) * share * share;
        }

        return Spring(t).Value;
    }

    public readonly bool IsSettled(double now) =>
        now >= End || (!_in && !Crossfades && now > _start && Spring(now - _start).IsSettled(0, Tolerance));

    private void Begin(bool tucked, double now, bool crossfade)
    {
        var from = Value(now);
        _from = from;
        _in = tucked;
        _start = now;
        Crossfades = crossfade;
    }

    private readonly DampedSpring Spring(double t)
    {
        var spring = new DampedSpring(UnfoldResponse, UnfoldDamping, _from);
        spring.Step(0, t);
        return spring;
    }
}

/// <summary>One moment between a window out on the desktop and in its handle.</summary>
/// <param name="Body">The window's disc box or square at rest.</param>
/// <param name="Rect">Where it is drawn: it shrinks into the handle, never past the edge it is docked to.</param>
/// <param name="WindowOpacity">How much of its opacity the window has.</param>
/// <param name="HandleOpacity">How much of its opacity the handle has.</param>
/// <param name="CompanionOpacity">What the window's name plate has: it goes first and comes back last.</param>
public readonly record struct EdgeTuckFrame(RectD Body, RectD Rect, double WindowOpacity, double HandleOpacity, double CompanionOpacity)
{
    /// <summary>The progress after two thirds of the fold: the window fades, and the handle appears, in the last third.</summary>
    public const double FadeStart = 4.0 / 9;

    /// <summary>The progress after one third of the fold, when the name plate is gone.</summary>
    public const double CompanionEnd = 1.0 / 9;

    /// <param name="progress">0 out, 1 in the handle; the spring swings a little past 0.</param>
    public static EdgeTuckFrame At(double progress, RectD body, RectD handle, bool crossfade)
    {
        if (crossfade)
        {
            var share = Easing.Clamp01(progress);
            return new EdgeTuckFrame(body, body, 1 - share, share, 1 - share);
        }

        var faded = Easing.Clamp01((progress - FadeStart) / (1 - FadeStart));
        var rect = new RectD(
            Easing.Lerp(body.X, handle.X, progress),
            Easing.Lerp(body.Y, handle.Y, progress),
            Easing.Lerp(body.Width, handle.Width, progress),
            Easing.Lerp(body.Height, handle.Height, progress));
        return new EdgeTuckFrame(body, rect, 1 - faded, faded, 1 - Easing.Clamp01(progress / CompanionEnd));
    }

    /// <summary>
    /// Where the whole canvas of <paramref name="window"/> is drawn, from the window's top-left corner, so that its body
    /// lands on <see cref="Rect"/>.
    /// </summary>
    public RectD Canvas(RectD window)
    {
        if (Body.IsEmpty)
        {
            return new RectD(0, 0, window.Width, window.Height);
        }

        var x = Rect.Width / Body.Width;
        var y = Rect.Height / Body.Height;
        return new RectD(
            Rect.X + (window.X - Body.X) * x - window.X,
            Rect.Y + (window.Y - Body.Y) * y - window.Y,
            window.Width * x,
            window.Height * y);
    }
}
