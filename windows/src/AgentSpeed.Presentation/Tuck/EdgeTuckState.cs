using AgentSpeed.Presentation.Motion;

namespace AgentSpeed.Presentation.Tuck;

/// <summary>What is going on with a window, so that it stays out of its handle (DESIGN 2, <i>Tuck into the edge</i>).</summary>
[Flags]
public enum EdgeTuckHold
{
    None = 0,

    /// <summary>The pointer drags it or holds it down.</summary>
    Drag = 1,

    /// <summary>It is on its way to its place.</summary>
    Move = 2,

    /// <summary>Its context menu is open.</summary>
    Menu = 4,

    /// <summary>Its source chip, a tooltip or a score card shows beside it.</summary>
    Card = 8,

    /// <summary>The undo chip hangs on it.</summary>
    Undo = 16,

    /// <summary>Settings rings it.</summary>
    Highlight = 32,
}

public enum EdgeTuckPhase
{
    /// <summary>Out on the desktop.</summary>
    Out,
    Folding,

    /// <summary>In its handle: the window is off the screen.</summary>
    Tucked,
    Unfolding,
}

/// <summary>
/// When a window is out on the desktop and when it is in its edge handle (DESIGN 2, <i>Tuck into the edge</i>). It folds once
/// it may tuck, nothing is going on with it and the pointer has been away for 0.5 s. A pointer on the handle lets it grow for
/// 0.12 s and then brings the window out; one that returns to the window during the fold turns it back from where it is. Times
/// are seconds of the window's clock: it calls <see cref="Advance"/> when <see cref="NextWake"/> is due and on every frame
/// while the window moves.
/// </summary>
public sealed class EdgeTuckState
{
    public const double FoldDelay = 0.5;
    public const double GrowSeconds = 0.12;

    private EdgeTuckMotion _motion;
    private bool _mayTuck;
    private bool _shown;
    private EdgeTuckHold _holds;
    private bool _onWindow;
    private bool _onHandle;
    private bool _visited;
    private double _entersUntil = double.NegativeInfinity;
    private double? _foldAt;
    private double? _unfoldAt;
    private double _growthFrom;
    private double _growthStart = double.NegativeInfinity;
    private bool _grown;

    public EdgeTuckPhase Phase { get; private set; }

    /// <summary>In its handle, or on its way there.</summary>
    public bool IsTucked => Phase is EdgeTuckPhase.Folding or EdgeTuckPhase.Tucked;

    public bool IsMoving => Phase is EdgeTuckPhase.Folding or EdgeTuckPhase.Unfolding;

    /// <summary>The user went for the window as it came out last, so it comes in front of its level.</summary>
    public bool ComesToFront { get; private set; }

    /// <summary>An assistive app brought the window out: it stays until <see cref="EndExpansion"/>, or until the pointer came and left.</summary>
    public bool IsExpanded { get; private set; }

    /// <summary>Reduce Motion: the motions that start from now on crossfade, and the handle grows at once.</summary>
    public bool ReduceMotion { get; set; }

    public bool Crossfades => _motion.Crossfades;

    /// <summary>When <see cref="Advance"/> has something to do next, or null.</summary>
    public double? NextWake
    {
        get
        {
            var next = _foldAt ?? _unfoldAt;
            return IsMoving && (next is not { } at || _motion.End < at) ? _motion.End : next;
        }
    }

    /// <summary>0 out on the desktop, 1 in the handle.</summary>
    public double Progress(double now) => Phase switch
    {
        EdgeTuckPhase.Out => 0,
        EdgeTuckPhase.Tucked => 1,
        _ => _motion.Value(now),
    };

    /// <summary>0 the handle at rest, 1 grown under the pointer.</summary>
    public double Growth(double now)
    {
        var target = _grown ? 1.0 : 0;
        return IsGrowing(now) ? Easing.Lerp(_growthFrom, target, Easing.OutCubic((now - _growthStart) / GrowSeconds)) : target;
    }

    public bool IsGrowing(double now) => now < _growthStart + GrowSeconds;

    /// <param name="mayTuck">Its switch is on, it rests docked at an edge and the pointer can reach it.</param>
    /// <param name="shown">False while the window is hidden, and its handle with it; shown again it starts out on the desktop.</param>
    public void Place(bool mayTuck, bool shown, double now)
    {
        _mayTuck = mayTuck;
        _shown = shown;
        Decide(now);
    }

