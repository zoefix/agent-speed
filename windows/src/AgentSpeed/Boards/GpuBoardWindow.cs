using System.Windows.Automation.Provider;
using System.Windows.Threading;
using AgentSpeed.Boards.Gpu;
using AgentSpeed.Boards.Layers;
using AgentSpeed.Interop;
using AgentSpeed.Orb;
using AgentSpeed.Orb.Gpu;
using AgentSpeed.Orb.Render;
using AgentSpeed.Presentation.Boards;
using AgentSpeed.Presentation.Boards.Effects;
using AgentSpeed.Presentation.Boards.Live;
using AgentSpeed.Presentation.Boards.Scene;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Motion;
using AgentSpeed.Presentation.Orb;
using AgentSpeed.Presentation.Tuck;
using AgentSpeed.Tuck;

namespace AgentSpeed.Boards;

/// <summary>The window side of a board's settings (DESIGN 2c, Interaction and window).</summary>
/// <param name="HandleLook">The look of its edge handle; null: the dark one.</param>
internal readonly record struct BoardWindowOptions(bool AlwaysOnTop = true, bool ClickThrough = false, double Opacity = 1, bool ReduceMotion = false,
    bool FadeWhenIdle = false, bool TuckAtEdge = false, EdgeHandleLook? HandleLook = null);

/// <summary>
/// One floating board (DESIGN 2c, Interaction and window): a composition window like the GPU orbs' (no redirection bitmap,
/// never activated, a tool window), the board's square and a 40 pt margin for its bloom. Clicks pass through the margin and,
/// with click-through on, everywhere. Drag anywhere on the square; a release within 24 pt of a work-area edge snaps to the
/// 12 pt margin. With fade when idle on, the orbs' rule (<see cref="IdleFade"/>) dims the square and its bloom together.
/// With tuck at the edge on, a board docked at an edge folds into its handle (<see cref="EdgeTuck"/>). Positions are physical
/// pixels of the square's center.
/// </summary>
internal sealed class GpuBoardWindow : IOrbHostInput, IEdgeTuckOwner, IDisposable
{
    private const double DragSlop = 3;
    private const double DragSettle = 0.12;

    private readonly Func<double> _clock;
    private readonly OrbHostWindow _host;
    private readonly BoardSurface _surface;
    private readonly DispatcherTimer _passThroughPoll;
    private readonly DispatcherTimer _housekeeping;
    private readonly FrameClient _mover;
    private readonly FrameClient _fader;
    private readonly IdleFade _idleFade = new();
    private readonly EdgeTuck _tuck;
    private readonly BoardAutomation _automation;
    private BoardWindowOptions _options;
    private bool _passThrough;
    private bool _dragging;
    private bool _dragMoved;
    private POINT _dragStartCursor;
    private (int X, int Y) _press;
    private PointD _dragStartCenter;
    private PointD _dragTarget;
    private PointD _center;
    private bool _hasCenter;
    private CriticalSpring _followX;
    private CriticalSpring _followY;
    private DampedSpring _moveX;
    private DampedSpring _moveY;
    private PointD _moveTarget;
    private bool _moving;
    private double _lastFrame;
    private string? _hovered;
    private bool _pointerOver;
    private OrbEdge? _tuckEdge;
    private bool _tuckQueued;
    private bool _shown;
    private bool _inHandle;
    private bool _closed;

