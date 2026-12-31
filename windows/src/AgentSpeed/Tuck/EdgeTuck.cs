using System.Windows.Automation.Provider;
using System.Windows.Threading;
using AgentSpeed.App;
using AgentSpeed.Interop;
using AgentSpeed.Orb.Gpu;
using AgentSpeed.Orb.Render;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Orb;
using AgentSpeed.Presentation.Tuck;
using AgentSpeed.Taskbar;

namespace AgentSpeed.Tuck;

/// <summary>
/// Tucks a floating window that rests docked at a screen edge into a slim handle there, and brings it back (DESIGN 2,
/// <i>Tuck into the edge</i>). <see cref="EdgeTuckState"/> decides; this class gives it the time and the pointer, tells the
/// window (<see cref="IEdgeTuckOwner"/>) what to do and owns the handle. The pointer comes from the messages of the two
/// windows, never from a hook; the cursor is read again only while it rests between them. At rest nothing runs: one timer waits
/// for what is due, and frames are asked for only while something moves.
/// </summary>
internal sealed unsafe class EdgeTuck : IEdgeHandleInput, IOrbFrameClient, IDisposable
{
    /// <summary>A window whose handle could not be shown stays out this long before it tries again.</summary>
    private const double RetrySeconds = 10;

    private readonly IEdgeTuckOwner _owner;
    private readonly OrbClock _clock;
    private readonly EdgeTuckState _state = new();
    private readonly EdgeHandleMeter _meter = new();
    private readonly EdgeHandleCanvas _canvas = new();
    private readonly LayeredSurface _surface = new();
    private readonly EdgeHandleAutomation _automation;
    private readonly DispatcherTimer _wake;
    private EdgeHandleWindow? _handle;
    private EdgeHandleLook _look = new(OrbAppearance.Dark);
    private double _opacity = 1;
    private bool _topmost = true;
    private EdgeTuckPlace? _place;
    private EdgeTuckPlace? _handlePlace;
    private bool _shown;
    private bool _overHandle;
    private bool _between;
    private double? _blockedUntil;
    private EdgeHandleReading _reading;
    private (EdgeTuckPlace Place, double Growth, EdgeHandleBar Bar, double Opacity, EdgeHandleLook Look)? _drawn;
    private FrameClass _demand;
    private ForegroundWatch? _focus;
    private bool _refused;
    private bool _disposed;

    public EdgeTuck(IEdgeTuckOwner owner, OrbClock clock)
    {
        _owner = owner;
        _clock = clock;
        _automation = new EdgeHandleAutomation(() => _handle?.Handle ?? 0, () => Label?.Invoke() ?? string.Empty, Expand);
        _wake = new DispatcherTimer(DispatcherPriority.Input, Dispatcher.CurrentDispatcher);
        _wake.Tick += (_, _) => OnWake();
    }

    /// <summary>What screen readers say for the handle (<c>a11y.tuck.handle</c>), read when one asks.</summary>
    public Func<string>? Label { get; set; }

    /// <summary>The window is in its handle, or on its way there.</summary>
    public bool IsTucked => _state.IsTucked;

    /// <summary>The window may not tuck and is out: its switch is off, or it rests away from the edges.</summary>
    public bool IsOff => _place is null && _handlePlace is null;

    /// <summary>
    /// The window is out and the pointer on it, on the place of its handle or between the two, which counts as hovered for the
    /// idle rules.
    /// </summary>
    public bool HoldsPointer => !IsOff && _shown && !_state.IsTucked && (_between || _overHandle || _owner.IsPointerOver);

    /// <summary>Nobody can see the screen: the session is locked or the display is off.</summary>
    private bool IsUnseen => _owner.IsLocked || CompositorTicker.DisplayOff;

    private bool Animates => !_state.ReduceMotion && !IsUnseen;

    // ---- The window's side ----

    /// <param name="opacity">The window's opacity setting.</param>
    public void Configure(EdgeHandleLook look, double opacity, bool topmost, bool reduceMotion)
    {
        _look = look;
        _opacity = look.Contrast is null ? opacity : 1;
        _topmost = topmost;
        _state.ReduceMotion = reduceMotion;
        _handle?.SetTopmost(topmost);
        Draw(_clock.Now);
    }

    /// <param name="place">
    /// Where the window tucks; null while it must not: its switch is off, it is not docked, or it lets clicks through and could
    /// not be brought back.
    /// </param>
    /// <param name="shown">False while the window is hidden, and its handle with it.</param>
    public void Update(EdgeTuckPlace? place, bool shown)
    {
        if (_disposed)
        {
            return;
        }

        var now = _clock.Now;
        var before = _state.Phase;
        _place = place;
        _shown = shown;
        if (place is { } next && _handlePlace is not null)
        {
            // Even where it was: Windows moves windows itself when a display goes.
            _handlePlace = next;
            _handle?.Place(next.Target);
        }

        ReadPointer(now);
        _state.Place(MayTuck, shown, now);
        Follow(before, now);
        if (place is null && _state.Phase == EdgeTuckPhase.Out)
        {
            DropHandle();
        }
    }