    /// <summary>The window comes in until <paramref name="until"/> (a new orb springs in); the 0.5 s start after that.</summary>
    public void Enter(double until) => _entersUntil = until;

    public bool IsHeld(EdgeTuckHold hold) => (_holds & hold) != EdgeTuckHold.None;

    public void Hold(EdgeTuckHold hold, bool on, double now)
    {
        _holds = on ? _holds | hold : _holds & ~hold;
        Decide(now);
    }

    /// <param name="onWindow">The pointer is on the window where it rests, or between it and its handle.</param>
    /// <param name="onHandle">The pointer is on the handle's target.</param>
    public void Pointer(bool onWindow, bool onHandle, double now)
    {
        _onWindow = onWindow;
        _onHandle = onHandle;
        if (IsExpanded)
        {
            IsExpanded = onWindow || !_visited;
            _visited |= onWindow;
        }

        Decide(now);
    }

    /// <summary>A click on the handle: the window comes out at once.</summary>
    public void Press(double now)
    {
        if (_shown && IsTucked)
        {
            Unfold(now, toFront: true);
        }
    }

    /// <summary>The handle's action for assistive apps: the window comes out and stays for someone who may not point at it.</summary>
    public void Expand(double now)
    {
        if (_shown && IsTucked)
        {
            IsExpanded = true;
            _visited = false;
            Unfold(now, toFront: true);
        }
    }

    /// <summary>The focus went elsewhere after <see cref="Expand"/>.</summary>
    public void EndExpansion(double now)
    {
        IsExpanded = false;
        Decide(now);
    }

    /// <summary>Does what is due at <paramref name="now"/>.</summary>
    public void Advance(double now)
    {
        if (IsMoving && _motion.IsSettled(now))
        {
            _motion.Rest(IsTucked);
            Phase = IsTucked ? EdgeTuckPhase.Tucked : EdgeTuckPhase.Out;
            if (Phase == EdgeTuckPhase.Out)
            {
                Grow(false, double.NegativeInfinity);
            }
        }

        if (_foldAt is { } fold && now >= fold)
        {
            Fold(now);
        }
        else if (_unfoldAt is { } unfold && now >= unfold)
        {
            Unfold(now, toFront: true);
        }
    }

    private void Decide(double now)
    {
        if (!_shown)
        {
            Reset();
        }
        else if (!IsTucked)
        {
            var mayFold = _mayTuck && _holds == EdgeTuckHold.None && !IsExpanded && !_onWindow;
            _foldAt = mayFold ? _foldAt ?? Math.Max(now, _entersUntil) + FoldDelay : null;
        }
        else if (!_mayTuck || _holds != EdgeTuckHold.None)
        {
            Unfold(now, toFront: false);
        }
        else if (Phase == EdgeTuckPhase.Folding)
        {
            if (_onWindow || _onHandle)
            {
                Unfold(now, toFront: true);
            }
        }
        else if (_onHandle)
        {
            if (_unfoldAt is null)
            {
                _unfoldAt = now + GrowSeconds;
                Grow(true, now);
            }
        }
        else if (_unfoldAt is not null)
        {
            _unfoldAt = null;
            Grow(false, now);
        }
    }

    private void Fold(double now)
    {
        _foldAt = null;
        Grow(false, double.NegativeInfinity);
        _motion.Fold(now, ReduceMotion);
        Phase = EdgeTuckPhase.Folding;
    }

    private void Unfold(double now, bool toFront)
    {
        _unfoldAt = null;
        ComesToFront = toFront;
        _motion.Unfold(now, ReduceMotion);
        Phase = EdgeTuckPhase.Unfolding;
    }

    private void Reset()
    {
        _foldAt = null;
        _unfoldAt = null;
        IsExpanded = false;
        Grow(false, double.NegativeInfinity);
        _motion.Rest(false);
        Phase = EdgeTuckPhase.Out;
    }

    /// <param name="start">Negative infinity: at once.</param>
    private void Grow(bool grown, double start)
    {
        _growthFrom = double.IsFinite(start) ? Growth(start) : 0;
        _growthStart = ReduceMotion ? double.NegativeInfinity : start;
        _grown = grown;
    }
}
