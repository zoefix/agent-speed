using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AgentSpeed.Interop;
using AgentSpeed.Presentation.Layout;

namespace AgentSpeed.Taskbar;

/// <param name="TaskbarRect">The visible taskbar (<see cref="TaskbarBand"/>), which the widget spans; the shell's window may be thicker.</param>
/// <param name="Occupied">Windows of other programs shown on the taskbar (for example TrafficMonitor), which the widget avoids.</param>
/// <param name="Monitor">The monitor the taskbar is docked on; empty when it cannot be read.</param>
internal readonly record struct TaskbarGeometry(nint Taskbar, nint Tray, RECT TaskbarRect, RECT TrayRect, uint Dpi, bool Vertical,
    ImmutableArray<RECT> Occupied = default, RECT Monitor = default)
{
    public double Scale => Dpi / 96.0;

    /// <summary>The visible taskbar's height, or its width when vertical (DIPs).</summary>
    public double Thickness => (Vertical ? TaskbarRect.Width : TaskbarRect.Height) / Scale;
}

/// <summary>Finds the primary taskbar and its notification area. Physical pixels throughout.</summary>
internal static class TaskbarLocator
{
    public const string TaskbarClass = "Shell_TrayWnd";
    public const string TrayClass = "TrayNotifyWnd";
    private const string RebarClass = "ReBarWindow32";
    private const string TaskButtonsClass = "MSTaskSwWClass";

    public static TaskbarGeometry? Find()
    {
        var taskbar = User32.FindWindow(TaskbarClass, null);
        if (taskbar == 0 || !User32.IsWindow(taskbar) || !User32.GetWindowRect(taskbar, out var bar) || bar.IsEmpty)
        {
            return null;
        }

        var tray = default(RECT);
        var trayWindow = User32.FindWindowEx(taskbar, 0, TrayClass, null);
        if (trayWindow != 0 && User32.GetWindowRect(trayWindow, out var trayRect) && !trayRect.IsEmpty
            && trayRect.Left >= bar.Left - 1 && trayRect.Right <= bar.Right + 1)
        {
            tray = trayRect;
        }

        var dpi = User32.GetDpiForWindow(taskbar);
        if (dpi == 0)
        {
            dpi = 96;
        }

        var vertical = bar.Height > bar.Width;
        var monitor = MonitorOf(bar);
        var parts = new TaskbarParts(ToRect(bar), vertical, dpi / 96.0) { Tray = ToRect(tray) };
        if (WindowEffects.IsWindows11)
        {
            // Only Windows 11 makes the window thicker than the taskbar; Windows 10 keeps its result whatever these report.
            parts = parts with
            {
                Buttons = ToRect(TaskButtons(taskbar)),
                Monitor = monitor?.BoundsRect ?? default,
                Work = monitor?.WorkRect ?? default,
            };
        }

        var visible = ToPixels(TaskbarBand.Visible(parts, AutoHides));
        return new TaskbarGeometry(taskbar, trayWindow, visible, tray, dpi, vertical, Occupants(taskbar, visible), monitor?.Bounds ?? default);
    }

    /// <summary>The window that holds the task buttons; Windows 11 draws the buttons itself but still lays this window out over them.</summary>
    private static RECT TaskButtons(nint taskbar)
    {
        var rebar = User32.FindWindowEx(taskbar, 0, RebarClass, null);
        if (rebar != 0 && User32.GetWindowRect(rebar, out var rect) && !rect.IsEmpty)
        {
            return rect;
        }

        var buttons = User32.FindWindowEx(rebar != 0 ? rebar : taskbar, 0, TaskButtonsClass, null);
        return buttons != 0 && User32.GetWindowRect(buttons, out rect) ? rect : default;
    }

    private static bool AutoHides()
    {
        var data = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
        return (Shell32.SHAppBarMessage(ABM.GETSTATE, ref data) & ABS.AUTOHIDE) != 0;
    }

    /// <summary>
    /// The monitor the taskbar is docked on: the primary one while the window reaches onto it, because a taskbar slid out over
    /// an edge between two monitors lies mostly on the other one.
    /// </summary>
    private static MonitorInfo? MonitorOf(RECT taskbar) =>
        Monitors.FromPoint(new POINT(0, 0)) is { } primary && Overlap(primary.Bounds, taskbar) ? primary : Monitors.FromRect(taskbar);