    /// <summary>Something begins or ends that keeps the window out.</summary>
    public void Hold(EdgeTuckHold hold, bool on)
    {
        if (_disposed || _state.IsHeld(hold) == on)
        {
            return;
        }

        var now = _clock.Now;
        var before = _state.Phase;
        ReadPointer(now);
        _state.Hold(hold, on, now);
        Follow(before, now);
    }

    /// <summary>The window comes in for this long: it does not fold meanwhile.</summary>
    public void Enter(double seconds) => _state.Enter(_clock.Now + seconds);

    /// <summary>The pointer may have come to the window or left it.</summary>
    public void PointerMoved()
    {
        if (_disposed || IsOff)
        {
            return;
        }

        var now = _clock.Now;
        var before = _state.Phase;
        ReadPointer(now);
        Follow(before, now);
    }

    /// <summary>What the live bar shows from now on; the handle follows at most twice per second.</summary>
    public void SetReading(EdgeHandleReading reading)
    {
        _reading = reading;
        if (_disposed || _handlePlace is null)
        {
            return;
        }

        var now = _clock.Now;
        _meter.Take(reading, now, Animates);
        Follow(_state.Phase, now);
    }

    /// <summary>The session was unlocked or the display came on: the handle draws what it left out meanwhile.</summary>
    public void RefreshHandle() => Draw(_clock.Now);

