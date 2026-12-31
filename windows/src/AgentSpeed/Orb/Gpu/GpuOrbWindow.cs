using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentSpeed.Interop;
using AgentSpeed.Orb.Render;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Motion;
using AgentSpeed.Presentation.Orb;
using AgentSpeed.Presentation.Orb.Gpu;
using AgentSpeed.Presentation.Tuck;
using AgentSpeed.Tuck;

namespace AgentSpeed.Orb.Gpu;

/// <summary>
/// One floating orb window drawn with Direct3D 11 through DirectComposition (DESIGN 2, 2a Techniques, 2b): a raw Win32
/// popup without a redirection bitmap, so a frame costs one present instead of WPF's composition and layered-window
/// readback. Behaviour matches the WPF orb window: never activated; outside the disc it lets clicks through
/// (WS_EX_TRANSPARENT toggled by the cursor's position); dragging asks the owner for the assisted target and follows it
/// through a critically damped spring; positions are physical pixels of the disc center.
/// </summary>
internal sealed class GpuOrbWindow : IOrbWindow, IOrbHostInput, IOrbCharacterPointer, IEdgeTuckOwner
{
    private const double DragSlop = 3;
    private const double DragSettle = 0.12;
    private const double EntranceSeconds = 0.5;

    private readonly Func<double> _clock;
    private readonly OrbClock _orbClock;
    private readonly OrbHostWindow _host;
    private readonly GpuOrbSurface _surface;
    private readonly OrbAutomation _automation;
    private readonly DispatcherTimer _passThroughPoll;
    private readonly DispatcherTimer _housekeeping;
    private readonly MotionClient _mover;
    private readonly List<IOrbAttachment> _attachments = [];
    private readonly List<(nint Handle, PixelRect Rect)> _batch = [];
    private OrbWindowOptions _options;
    private bool _passThrough;
    private bool _dragging;
    private bool _dragMoved;
    private POINT _dragStartCursor;
    private PointD _dragStartCenter;
    private PointD _dragTarget;
    private PointD _center;
    private bool _hasCenter;
    private CriticalSpring _followX;
    private CriticalSpring _followY;
    private DampedSpring _moveX;
    private DampedSpring _moveY;
    private PointD _moveTarget;
    private Action? _moveDone;
    private bool _moving;
    private bool _following;
    private MotionFrames _frames;
    private readonly OrbIdle _idle = new();
    private readonly EdgeTuck _tuck;
    private OrbEdge? _tuckEdge;
    private bool _tuckQueued;
    private bool _shown;
    private bool _away;
    private bool _inHandle;
    private bool _leavePosted;
    private bool _hovering;
    private bool _discHover;
    private bool _plateHover;
    private DispatcherTimer? _hoverGrace;
    private int _pixels = 1;
    private bool _closed;

    private double _appearStart = double.NegativeInfinity;
    private bool _appearReduced;
    private double _vanishStart = double.NegativeInfinity;
    private double _vanishSeconds = 0.2;
    private double _opacity = 1;

    private readonly OrbUnitToggle _unitToggle = new();
    private DispatcherTimer? _unitTimer;
    private DispatcherTimer? _hintTimer;
    private System.Windows.Controls.ToolTip? _hint;
    private string _unitHint = string.Empty;
    private string? _discHint;
    private bool _unitHover;

    private readonly CharacterClickRule _figureClick = new(OrbNative.GetDoubleClickTime() / 1000.0);
    private DispatcherTimer? _figureTimer;
    private OrbCharacterLive? _characterLive;