    private static bool Overlap(RECT a, RECT b) => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    /// <summary>
    /// The rectangles of visible windows that other programs host anywhere inside the taskbar (DESIGN 3, Position on the
    /// taskbar): not the shell's own parts and not this app's (or another Agent Speed's) widget.
    /// </summary>
    private static unsafe ImmutableArray<RECT> Occupants(nint taskbar, RECT bar)
    {
        User32.GetWindowThreadProcessId(taskbar, out var shell);
        var search = new OccupantSearch(shell, (uint)Environment.ProcessId, bar);
        var handle = GCHandle.Alloc(search);
        try
        {
            User32.EnumChildWindows(taskbar, &OccupantProc, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return search.Found.ToImmutable();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OccupantProc(nint hwnd, nint data)
    {
        try
        {
            if (GCHandle.FromIntPtr(data).Target is OccupantSearch search)
            {
                search.Visit(hwnd);
            }
        }
        catch
        {
            // Never let an exception cross the native boundary.
        }

        return 1;
    }

    private sealed class OccupantSearch(uint shell, uint self, RECT bar)
    {
        public ImmutableArray<RECT>.Builder Found { get; } = ImmutableArray.CreateBuilder<RECT>();

        public void Visit(nint hwnd)
        {
            User32.GetWindowThreadProcessId(hwnd, out var process);
            if (process == 0 || process == shell || process == self || !User32.IsWindowVisible(hwnd)
                || !User32.GetWindowRect(hwnd, out var rect) || rect.IsEmpty || !Overlap(rect, bar)
                || User32.GetClassName(hwnd) == TaskbarHost.WidgetClassName)
            {
                return;
            }

            Found.Add(rect);
        }
    }

    /// <summary>Widget rectangle in screen coordinates, <paramref name="offset"/> physical pixels from the default spot.</summary>
    public static RECT? WidgetRect(TaskbarGeometry geometry, int length, double offset)
    {
        var (bar, tray, gap) = Layout(geometry);
        return PlacementMath.TaskbarWidget(bar, tray, length, gap, geometry.Vertical, offset, Occupied(geometry)) is { } rect
            ? ToPixels(rect)
            : null;
    }

    /// <summary>The offset (physical pixels) the widget takes on this taskbar for a requested one; null without room.</summary>
    public static double? WidgetOffset(TaskbarGeometry geometry, int length, double offset)
    {
        var (bar, tray, gap) = Layout(geometry);
        return PlacementMath.TaskbarWidgetOffset(bar, tray, length, gap, geometry.Vertical, offset, Occupied(geometry));
    }

    /// <summary>True when the taskbar is slid off-screen (auto-hide) on its monitor.</summary>
    public static bool IsAutoHidden(TaskbarGeometry geometry) =>
        TaskbarBand.IsSlidOut(ToRect(geometry.TaskbarRect), ToRect(geometry.Monitor), geometry.Vertical, geometry.Scale);

    /// <summary>A full-screen app (game, video, presentation) covers the taskbar's monitor.</summary>
    public static bool IsFullscreenActive(TaskbarGeometry geometry)
    {
        if (Shell32.SHQueryUserNotificationState(out var state) == 0
            && state is QUNS.RUNNING_D3D_FULL_SCREEN or QUNS.PRESENTATION_MODE)
        {
            return true;
        }

        var foreground = User32.GetForegroundWindow();
        if (foreground == 0 || foreground == geometry.Taskbar || foreground == User32.GetShellWindow()
            || foreground == User32.GetDesktopWindow())
        {
            return false;
        }

        var className = User32.GetClassName(foreground);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            return false;
        }

        if (!User32.GetWindowRect(foreground, out var window))
        {
            return false;
        }

        var m = geometry.Monitor;
        return !m.IsEmpty && window.Left <= m.Left && window.Top <= m.Top && window.Right >= m.Right && window.Bottom >= m.Bottom;
    }

    private static RectD ToRect(RECT r) => new(r.Left, r.Top, r.Width, r.Height);

    private static RECT ToPixels(RectD r) => new((int)r.X, (int)r.Y, (int)r.Right, (int)r.Bottom);

    private static RectD[] Occupied(TaskbarGeometry geometry) =>
        geometry.Occupied.IsDefaultOrEmpty ? [] : [.. geometry.Occupied.Select(ToRect)];

    private static (RectD Bar, RectD Tray, double Gap) Layout(TaskbarGeometry geometry) => (
        ToRect(geometry.TaskbarRect),
        geometry.TrayRect.IsEmpty ? EstimatedTray(geometry) : ToRect(geometry.TrayRect),
        Math.Round(TaskbarPosition.Gap * geometry.Scale));

    /// <summary>Without a notification area window, leave room for a typical clock and tray icons.</summary>
    private static RectD EstimatedTray(TaskbarGeometry geometry)
    {
        var b = geometry.TaskbarRect;
        if (geometry.Vertical)
        {
            var h = Math.Round(180 * geometry.Scale);
            return new RectD(b.Left, b.Bottom - h, b.Width, h);
        }

        var w = Math.Round(220 * geometry.Scale);
        return new RectD(b.Right - w, b.Top, w, b.Height);
    }
}