    /// <summary>Where and how strongly the window is drawn at <paramref name="now"/>; null while it rests out on the desktop.</summary>
    /// <param name="body">The window's disc box or square where it rests now; one that was moved away from its handle fades.</param>
    public EdgeTuckFrame? Sample(double now, RectD body) => _handlePlace is { } place && _state.Phase != EdgeTuckPhase.Out
        ? EdgeTuckFrame.At(_state.Progress(now), body, place.Handle, _state.Crossfades || body != place.Body)
        : null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _wake.Stop();
        _demand = FrameClass.None;
        _clock.Unregister(this);
        EndFocusWatch();
        DropHandle();
    }

    // ---- The handle's side ----

    IRawElementProviderSimple IEdgeHandleInput.AutomationProvider => _automation;

    void IEdgeHandleInput.OnHandleHover(bool over)
    {
        _overHandle = over;
        PointerMoved();
    }

    void IEdgeHandleInput.OnHandlePressed()
    {
        var now = _clock.Now;
        var before = _state.Phase;
        _state.Press(now);
        Follow(before, now);
    }

    void IEdgeHandleInput.OnHandleDpiChanged() => _owner.OnHandleDpiChanged();

    /// <summary>
    /// The handle's button action (DESIGN 7): the window comes out and stays until the focus leaves. Orbs and boards never take
    /// the focus themselves, so that is when another window becomes active.
    /// </summary>
    private void Expand()
    {
        if (_disposed || !_state.IsTucked)
        {
            return;
        }

        EndFocusWatch();
        _focus = new ForegroundWatch(OnFocusLeft);
        var now = _clock.Now;
        var before = _state.Phase;
        _state.Expand(now);
        Follow(before, now);
        _owner.AnnounceExpanded();
    }

    private void OnFocusLeft()
    {
        if (_disposed || _state.IsHeld(EdgeTuckHold.Menu))
        {
            // The window's own menu is the active window for a moment.
            return;
        }

        var now = _clock.Now;
        var before = _state.Phase;
        ReadPointer(now);
        _state.EndExpansion(now);
        Follow(before, now);
    }

    private void EndFocusWatch()
    {
        _focus?.Dispose();
        _focus = null;
    }

    // ---- Time ----

    bool IOrbFrameClient.IsActive => _demand != FrameClass.None;

    bool IOrbFrameClient.IsPreferred => true;

    FrameClass IOrbFrameClient.Demand => _demand;

    double? IOrbFrameClient.NextWake => null;

    FrameClass IOrbFrameClient.Cap => FrameClass.Fps60;

    void IOrbFrameClient.Render(double now)
    {
        Advance(now);
        _owner.OnTuckFrame(now);
    }

    private void OnWake()
    {
        _wake.Stop();
        if (_disposed)
        {
            return;
        }

        var now = _clock.Now;
        if (_blockedUntil <= now)
        {
            _blockedUntil = null;
            _state.Place(MayTuck, _shown, now);
        }

        PointerMoved();
        Advance(now);
    }

    private void Advance(double now)
    {
        var before = _state.Phase;
        _state.Advance(now);
        _meter.Advance(now, Animates);
        Follow(before, now);
    }

    private bool MayTuck => _place is not null && _blockedUntil is null;

    /// <summary>
    /// Tells the state where the pointer is. On the window and on the handle their messages say so; between the two only the
    /// cursor's position does, and it is read again until it leaves.
    /// </summary>
    private void ReadPointer(double now)
    {
        var onWindow = _owner.IsPointerOver || _overHandle;
        _between = !onWindow && _shown && _state.Phase != EdgeTuckPhase.Tucked && (_handlePlace ?? _place) is { } place
            && User32.GetCursorPos(out var cursor) && place.Corridor.Contains(new PointD(cursor.X, cursor.Y));
        _state.Pointer(onWindow || _between, _overHandle, now);
    }

    /// <summary>Does what the state decided since it was in <paramref name="before"/>, then draws the handle and plans what is next.</summary>
    private void Follow(EdgeTuckPhase before, double now)
    {
        var phase = _state.Phase;
        if (phase != before)
        {
            switch (phase)
            {
                case EdgeTuckPhase.Folding when !Raise(now):
                    // Without its handle the window would be lost: it stays out.
                    _blockedUntil = now + RetrySeconds;
                    _state.Place(false, _shown, now);
                    Follow(phase, now);
                    return;
                case EdgeTuckPhase.Tucked:
                    // This frame draws the window at 0; it leaves the screen after it.
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, EnterHandle);
                    break;
                case EdgeTuckPhase.Unfolding:
                    _owner.LeaveHandle(_state.ComesToFront);
                    break;
                case EdgeTuckPhase.Out:
                    Lower();
                    ReadPointer(now);
                    if (_place is null)
                    {
                        DropHandle();
                    }

                    break;
            }

            _owner.OnTuckChanged();
        }

        if (!_state.IsExpanded)
        {
            EndFocusWatch();
        }

        if ((_between || _overHandle) && HoldsPointer)
        {
            _owner.OnPointerHeld();
        }

        Draw(now);
        Animate(now);
        Schedule(now);
    }

    private void EnterHandle()
    {
        if (!_disposed && _state.Phase == EdgeTuckPhase.Tucked)
        {
            _owner.EnterHandle();
        }
    }

    private void Animate(double now)
    {
        var demand = _disposed || _handlePlace is null ? FrameClass.None
            : _state.IsMoving || _state.IsGrowing(now) ? FrameClass.Fps60
            : _meter.IsMoving(now) ? FrameClass.Fps30
            : FrameClass.None;
        var before = _demand;
        _demand = demand;
        if (demand == before)
        {
            return;
        }

        if (before == FrameClass.None)
        {
            _clock.Register(this);
        }
        else if (demand == FrameClass.None)
        {
            _clock.Unregister(this);
        }
        else
        {
            _clock.Reschedule();
        }
    }

    private void Schedule(double now)
    {
        _wake.Stop();
        if (_disposed)
        {
            return;
        }

        var next = Earlier(_state.NextWake, _handlePlace is null ? null : _meter.NextChange);
        next = Earlier(next, _between ? now + EdgeTuckState.FoldDelay : null);
        next = Earlier(next, _place is null ? null : _blockedUntil);
        if (next is { } due)
        {
            _wake.Interval = TimeSpan.FromSeconds(Math.Clamp(due - now, 0.005, 60));
            _wake.Start();
        }
    }

    private static double? Earlier(double? a, double? b) => a is { } x && b is { } y ? Math.Min(x, y) : a ?? b;

    // ---- The handle ----

    /// <summary>Brings the handle up, still invisible; false when Windows does not let it.</summary>
    private bool Raise(double now)
    {
        if (_place is not { } place)
        {
            return false;
        }

        try
        {
            _handle ??= new EdgeHandleWindow(_owner.Handle, this);
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Warn("An edge handle could not be made.", ex);
            return false;
        }

        _handlePlace = place;
        _meter.Reset(_reading);
        _drawn = null;
        _handle.Place(place.Target);
        if (!Draw(now))
        {
            _handlePlace = null;
            return false;
        }

        _handle.Show(_topmost);
        return true;
    }

    /// <summary>Puts the handle away: the window is out, or hidden.</summary>
    private void Lower()
    {
        _handle?.Hide();
        _overHandle = false;
        _handlePlace = null;
    }

    private void DropHandle()
    {
        _handle?.Dispose();
        _handle = null;
        _surface.Dispose();
    }

    /// <summary>Draws the handle when it looks different from what is on the screen; false when Windows did not take it.</summary>
    private bool Draw(double now)
    {
        if (_handle is not { Handle: not 0 } handle || _handlePlace is not { } place)
        {
            return true;
        }

        if (_drawn is not null && IsUnseen)
        {
            return true;
        }

        var share = Sample(now, place.Body)?.HandleOpacity ?? 0;
        var next = (Place: place, Growth: _state.Growth(now), Bar: _meter.Sample(now), Opacity: _opacity * share, Look: _look);
        if (_drawn == next)
        {
            return true;
        }

        var error = 0;
        var shown = false;
        if (_surface.Ensure((int)place.Target.Width, (int)place.Target.Height))
        {
            var pixels = new Span<uint>((void*)_surface.Bits, _surface.Width * _surface.Height);
            _canvas.Draw(pixels, _surface.Width, _surface.Height, place, next.Growth, next.Look, next.Bar, next.Opacity);
            shown = _surface.Present(handle.Handle, out error);
        }

        if (shown)
        {
            _drawn = next;
        }
        else if (!_refused)
        {
            AppLog.Warn($"An edge handle was not drawn (error {error}).");
        }

        _refused = !shown;
        return shown;
    }
}