    public GpuOrbWindow(string orbId, Func<double> clock, OrbClock orbClock, uint seed, GpuDevice device)
    {
        OrbId = orbId;
        _clock = clock;
        _orbClock = orbClock;
        _host = new OrbHostWindow("Agent Speed Orb", this, topmost: true);
        _automation = new OrbAutomation(() => _host.Handle);
        _surface = new GpuOrbSurface(device, orbClock, seed, _automation) { Hwnd = _host.Handle, Motion = SampleMotion };
        _mover = new MotionClient(this);
        _tuck = new EdgeTuck(this, orbClock);
        _passThroughPoll = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (_, _) => PollPassThrough(),
            Dispatcher.CurrentDispatcher);
        _passThroughPoll.Stop();
        _housekeeping = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Housekeeping(), Dispatcher.CurrentDispatcher);
        _housekeeping.Stop();
    }

    public string OrbId { get; }

    public IOrbSurface Surface => _surface;

    public nint Handle => _host.Handle;

    public PointD Center => _center;

    public bool HasCenter => _hasCenter;

    public bool IsDragging => _dragging;

    public bool IsHovered => _hovering;

    public PointD DrawnCenter { get; private set; }

    public double DisplayScale { get; private set; } = 1;

    public OrbWindowOptions Options => _options;

    public bool IsVisible => !_closed && _host.IsVisible;

    public bool IsAway => _away || _tuck.IsTucked;

    public EdgeTuck Tuck => _tuck;

    public OrbEdge? TuckEdge
    {
        get => _tuckEdge;
        set
        {
            if (_tuckEdge != value)
            {
                _tuckEdge = value;
                QueueTuck();
            }
        }
    }

    public double Opacity => _opacity;

    System.Windows.Automation.Provider.IRawElementProviderSimple? IOrbHostInput.AutomationProvider => _automation;

    public event EventHandler? OpacityChanged;

    public event EventHandler? AwayChanged;

    public event EventHandler? DashboardRequested;

    public event EventHandler? MenuRequested;

    public event EventHandler? Interacted;

    public event EventHandler<bool>? HoverChanged;

    public event EventHandler<PointD>? DragReleased;

    public event EventHandler? DragMoved;

    public event EventHandler? UnitToggleRequested;

    public Func<PointD, PointD>? DragAssist { get; set; }

    /// <summary>The orb's living-character inputs (CHARACTERS 5, <i>Behavior</i>): this window hands them the pointer and single clicks.</summary>
    public OrbCharacterLive? CharacterLive
    {
        get => _characterLive;
        set
        {
            if (_characterLive is { } old && ReferenceEquals(old.Pointer, this))
            {
                old.Pointer = null;
            }

            _characterLive = value;
            if (value is not null)
            {
                value.Pointer = this;
            }
        }
    }

    /// <summary>
    /// The pointer as fractions of the window's side (CHARACTERS 5, <c>cursor</c>): read only while the orb shows and
    /// takes the mouse, no drag moves it, the session is unlocked and the pointer is on the orb's display (physical
    /// pixels on both sides, per-monitor DPI aware).
    /// </summary>
    (double X, double Y)? IOrbCharacterPointer.PointerFraction
    {
        get
        {
            if (_closed || _options.ClickThrough || (_dragging && _dragMoved) || _surface.Locked || !_host.IsVisible || _host.Handle == 0
                || !User32.GetCursorPos(out var cursor) || !User32.GetWindowRect(_host.Handle, out var rect))
            {
                return null;
            }

            var side = rect.Right - rect.Left;
            if (side <= 0 || User32.MonitorFromPoint(cursor, MONITOR.DEFAULTTONEAREST) != User32.MonitorFromWindow(_host.Handle, MONITOR.DEFAULTTONEAREST))
            {
                return null;
            }

            return ((double)(cursor.X - rect.Left) / side, (double)(cursor.Y - rect.Top) / side);
        }
    }

    bool IOrbCharacterPointer.IsDragging => _dragging && _dragMoved;

    public void SetDimmed(bool dimmed)
    {
        if (_options.Dimmed != dimmed)
        {
            _options = _options with { Dimmed = dimmed };
            ApplyOpacity();
        }
    }

    public void Attach(IOrbAttachment attachment)
    {
        if (!_attachments.Contains(attachment))
        {
            _attachments.Add(attachment);
            if (_away || _inHandle)
            {
                attachment.SetAway(true);
            }
        }
    }

    public void Detach(IOrbAttachment attachment) => _attachments.Remove(attachment);

    public void SetPlateHover(bool hovering)
    {
        if (_plateHover != hovering)
        {
            _plateHover = hovering;
            ApplyHover();
        }

        if (hovering)
        {
            Restore();
        }
    }

    public void PlatePress(int clickCount)
    {
        Interacted?.Invoke(this, EventArgs.Empty);
        if (clickCount >= 2)
        {
            SetDragging(false);
            DashboardRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        BeginDrag();
    }

    public void PlateMove()
    {
        if (_dragging)
        {
            ContinueDrag();
        }
    }

    public void PlateRelease()
    {
        if (_dragging)
        {
            EndDrag();
        }
    }

    public void PlateMenu()
    {
        Interacted?.Invoke(this, EventArgs.Empty);
        MenuRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Configure(OrbSurfaceConfig config, OrbWindowOptions options)
    {
        var sizeChanged = Math.Abs(config.Size - _surface.Diameter) > 0.01;
        _surface.Configure(config);
        if (sizeChanged && _hasCenter)
        {
            PlaceAt(_center);
        }

        _host.Topmost = options.AlwaysOnTop;
        _tuck.Configure(EdgeHandleLooks.For(config.Appearance, config.SolidBody, config.HighContrast), config.BodyOpacity, options.AlwaysOnTop,
            options.ReduceMotion);
        var clickThroughChanged = options.ClickThrough != _options.ClickThrough;
        _options = options;
        QueueTuck();
        var returning = _idle.Hidden;
        if (_idle.Configure(options.FadeWhenIdle, options.HideWhenIdle, options.ReduceMotion, _clock()) && returning && !_idle.Hidden)
        {
            ComeBack();
        }

        ApplyOpacity();
        if (clickThroughChanged || !_initialized)
        {
            _initialized = true;
            SetClickThrough(options.ClickThrough);
        }
    }

    private bool _initialized;

    public void SetActions(IReadOnlyList<(string Name, Action Invoke)> actions) => _automation.SetActions(actions);

    public void SetUnitHint(string hint) => _unitHint = hint;

    public void SetDiscHint(string? hint)
    {
        if (_discHint == hint)
        {
            return;
        }

        _discHint = hint;
        if (_hint is { IsOpen: true } && !_unitHover)
        {
            ShowHint();
        }
    }

    public void Announce(string text) => _automation.Announce(text);

    public void SetLanguage(XmlLanguage language)
    {
        if (GpuDevice.Shared is { } device)
        {
            try
            {
                GpuOrbSurface.SetLanguage(device, language.GetSpecificCulture());
            }
            catch (InvalidOperationException)
            {
                // A language without a specific culture keeps the current shaping.
            }
        }
    }

    public void OwnPlate(Window plate) => new WindowInteropHelper(plate).Owner = _host.Handle;

    public void MoveTo(PointD center)
    {
        StopMove();
        PlaceAt(center);
    }

    public void AnimateTo(PointD center, double response = 0.35, double damping = 0.8, Action? done = null)
    {
        if (_options.ReduceMotion || !_hasCenter || !IsVisible || (Math.Abs(center.X - _center.X) < 0.5 && Math.Abs(center.Y - _center.Y) < 0.5))
        {
            StopMove();
            PlaceAt(center);
            done?.Invoke();
            return;
        }

        _moveX = new DampedSpring(response, damping, _center.X);
        _moveY = new DampedSpring(response, damping, _center.Y);
        _moveTarget = center;
        _moveDone = done;
        _moving = true;
        _tuck.Hold(EdgeTuckHold.Move, true);
        StartFrames();
    }

    /// <summary>Springs in from 0.6 × scale and 0 opacity (a new orb), or fades in with Reduce Motion.</summary>
    public void Appear()
    {
        _appearStart = _clock();
        _tuck.Enter(EntranceSeconds);
        _appearReduced = _options.ReduceMotion;
        _surface.Kick();
    }

    /// <summary>Shrinks to 0.85 and fades out (split original, merge source, removal), then runs <paramref name="done"/>.</summary>
    public void Vanish(Action done, double seconds = 0.2)
    {
        _vanishStart = _clock();
        _vanishSeconds = Math.Max(0.01, seconds);
        _surface.Kick();
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(_vanishSeconds), DispatcherPriority.Normal, (sender, _) =>
        {
            ((DispatcherTimer)sender!).Stop();
            done();
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
    }

    public void NoteActivity(bool active)
    {
        var returning = _idle.Hidden;
        if (!_idle.NoteActivity(active, _clock(), _options.ReduceMotion))
        {
            return;
        }

        if (returning)
        {
            ComeBack();
        }

        ApplyOpacity();
    }

    public void BringToFront()
    {
        if (_host.Handle != 0)
        {
            User32.SetWindowPos(_host.Handle, _host.Topmost ? HWND.TOPMOST : HWND.TOP, 0, 0, 0, 0, SWP.NOMOVE | SWP.NOSIZE | SWP.NOACTIVATE);
        }
    }

    public void Show()
    {
        if (_closed)
        {
            return;
        }

        if (_hasCenter)
        {
            PlaceAt(_center);
        }

        _host.Show();
        _surface.Visible = true;
        _housekeeping.Start();
        _shown = true;
        QueueTuck();
    }

    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _unitTimer?.Stop();
        _figureTimer?.Stop();
        _figureClick.Cancel();
        CharacterLive = null;
        _tuck.Dispose();
        SetUnitHover(false);
        _housekeeping.Stop();
        _passThroughPoll.Stop();
        _hoverGrace?.Stop();
        StopFrames();
        _surface.Visible = false;
        _surface.Dispose();
        _host.Dispose();
    }

    public BitmapSource? Snapshot() => _surface.Snapshot();

    // ---- Input (IOrbHostInput) ----

    public bool IsOnDisc(int x, int y) => IsInsideDisc(x, y);

    public bool IsOnUnit(int x, int y) => !_options.ClickThrough && !_dragging && _surface.IsOnUnit(x / DisplayScale, y / DisplayScale);

    public void OnMouseMove(int x, int y)
    {
        if (_dragging)
        {
            ContinueDrag();
            return;
        }

        UpdateHover(x, y);
        SetUnitHover(IsOnUnit(x, y));
        ScheduleHint();
    }

    public void OnMouseLeave()
    {
        SetUnitHover(false);
        HideHint();
        if (!_dragging)
        {
            SetDiscHover(false);
        }
    }

    public void OnLeftDown(int x, int y, bool doubleClick)
    {
        if (!IsInsideDisc(x, y))
        {
            return;
        }

        Interacted?.Invoke(this, EventArgs.Empty);
        _unitToggle.Press(new PointD(x / DisplayScale, y / DisplayScale), _clock(), IsOnUnit(x, y), doubleClick ? 2 : 1);
        _figureClick.Down(_clock(), x / DisplayScale, y / DisplayScale, doubleClick ? 2 : 1,
            armed: _characterLive is not null && _surface.InstrumentStyle == OrbStyle.Character && !_options.ClickThrough);
        if (doubleClick)
        {
            _unitTimer?.Stop();
            _figureTimer?.Stop();
            SetDragging(false);
            DashboardRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (BeginDrag())
        {
            _host.CaptureMouse();
        }
    }

    public void OnLeftUp()
    {
        if (!_dragging)
        {
            return;
        }

        var moved = _dragMoved;
        EndDrag();
        _host.ReleaseMouse();
        if (User32.GetCursorPos(out var cursor) && User32.GetWindowRect(_host.Handle, out var rect)
            && _unitToggle.Release(new PointD((cursor.X - rect.Left) / DisplayScale, (cursor.Y - rect.Top) / DisplayScale), _clock(), moved,
                OrbNative.GetDoubleClickTime() / 1000.0)
            && _unitToggle.DueAt is { } due)
        {
            // The toggle fires once the double-click interval passed without a second click (DESIGN 9 Switching).
            _unitTimer ??= new DispatcherTimer(DispatcherPriority.Input, Dispatcher.CurrentDispatcher);
            _unitTimer.Stop();
            _unitTimer.Interval = TimeSpan.FromSeconds(Math.Max(0.01, due - _clock() + 0.005));
            _unitTimer.Tick -= OnUnitDue;
            _unitTimer.Tick += OnUnitDue;
            _unitTimer.Start();
        }

        FigureRelease(moved);
    }

    /// <summary>
    /// A single click on a living character's orb (CHARACTERS 5, <c>click</c>): handed to her renderer once the system
    /// double-click time passed without a second click; the renderer tells whether it landed on her drawn figure.
    /// </summary>
    private void FigureRelease(bool moved)
    {
        if (!User32.GetCursorPos(out var cursor) || !User32.GetWindowRect(_host.Handle, out var rect))
        {
            _figureClick.Cancel();
            return;
        }

        _figureClick.DoubleClickInterval = OrbNative.GetDoubleClickTime() / 1000.0;
        if (_figureClick.Up(_clock(), (cursor.X - rect.Left) / DisplayScale, (cursor.Y - rect.Top) / DisplayScale, moved) is not { } delay)
        {
            return;
        }

        _figureTimer ??= new DispatcherTimer(DispatcherPriority.Input, Dispatcher.CurrentDispatcher);
        _figureTimer.Stop();
        _figureTimer.Interval = TimeSpan.FromSeconds(Math.Max(0.01, delay + 0.005));
        _figureTimer.Tick -= OnFigureDue;
        _figureTimer.Tick += OnFigureDue;
        _figureTimer.Start();
    }

    private void OnFigureDue(object? sender, EventArgs e)
    {
        _figureTimer?.Stop();
        if (_closed || _figureClick.Take(_clock() + 0.01) is not { } press)
        {
            return;
        }

        var side = _pixels / DisplayScale;
        if (side > 0 && _characterLive is { } live)
        {
            live.Click((press.X / side, press.Y / side));
            _surface.Kick();
        }
    }

    private void OnUnitDue(object? sender, EventArgs e)
    {
        _unitTimer?.Stop();
        if (_unitToggle.IsDue(_clock() + 0.01))
        {
            UnitToggleRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The unit's hover affordance (DESIGN 9 Switching); entering or leaving the unit restarts the hint.</summary>
    private void SetUnitHover(bool hovering)
    {
        if (_unitHover == hovering)
        {
            return;
        }

        _unitHover = hovering;
        _surface.SetUnitHover(hovering);
        HideHint();
    }

    /// <summary>The hover hint of what is under the cursor: the unit's, else the disc's, shown after 0.8 s.</summary>
    private string? HintText => _unitHover ? _unitHint : _discHover && !_dragging ? _discHint : null;

    private void ScheduleHint()
    {
        if (string.IsNullOrEmpty(HintText) || _hint is { IsOpen: true } || _hintTimer is { IsEnabled: true })
        {
            return;
        }

        _hintTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(OrbUnitToggle.HintDelay), DispatcherPriority.Input, (_, _) =>
        {
            _hintTimer!.Stop();
            if (!_closed)
            {
                ShowHint();
            }
        }, Dispatcher.CurrentDispatcher);
        _hintTimer.Start();
    }

    private void ShowHint()
    {
        if (string.IsNullOrEmpty(HintText))
        {
            HideHint();
            return;
        }

        _hint ??= new System.Windows.Controls.ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
        _hint.Content = HintText;
        _hint.IsOpen = true;
    }

    private void HideHint()
    {
        _hintTimer?.Stop();
        if (_hint is not null)
        {
            _hint.IsOpen = false;
        }
    }

    public void OnRightUp(int x, int y)
    {
        if (IsInsideDisc(x, y))
        {
            Interacted?.Invoke(this, EventArgs.Empty);
            MenuRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void OnCaptureLost()
    {
        if (_dragging)
        {
            EndDrag();
        }
    }

    public void OnDpiChanged()
    {
        if (_hasCenter)
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, () => PlaceAt(_center));
        }
    }

    // ---- Placement ----

    private void PlaceAt(PointD center)
    {
        _center = center;
        _hasCenter = true;
        if (_host.Handle == 0)
        {
            return;
        }

        var monitor = Monitors.FromPoint(new POINT((int)Math.Round(center.X), (int)Math.Round(center.Y)));
        var scale = monitor?.Scale ?? DisplayScale;
        var size = (int)Math.Round(_surface.Diameter * 1.5 * scale);
        var left = (int)Math.Round(center.X - size / 2.0);
        var top = (int)Math.Round(center.Y - size / 2.0);
        DrawnCenter = new PointD(left + size / 2.0, top + size / 2.0);
        DisplayScale = scale;
        _pixels = size;
        _batch.Clear();
        _batch.Add((_host.Handle, new PixelRect(left, top, size, size)));
        foreach (var attachment in _attachments)
        {
            if (attachment.Handle != 0 && attachment.Arrange(DrawnCenter, DisplayScale) is { } rect)
            {
                _batch.Add((attachment.Handle, rect));
            }
        }

        WindowBatch.Move(_batch);
        _surface.SetPixels(size, scale);
        QueueTuck();
    }

    // ---- Drag and motion ----

    private bool BeginDrag()
    {
        if (!User32.GetCursorPos(out var cursor))
        {
            return false;
        }

        StopMove();
        HideHint();
        SetDragging(true);
        _dragMoved = false;
        _dragStartCursor = cursor;
        _dragStartCenter = _center;
        _dragTarget = _center;
        return true;
    }

    private void ContinueDrag()
    {
        if (!User32.GetCursorPos(out var cursor))
        {
            return;
        }

        var dx = cursor.X - _dragStartCursor.X;
        var dy = cursor.Y - _dragStartCursor.Y;
        if (!_dragMoved && Math.Abs(dx) < DragSlop && Math.Abs(dy) < DragSlop)
        {
            return;
        }

        if (!_dragMoved)
        {
            _dragMoved = true;
            _figureClick.Cancel();
            _figureTimer?.Stop();
            _followX = new CriticalSpring(DragSettle, _center.X);
            _followY = new CriticalSpring(DragSettle, _center.Y);
        }

        var raw = new PointD(_dragStartCenter.X + dx, _dragStartCenter.Y + dy);
        _dragTarget = DragAssist?.Invoke(raw) ?? raw;
        if (_options.ReduceMotion)
        {
            PlaceAt(_dragTarget);
        }
        else
        {
            _following = true;
            StartFrames();
        }

        DragMoved?.Invoke(this, EventArgs.Empty);
    }

    private void EndDrag()
    {
        SetDragging(false);
        _following = false;
        if (!_dragMoved)
        {
            StopFrames();
            return;
        }

        PlaceAt(_dragTarget);
        DragReleased?.Invoke(this, _dragTarget);
    }

    private void SetDragging(bool dragging)
    {
        _dragging = dragging;
        _tuck.Hold(EdgeTuckHold.Drag, dragging);
    }

    private void StartFrames()
    {
        if (_frames.Start(_clock()))
        {
            _mover.Active = true;
        }
    }

    private void StopFrames()
    {
        _frames.Stop();
        _mover.Active = false;
    }

    private void OnMotionFrame()
    {
        var dt = _frames.Step(_clock());
        if (_following && _dragging)
        {
            _followX.Step(_dragTarget.X, dt);
            _followY.Step(_dragTarget.Y, dt);
            if (_followX.IsSettled(_dragTarget.X, 0.3) && _followY.IsSettled(_dragTarget.Y, 0.3))
            {
                _followX.Snap(_dragTarget.X);
                _followY.Snap(_dragTarget.Y);
                PlaceAt(_dragTarget);
                StopFrames();
                return;
            }

            PlaceAt(new PointD(_followX.Value, _followY.Value));
            return;
        }

        if (_moving)
        {
            _moveX.Step(_moveTarget.X, dt);
            _moveY.Step(_moveTarget.Y, dt);
            if (_moveX.IsSettled(_moveTarget.X, 0.3) && _moveY.IsSettled(_moveTarget.Y, 0.3))
            {
                var done = _moveDone;
                StopMove();
                PlaceAt(_moveTarget);
                done?.Invoke();
                return;
            }

            PlaceAt(new PointD(_moveX.Value, _moveY.Value));
            return;
        }

        StopFrames();
    }

    private void StopMove()
    {
        if (_moving)
        {
            _moving = false;
            _moveDone = null;
            _tuck.Hold(EdgeTuckHold.Move, false);
        }

        if (!_dragging)
        {
            StopFrames();
        }
    }

    // ---- Hover and click-through ----

    /// <summary>The disc, or the capsule around a character's body (DESIGN 2a.6), with the hover scale and a point of slack.</summary>
    private bool IsInsideDisc(int x, int y)
    {
        var scale = DisplayScale;
        var c = _pixels / 2.0;
        var hover = 1 + 0.03 * Math.Max(0, _surface.Scene.Hover);
        return OrbHitShape.Contains(_surface.InstrumentStyle, (x - c) / scale / hover, (y - c) / scale / hover, _surface.Diameter, 1 / hover);
    }

    private void UpdateHover(int x, int y)
    {
        var inside = IsInsideDisc(x, y);
        SetDiscHover(inside);
        if (inside)
        {
            Restore();
        }
        else if (!_options.ClickThrough)
        {
            SetPassThrough(true);
        }
    }

    private void SetDiscHover(bool hovering)
    {
        if (_discHover != hovering)
        {
            _discHover = hovering;
            if (!hovering)
            {
                HideHint();
            }

            ApplyHover();
        }
    }

    private void ApplyHover()
    {
        _tuck.PointerMoved();
        var hovering = _discHover || _plateHover;
        if (hovering || _attachments.Count == 0 || _dragging)
        {
            _hoverGrace?.Stop();
            SetHover(hovering);
            return;
        }

        if (_hovering && _hoverGrace is not { IsEnabled: true })
        {
            _hoverGrace ??= new DispatcherTimer(TimeSpan.FromSeconds(0.12), DispatcherPriority.Input, (_, _) =>
            {
                _hoverGrace!.Stop();
                SetHover(_discHover || _plateHover);
            }, Dispatcher.CurrentDispatcher);
            _hoverGrace.Start();
        }
    }

    private void SetHover(bool hovering)
    {
        if (_hovering == hovering)
        {
            return;
        }

        _hovering = hovering;
        _surface.SetHover(hovering);
        HoverChanged?.Invoke(this, hovering);
    }

    private void PollPassThrough()
    {
        if (!_passThrough || _host.Handle == 0 || !User32.GetCursorPos(out var cursor) || !User32.GetWindowRect(_host.Handle, out var rect))
        {
            _passThroughPoll.Stop();
            return;
        }

        var insideWindow = cursor.X >= rect.Left && cursor.X < rect.Right && cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        if (!insideWindow)
        {
            SetPassThrough(false);
        }
        else if (IsInsideDisc(cursor.X - rect.Left, cursor.Y - rect.Top))
        {
            SetPassThrough(false);
            SetDiscHover(true);
            Restore();
        }

        _tuck.PointerMoved();
    }

    private void SetPassThrough(bool enabled)
    {
        if (_options.ClickThrough || _passThrough == enabled)
        {
            return;
        }

        _passThrough = enabled;
        _host.Transparent = enabled;
        if (enabled)
        {
            SetDiscHover(false);
            _passThroughPoll.Start();
        }
        else
        {
            _passThroughPoll.Stop();
        }
    }

    private void SetClickThrough(bool enabled)
    {
        _passThrough = false;
        _passThroughPoll.Stop();
        _host.Transparent = enabled;
        if (enabled)
        {
            _discHover = false;
            _plateHover = false;
            _hoverGrace?.Stop();
            SetHover(false);
        }
    }

    // ---- Opacity, fade, appear and vanish ----

    private void Housekeeping()
    {
        _surface.Paused = WindowEffects.IsCloaked(_host.Handle);
        var now = _clock();

        // The last frame of the hide normally takes the window off the screen; this covers a surface that drew no frames.
        if (_idle.IsAway(now))
        {
            Leave();
            return;
        }

        if (_idle.Tick(engaged: _surface.Scene.HoverBlend >= 0.01 || _tuck.HoldsPointer, _options.ReduceMotion, now))
        {
            if (_idle.Hidden)
            {
                HideHint();
                if (_inHandle)
                {
                    // Only its handle is on the screen: it goes at once.
                    Leave();
                    return;
                }
            }

            ApplyOpacity();
        }
    }

    private void Restore()
    {
        if (_idle.Engage(_clock(), _options.ReduceMotion))
        {
            ApplyOpacity();
        }
    }

    /// <summary>
    /// Hide when idle faded the orb out (DESIGN 2): the window leaves the screen with its plates, draws nothing and lets the
    /// pointer through; its position, options and feed stay.
    /// </summary>
    private void Leave()
    {
        _leavePosted = false;
        if (_away || _closed || !(_idle.IsAway(_clock()) || (_inHandle && _idle.Hidden)))
        {
            return;
        }

        _away = true;
        _inHandle = false;
        TakeOff();
        RefreshTuck();
        AwayChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Back on the screen at its place, from 0 to its own opacity (the caller applies it).</summary>
    private void ComeBack()
    {
        if (!_away || _closed)
        {
            return;
        }

        _away = false;
        PutBack();
        RefreshTuck();
        AwayChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TakeOff()
    {
        _housekeeping.Stop();
        _passThroughPoll.Stop();
        _passThrough = false;
        _host.Transparent = _options.ClickThrough;
        _hoverGrace?.Stop();
        _discHover = false;
        _plateHover = false;
        SetUnitHover(false);
        HideHint();
        SetHover(false);
        SetOpacity(0);
        _surface.Visible = false;
        _host.Hide();
        foreach (var attachment in _attachments)
        {
            attachment.SetAway(true);
        }
    }

    private void PutBack()
    {
        if (_hasCenter)
        {
            PlaceAt(_center);
        }

        _surface.Visible = true;
        if (_options.TuckAtEdge)
        {
            // The last frame may be from before the orb went into its handle.
            _surface.Render(_clock());
        }

        _host.Show();
        _surface.Paused = WindowEffects.IsCloaked(_host.Handle);
        _housekeeping.Start();
        foreach (var attachment in _attachments)
        {
            attachment.SetAway(false);
        }
    }

    // ---- Tuck into the edge (IEdgeTuckOwner) ----

    /// <summary>No message says that the pointer is off a disc which snapped away from under it, so its position is checked too.</summary>
    bool IEdgeTuckOwner.IsPointerOver => _plateHover || (_discHover && User32.GetCursorPos(out var cursor)
        && User32.GetWindowRect(_host.Handle, out var rect) && IsInsideDisc(cursor.X - rect.Left, cursor.Y - rect.Top));

    bool IEdgeTuckOwner.IsLocked => _surface.Locked;

    /// <summary>The box of the disc where it rests, on the window's whole pixels.</summary>
    private RectD Body
    {
        get
        {
            var radius = _surface.Diameter / 2 * DisplayScale;
            return new RectD(DrawnCenter.X - radius, DrawnCenter.Y - radius, 2 * radius, 2 * radius);
        }
    }

    public void RefreshTuck()
    {
        if (_closed)
        {
            return;
        }

        EdgeTuckPlace? place = null;
        if (_options.TuckAtEdge && !_options.ClickThrough && _hasCenter
            && Monitors.FromPoint(new POINT((int)Math.Round(_center.X), (int)Math.Round(_center.Y))) is { } monitor)
        {
            place = EdgeTuckPlace.For(_tuckEdge, Body, monitor.WorkRect, monitor.Scale);
        }

        _tuck.Update(place, _shown && !_away);
    }

    /// <summary>Once the change of the orb's place is complete (its size, then its center, then its chosen edge) and it rests.</summary>
    private void QueueTuck()
    {
        if (_tuckQueued || _closed || _dragging || _moving || (!_options.TuckAtEdge && _tuck.IsOff))
        {
            return;
        }

        _tuckQueued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            _tuckQueued = false;
            RefreshTuck();
        });
    }

    void IEdgeTuckOwner.OnTuckChanged()
    {
        HideHint();
        MovePicture(_clock());
        AwayChanged?.Invoke(this, EventArgs.Empty);
    }

    void IEdgeTuckOwner.OnTuckFrame(double now) => MovePicture(now);

    /// <summary>Into its edge handle and out of it the compositor moves the orb's picture; the window stays where it is.</summary>
    private void MovePicture(double now)
    {
        var frame = _tuck.Sample(now, Body);
        _surface.SetMotion(frame?.Canvas(new RectD(DrawnCenter.X - _pixels / 2.0, DrawnCenter.Y - _pixels / 2.0, _pixels, _pixels)),
            frame?.WindowOpacity ?? 1);
        SetOpacity(PlateOpacity(now));
    }

    void IEdgeTuckOwner.OnPointerHeld() => Restore();

    void IEdgeTuckOwner.EnterHandle()
    {
        if (_away || _closed || _inHandle)
        {
            return;
        }

        _inHandle = true;
        TakeOff();
        if (_options.FadeWhenIdle || _options.HideWhenIdle)
        {
            // The idle rules go on without a window.
            _housekeeping.Start();
        }
    }

    void IEdgeTuckOwner.LeaveHandle(bool toFront)
    {
        if (_away || _closed)
        {
            return;
        }

        if (_inHandle)
        {
            _inHandle = false;
            PutBack();
        }

        if (toFront)
        {
            BringToFront();
        }
    }

    void IEdgeTuckOwner.OnHandleDpiChanged() => OnDpiChanged();

    void IEdgeTuckOwner.AnnounceExpanded() => Announce(_surface.AccessibleName);

    private void ApplyOpacity()
    {
        SetOpacity(PlateOpacity(_clock()));
        _surface.Kick();
    }

    // × 55 % while every source is unavailable, × the idle fade or hide.
    private double CurrentOpacity(double now) => (_options.Dimmed ? 0.55 : 1) * _idle.Value(now);

    // The plates go first on the way into the orb's edge handle.
    private double PlateOpacity(double now) => CurrentOpacity(now) * (_tuck.Sample(now, Body)?.CompanionOpacity ?? 1);

    private void SetOpacity(double opacity)
    {
        if (Math.Abs(opacity - _opacity) > 0.0005)
        {
            _opacity = opacity;
            OpacityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private OrbWindowMotion SampleMotion(double now)
    {
        var opacity = CurrentOpacity(now);
        SetOpacity(PlateOpacity(now));
        var demand = _idle.IsReturning(now) ? FrameClass.Fps60 : _idle.IsMoving(now) ? FrameClass.Fps30 : FrameClass.None;
        if (!_away && !_leavePosted && _idle.IsAway(now))
        {
            // This frame draws the orb at 0; the window leaves once it is presented.
            _leavePosted = true;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, Leave);
        }

        var scale = 1.0;
        var appear = now - _appearStart;
        if (double.IsFinite(_appearStart) && appear >= 0 && appear < EntranceSeconds)
        {
            demand = FrameClass.Fps60;
            if (_appearReduced)
            {
                opacity *= Math.Clamp(appear / 0.2, 0, 1);
            }
            else
            {
                opacity *= Math.Clamp(appear / 0.2, 0, 1);
                scale = 0.6 + 0.4 * OrbReadoutDraw.SpringPop(appear, response: 0.42, damping: 0.5);
            }
        }

        var vanish = now - _vanishStart;
        if (double.IsFinite(_vanishStart) && vanish >= 0)
        {
            var t = Math.Clamp(vanish / _vanishSeconds, 0, 1);
            opacity *= 1 - t;
            if (!_options.ReduceMotion)
            {
                scale *= 1 - 0.15 * t;
            }

            demand = t < 1 ? FrameClass.Fps60 : demand;
        }

        return new OrbWindowMotion(scale, opacity, demand);
    }

    /// <summary>Drives drag-follow and layout springs on the shared frame clock (no WPF render loop).</summary>
    private sealed class MotionClient(GpuOrbWindow owner) : IOrbFrameClient
    {
        private bool _active;

        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value)
                {
                    return;
                }

                _active = value;
                if (value)
                {
                    owner._orbClock.Register(this);
                }
                else
                {
                    owner._orbClock.Unregister(this);
                }
            }
        }

        public bool IsActive => _active;

        public bool IsPreferred => true;

        public FrameClass Demand => _active ? FrameClass.Fps60 : FrameClass.None;

        public double? NextWake => null;

        public FrameClass Cap => FrameClass.Fps60;

        public void Render(double now) => owner.OnMotionFrame();
    }
}