    public GpuBoardWindow(string boardId, GpuDevice device, OrbClock orbClock, BoardStyle style, BoardSize size, IBoardLayerPainter painter, uint seed = 1)
    {
        BoardId = boardId;
        _clock = () => orbClock.Now;
        _host = new OrbHostWindow("Agent Speed Board", this, topmost: true);
        _surface = new BoardSurface(device, orbClock, style, size, painter, seed) { Hwnd = _host.Handle };
        _mover = new FrameClient(orbClock, FrameClass.Fps60, preferred: true, _ => OnMotionFrame());
        _fader = new FrameClient(orbClock, FrameClass.Fps30, preferred: false, OnFadeFrame);
        _tuck = new EdgeTuck(this, orbClock);
        _automation = new BoardAutomation(() => _host.Handle, RowBounds);
        _passThroughPoll = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (_, _) => PollPassThrough(),
            Dispatcher.CurrentDispatcher);
        _passThroughPoll.Stop();
        _housekeeping = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Housekeeping(), Dispatcher.CurrentDispatcher);
        _housekeeping.Stop();
    }

    public string BoardId { get; }

    public BoardSurface Surface => _surface;

    public nint Handle => _host.Handle;

    public PointD Center => _center;

    public double DisplayScale { get; private set; } = 1;

    public bool IsDragging => _dragging;

    public bool IsVisible => !_closed && _host.IsVisible;

    /// <summary>Out on the desktop or in its edge handle: the other windows keep clear of its place.</summary>
    public bool IsShown => !_closed && _shown;

    /// <summary>Tucks the board into a handle at the screen edge it rests docked to (DESIGN 2, <i>Tuck into the edge</i>).</summary>
    public EdgeTuck Tuck => _tuck;

    /// <summary>The edge the last drag chose (its position record's <c>tuckEdge</c>); null: none, the board's place tells.</summary>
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

    /// <summary>The square's center where the last drag let go of it, before it snapped.</summary>
    public PointD ReleasedAt => _dragTarget;

    /// <summary>Faded when idle (DESIGN 2c): the board is at 45 % of its opacity.</summary>
    public bool IsFaded => _idleFade.Faded;

    /// <summary>The drag ended (after snapping): the owner saves the position for the arrangement.</summary>
    public event EventHandler<PointD>? DragReleased;

    public event EventHandler? MenuRequested;

    public event EventHandler? DashboardRequested;

    /// <summary>
    /// What the cursor is over changed (the tooltip or score card, the expansion's interaction): a group or sub row's key, the
    /// hero's 性能 (<see cref="BoardScoreCards.HeroKey"/>), or null.
    /// </summary>
    public event EventHandler<string?>? HoveredRowChanged;

    /// <summary>A click without a drag on a group row (its key): the group's sub-agents expand or collapse.</summary>
    public event EventHandler<string>? RowClicked;

    /// <summary>The board's list element (<c>a11y.board</c>), its row items and its actions.</summary>
    public BoardAutomation Automation => _automation;

    public IRawElementProviderSimple? AutomationProvider => _automation;

    /// <summary>The board's rounded square in screen pixels (the window less its bloom margin), or null.</summary>
    public RECT? SquareRect()
    {
        if (_host.Handle == 0 || !User32.GetWindowRect(_host.Handle, out var window))
        {
            return null;
        }

        var margin = (int)Math.Round(BoardCanvas.Margin * DisplayScale);
        return new RECT(window.Left + margin, window.Top + margin, window.Right - margin, window.Bottom - margin);
    }

    /// <summary>The hero's 性能 as last drawn (glass: the dial; neon: digits and meter; timing: its row) in screen pixels, or null.</summary>
    public RECT? ScoreRect()
    {
        if (_surface.Scene.Gauge.ScoreArea is not { } area || _host.Handle == 0 || !User32.GetWindowRect(_host.Handle, out var window))
        {
            return null;
        }

        return new RECT((int)Math.Round(window.Left + area.Left * DisplayScale), (int)Math.Round(window.Top + area.Top * DisplayScale),
            (int)Math.Round(window.Left + area.Right * DisplayScale), (int)Math.Round(window.Top + area.Bottom * DisplayScale));
    }

    /// <summary>
    /// Hit-tests the cursor again where it rests, so a hover follows the row that the ranking moved under it (called on each
    /// tick while a tooltip or card is up or due).
    /// </summary>
    public void RefreshHover()
    {
        if (_dragging || _closed || _options.ClickThrough || _host.Handle == 0 || !User32.GetCursorPos(out var cursor) ||
            !User32.GetWindowRect(_host.Handle, out var rect))
        {
            return;
        }

        var (x, y) = (cursor.X - rect.Left, cursor.Y - rect.Top);
        if (cursor.X < rect.Left || cursor.X >= rect.Right || cursor.Y < rect.Top || cursor.Y >= rect.Bottom || !IsOnDisc(x, y))
        {
            SetPointerOver(false);
            SetHovered(null, null);
            return;
        }

        SetPointerOver(true);
        Hover(x, y, atRest: true);
    }

    /// <summary>A shown row's rectangle in screen pixels where it is heading (a moving row: its new place), or null.</summary>
    public RECT? RowRect(string key)
    {
        if (_host.Handle == 0 || !User32.GetWindowRect(_host.Handle, out var window))
        {
            return null;
        }

        var scene = _surface.Scene;
        foreach (var row in scene.Rows)
        {
            if (!row.Leaving && string.Equals(row.Key, key, StringComparison.Ordinal))
            {
                var metrics = scene.Metrics;
                var left = window.Left + (BoardCanvas.Margin + metrics.ListLeft) * DisplayScale;
                var top = window.Top + (BoardCanvas.Margin + metrics.ListTop + row.Target) * DisplayScale;
                return new RECT((int)Math.Round(left), (int)Math.Round(top), (int)Math.Round(left + metrics.ListWidth * DisplayScale),
                    (int)Math.Round(top + row.Entry.Height * DisplayScale));
            }
        }

        return null;
    }

    public void Configure(BoardStyle style, BoardSize size, BoardEffectsPolicy policy, BoardWindowOptions options)
    {
        var resized = size != _surface.Scene.Size;
        _options = options;
        _surface.Configure(style, size, policy with { ReduceMotion = policy.ReduceMotion || options.ReduceMotion });
        if (!options.FadeWhenIdle)
        {
            _idleFade.Restore();
        }

        ApplyOpacity(_clock());
        _host.Topmost = options.AlwaysOnTop;
        _tuck.Configure(options.HandleLook ?? new EdgeHandleLook(OrbAppearance.Dark), options.Opacity, options.AlwaysOnTop, options.ReduceMotion);
        SetClickThrough(options.ClickThrough);
        if (resized && _hasCenter)
        {
            PlaceAt(_center);
        }

        QueueTuck();
    }

    public void Apply(BoardTick tick) => _surface.Apply(tick);

    /// <summary>The board's own idle state drives its fade when idle (its tier idle for 60 s); activity restores it at once.</summary>
    public void NoteActivity(bool active)
    {
        if (_idleFade.NoteActivity(active, _clock()))
        {
            ApplyOpacity(_clock());
        }
    }

    public void MoveTo(PointD center)
    {
        StopMove();
        PlaceAt(center);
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

    public void Hide()
    {
        _shown = false;
        _inHandle = false;
        _surface.Visible = false;
        _housekeeping.Stop();
        _host.Hide();
        RefreshTuck();
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _tuck.Dispose();
        _housekeeping.Stop();
        _passThroughPoll.Stop();
        _mover.Active = false;
        _fader.Active = false;
        _surface.Visible = false;
        _surface.Dispose();
        _host.Dispose();
    }

    // ---- Input (IOrbHostInput) ----

    public bool IsOnDisc(int x, int y) => _surface.Scene.Canvas.Contains(x / DisplayScale, y / DisplayScale);

    public bool IsOnUnit(int x, int y) => false;

    public void OnMouseMove(int x, int y)
    {
        if (_dragging)
        {
            ContinueDrag();
            return;
        }

        if (!IsOnDisc(x, y))
        {
            SetPointerOver(false);
            SetHovered(null, null);
            if (!_options.ClickThrough)
            {
                SetPassThrough(true);
            }

            return;
        }

        SetPointerOver(true);
        Hover(x, y);
    }

    public void OnMouseLeave()
    {
        if (!_dragging)
        {
            SetPointerOver(false);
            SetHovered(null, null);
        }
    }

    public void OnLeftDown(int x, int y, bool doubleClick)
    {
        if (!IsOnDisc(x, y))
        {
            return;
        }

        if (doubleClick)
        {
            SetDragging(false);
            DashboardRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        _press = (x, y);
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

        EndDrag();
        _host.ReleaseMouse();
    }

    public void OnRightUp(int x, int y)
    {
        if (IsOnDisc(x, y))
        {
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
        var size = (int)Math.Round(_surface.Scene.Canvas.Extent * scale);
        var left = (int)Math.Round(center.X - size / 2.0);
        var top = (int)Math.Round(center.Y - size / 2.0);
        DisplayScale = scale;
        User32.SetWindowPos(_host.Handle, 0, left, top, size, size, SWP.NOZORDER | SWP.NOACTIVATE);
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
        SetDragging(true);
        _dragMoved = false;
        SetPointerOver(true);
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
            _followX = new CriticalSpring(DragSettle, _center.X);
            _followY = new CriticalSpring(DragSettle, _center.Y);
            SetHovered(null, null);
        }

        _dragTarget = new PointD(_dragStartCenter.X + dx, _dragStartCenter.Y + dy);
        if (_options.ReduceMotion)
        {
            PlaceAt(_dragTarget);
        }
        else
        {
            StartFrames();
        }
    }

    private void SetDragging(bool dragging)
    {
        _dragging = dragging;
        _tuck.Hold(EdgeTuckHold.Drag, dragging);
    }

    private void EndDrag()
    {
        SetDragging(false);
        if (!_dragMoved)
        {
            StopFrames();
            if (_surface.Scene.HitRow(_press.X / DisplayScale, _press.Y / DisplayScale) is { Entry.Kind: BoardEntryKind.Group } row)
            {
                RowClicked?.Invoke(this, row.Key);
            }

            return;
        }

        var monitor = Monitors.FromPoint(new POINT((int)Math.Round(_dragTarget.X), (int)Math.Round(_dragTarget.Y)));
        var snapped = monitor is null ? _dragTarget : BoardPlacement.Release(_dragTarget, _surface.Scene.Size, monitor.WorkRect, monitor.Scale);
        if (_options.ReduceMotion)
        {
            PlaceAt(snapped);
        }
        else
        {
            var from = new PointD(_followX.Value, _followY.Value);
            _moveX = new DampedSpring(0.35, 0.8, from.X);
            _moveY = new DampedSpring(0.35, 0.8, from.Y);
            _moveTarget = snapped;
            _moving = true;
            _tuck.Hold(EdgeTuckHold.Move, true);
            StartFrames();
        }

        DragReleased?.Invoke(this, snapped);
    }

    private void StartFrames()
    {
        if (!_mover.Active)
        {
            _lastFrame = _clock();
        }

        _mover.Active = true;
    }

    private void StopFrames() => _mover.Active = false;

    private void OnMotionFrame()
    {
        var now = _clock();
        var dt = Math.Clamp(now - _lastFrame, 0, 0.05);
        _lastFrame = now;
        if (_dragging && _dragMoved)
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
                StopMove();
                PlaceAt(_moveTarget);
                return;
            }

            PlaceAt(new PointD(_moveX.Value, _moveY.Value));
            return;
        }

        StopFrames();
    }

    private void StopMove()
    {
        _moving = false;
        _tuck.Hold(EdgeTuckHold.Move, false);
        if (!_dragging)
        {
            StopFrames();
        }
    }

    // ---- Hover and click-through ----

    // A window point (pixels): the hero's 性能, a group or sub row (a group row's tint lifts), or nothing; `atRest` tests where the
    // rows are heading.
    private void Hover(int x, int y, bool atRest = false)
    {
        var scene = _surface.Scene;
        var (px, py) = (x / DisplayScale, y / DisplayScale);
        if (scene.HitScore(px, py))
        {
            SetHovered(null, BoardScoreCards.HeroKey);
            return;
        }

        var row = scene.HitRow(px, py, atRest);
        SetHovered(row is { Entry.Kind: BoardEntryKind.Group } ? row.Key : null,
            row is { Entry.Kind: BoardEntryKind.Group or BoardEntryKind.Sub } ? row.Key : null);
    }

    private void SetHovered(string? tint, string? target)
    {
        _surface.SetHovered(tint);
        if (!string.Equals(_hovered, target, StringComparison.Ordinal))
        {
            _hovered = target;
            HoveredRowChanged?.Invoke(this, target);
        }
    }

    private void PollPassThrough()
    {
        if (!_passThrough || _host.Handle == 0 || !User32.GetCursorPos(out var cursor) || !User32.GetWindowRect(_host.Handle, out var rect))
        {
            _passThroughPoll.Stop();
            return;
        }

        var insideWindow = cursor.X >= rect.Left && cursor.X < rect.Right && cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        if (!insideWindow || IsOnDisc(cursor.X - rect.Left, cursor.Y - rect.Top))
        {
            SetPassThrough(false);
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
            SetPointerOver(false);
            SetHovered(null, null);
        }
    }

    private System.Windows.Rect RowBounds(string key) =>
        RowRect(key) is { } r ? new System.Windows.Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : System.Windows.Rect.Empty;

    private void Housekeeping()
    {
        _surface.Paused = WindowEffects.IsCloaked(_host.Handle);
        var now = _clock();
        if (_idleFade.TryFade(_options.FadeWhenIdle, engaged: _pointerOver || _dragging || _tuck.HoldsPointer, _options.ReduceMotion, now))
        {
            ApplyOpacity(now);
        }
    }

    // ---- Fade when idle ----

    // The pointer on the square (hover or a drag) restores a faded board at once and keeps it from fading.
    private void SetPointerOver(bool over)
    {
        var changed = _pointerOver != over;
        _pointerOver = over;
        if (over && _idleFade.Restore())
        {
            ApplyOpacity(_clock());
        }

        if (changed)
        {
            _tuck.PointerMoved();
        }
    }

    // The board's opacity × the idle fade; the 0.6 s fade draws at 30 fps on the shared clock, then nothing.
    private void ApplyOpacity(double now)
    {
        _surface.Opacity = Math.Clamp(_options.Opacity, 0, 1) * _idleFade.Value(now);
        _fader.Active = _idleFade.IsFading(now);
    }

    private void OnFadeFrame(double now) => ApplyOpacity(now);

    // ---- Tuck into the edge (IEdgeTuckOwner) ----

    /// <summary>No message says that the pointer is off a square which snapped away from under it, so its position is checked too.</summary>
    bool IEdgeTuckOwner.IsPointerOver => _pointerOver && User32.GetCursorPos(out var cursor) && User32.GetWindowRect(_host.Handle, out var rect)
        && IsOnDisc(cursor.X - rect.Left, cursor.Y - rect.Top);

    bool IEdgeTuckOwner.IsLocked => _surface.Locked;

    /// <summary>The window at rest, on whole pixels, and the square in it.</summary>
    private (RectD Window, RectD Square) Bounds()
    {
        var size = Math.Round(_surface.Scene.Canvas.Extent * DisplayScale);
        var window = new RectD(Math.Round(_center.X - size / 2), Math.Round(_center.Y - size / 2), size, size);
        var side = BoardSizes.Side(_surface.Scene.Size) * DisplayScale;
        return (window, new RectD(window.Center.X - side / 2, window.Center.Y - side / 2, side, side));
    }

    /// <summary>Works out again where the board tucks (its display's usable area may have changed).</summary>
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
            place = EdgeTuckPlace.For(_tuckEdge, Bounds().Square, monitor.WorkRect, monitor.Scale);
        }

        _tuck.Update(place, _shown);
    }

    /// <summary>Once the change of the board's place is complete (its size, then its center, then its chosen edge) and it rests.</summary>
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

    void IEdgeTuckOwner.OnTuckChanged() => MovePicture(_clock());

    void IEdgeTuckOwner.OnTuckFrame(double now) => MovePicture(now);

    /// <summary>Into its edge handle and out of it the compositor moves the board's picture; the window stays where it is.</summary>
    private void MovePicture(double now)
    {
        var (window, square) = Bounds();
        var frame = _tuck.Sample(now, square);
        _surface.SetMotion(frame?.Canvas(window), frame?.WindowOpacity ?? 1);
    }

    void IEdgeTuckOwner.OnPointerHeld()
    {
        if (_idleFade.Restore())
        {
            ApplyOpacity(_clock());
        }
    }

    void IEdgeTuckOwner.EnterHandle()
    {
        if (!_shown || _closed || _inHandle)
        {
            return;
        }

        _inHandle = true;
        _passThroughPoll.Stop();
        _passThrough = false;
        _host.Transparent = _options.ClickThrough;
        SetPointerOver(false);
        SetHovered(null, null);
        _surface.Visible = false;
        _host.Hide();
        if (!_options.FadeWhenIdle)
        {
            _housekeeping.Stop();
        }
    }

    void IEdgeTuckOwner.LeaveHandle(bool toFront)
    {
        if (!_shown || _closed)
        {
            return;
        }

        if (_inHandle)
        {
            _inHandle = false;
            if (_hasCenter)
            {
                PlaceAt(_center);
            }

            // The last frame is from before the board went into its handle.
            _surface.Visible = true;
            _surface.Render(_clock());
            _host.Show();
            _surface.Paused = WindowEffects.IsCloaked(_host.Handle);
            _housekeeping.Start();
        }

        if (toFront)
        {
            User32.SetWindowPos(_host.Handle, _host.Topmost ? HWND.TOPMOST : HWND.TOP, 0, 0, 0, 0, SWP.NOMOVE | SWP.NOSIZE | SWP.NOACTIVATE);
        }
    }

    void IEdgeTuckOwner.OnHandleDpiChanged() => OnDpiChanged();

    void IEdgeTuckOwner.AnnounceExpanded() => _automation.Announce(_automation.Name);

    /// <summary>
    /// Window motion on the shared frame clock (no WPF render loop): the drag-follow and the snap at 60 fps, the idle fade at
    /// 30 fps; registered only while it runs.
    /// </summary>
    private sealed class FrameClient(OrbClock clock, FrameClass rate, bool preferred, Action<double> render) : IOrbFrameClient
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
                    clock.Register(this);
                }
                else
                {
                    clock.Unregister(this);
                }
            }
        }

        public bool IsActive => _active;

        public bool IsPreferred => preferred;

        public FrameClass Demand => _active ? rate : FrameClass.None;

        public double? NextWake => null;

        public FrameClass Cap => rate;

        public void Render(double now) => render(now);
    }
}
