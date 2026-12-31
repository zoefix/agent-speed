namespace AgentSpeed.Presentation.Layout;

/// <summary>What the shell reports about its taskbar, in screen pixels; a rectangle that cannot be read stays empty.</summary>
/// <param name="Window">The taskbar window.</param>
/// <param name="Vertical">The taskbar is docked to the left or right edge of the screen.</param>
/// <param name="Scale">Pixels per DIP at the taskbar's DPI.</param>
public readonly record struct TaskbarParts(RectD Window, bool Vertical, double Scale)
{
    /// <summary>The window that holds the task buttons.</summary>
    public RectD Buttons { get; init; }

    /// <summary>The notification area.</summary>
    public RectD Tray { get; init; }

    /// <summary>The monitor the taskbar is docked on.</summary>
    public RectD Monitor { get; init; }

    /// <summary>That monitor's work area.</summary>
    public RectD Work { get; init; }
}

/// <summary>
/// The part of the shell's taskbar window the user sees (DESIGN 3, Position on the taskbar, <i>Visible taskbar</i>). Some
/// Windows 11 builds make the window thicker, with a transparent strip on the side away from the screen edge.
/// </summary>
public static class TaskbarBand
{
    /// <summary>The thinnest taskbar (DIPs) the task buttons or the reserved strip can stand for.</summary>
    public const double MinThickness = 24;

    /// <summary>With less than this (DIPs) on its monitor the taskbar is slid out.</summary>
    public const double SlidOutBelow = 8;

    /// <summary>Edges this close (pixels) are the same edge.</summary>
    private const double Tolerance = 1;

    /// <summary>
    /// The visible taskbar, over the window's whole length: up to the task buttons' inner side, else the strip the taskbar
    /// reserves, else a shorter notification area's height, else the whole window.
    /// </summary>
    /// <param name="autoHides">Whether the taskbar hides itself; asked only when the reserved strip would decide.</param>
    public static RectD Visible(TaskbarParts parts, Func<bool> autoHides)
    {
        ArgumentNullException.ThrowIfNull(autoHides);
        if (DockedEdge(parts) is { } edge)
        {
            if (TrimTo(parts.Buttons, parts, edge) is { } buttons)
            {
                return buttons;
            }

            if (TrimTo(ReservedStrip(parts, edge), parts, edge) is { } reserved && !autoHides())
            {
                return reserved;
            }
        }

        var window = parts.Window;
        var tray = parts.Tray;
        return !parts.Vertical && !tray.IsEmpty && IsInside(tray, window) && tray.Height < window.Height
            ? window with { Y = tray.Y, Height = tray.Height }
            : window;
    }

    /// <summary>An auto-hiding taskbar is slid out: next to nothing of the visible taskbar is on its monitor.</summary>
    public static bool IsSlidOut(RectD visible, RectD monitor, bool vertical, double scale)
    {
        if (monitor.IsEmpty)
        {
            return false;
        }

        var shown = vertical
            ? Math.Min(visible.Right, monitor.Right) - Math.Max(visible.X, monitor.X)
            : Math.Min(visible.Bottom, monitor.Bottom) - Math.Max(visible.Y, monitor.Y);
        return shown < SlidOutBelow * scale;
    }

    /// <summary>
    /// The window from the inner side of <paramref name="part"/> to the docked edge; null when the part cannot be the
    /// visible taskbar: outside the window, away from that edge, too thin, or as thick as the window.
    /// </summary>
    private static RectD? TrimTo(RectD part, TaskbarParts parts, TaskbarEdge edge)
    {
        var window = parts.Window;
        if (part.IsEmpty || !IsInside(part, window))
        {
            return null;
        }

        var band = edge switch
        {
            TaskbarEdge.Left => RectD.FromEdges(window.X, window.Y, part.Right, window.Bottom),
            TaskbarEdge.Top => RectD.FromEdges(window.X, window.Y, window.Right, part.Bottom),
            TaskbarEdge.Right => RectD.FromEdges(part.X, window.Y, window.Right, window.Bottom),
            _ => RectD.FromEdges(window.X, part.Y, window.Right, window.Bottom),
        };
        var thickness = Thickness(band, parts.Vertical);
        var reachesEdge = thickness - Thickness(part, parts.Vertical) <= Tolerance;
        var isThinner = Thickness(window, parts.Vertical) - thickness > Tolerance;
        return reachesEdge && isThinner && thickness >= MinThickness * parts.Scale ? band : null;
    }

    /// <summary>What the work area leaves free at the docked edge, along the taskbar; empty when that is nothing.</summary>
    private static RectD ReservedStrip(TaskbarParts parts, TaskbarEdge edge)
    {
        var (window, monitor, work) = (parts.Window, parts.Monitor, parts.Work);
        return edge switch
        {
            TaskbarEdge.Left => RectD.FromEdges(monitor.X, window.Y, work.X, window.Bottom),
            TaskbarEdge.Top => RectD.FromEdges(window.X, monitor.Y, window.Right, work.Y),
            TaskbarEdge.Right => RectD.FromEdges(work.Right, window.Y, monitor.Right, window.Bottom),
            _ => RectD.FromEdges(window.X, work.Bottom, window.Right, monitor.Bottom),
        };
    }

    /// <summary>The monitor's edge nearest to the window's side there, also while the taskbar is slid out past it.</summary>
    private static TaskbarEdge? DockedEdge(TaskbarParts parts)
    {
        var (window, monitor) = (parts.Window, parts.Monitor);
        if (window.IsEmpty || monitor.IsEmpty)
        {
            return null;
        }

        if (parts.Vertical)
        {
            return Math.Abs(window.X - monitor.X) <= Math.Abs(window.Right - monitor.Right) ? TaskbarEdge.Left : TaskbarEdge.Right;
        }

        return Math.Abs(window.Y - monitor.Y) < Math.Abs(window.Bottom - monitor.Bottom) ? TaskbarEdge.Top : TaskbarEdge.Bottom;
    }

    private static bool IsInside(RectD part, RectD window) =>
        part.X >= window.X - Tolerance && part.Y >= window.Y - Tolerance
        && part.Right <= window.Right + Tolerance && part.Bottom <= window.Bottom + Tolerance;

    private static double Thickness(RectD rect, bool vertical) => vertical ? rect.Width : rect.Height;
}
