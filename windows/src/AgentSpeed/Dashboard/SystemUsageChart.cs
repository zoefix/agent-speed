using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using AgentSpeed.Presentation.SystemUsage;
using AgentSpeed.Theme;

namespace AgentSpeed.Dashboard;

/// <summary>
/// The last minute of CPU or memory (DESIGN 15, Dashboard): drawn as the Network sparkline — an area in the label color at
/// 16 % under a 1 DIP line at 55 % — above a hairline at 0 (label color 8 %; high contrast: line 75 %, hairline 25 %), on a
/// fixed 0–100 % scale so a busy minute looks busy and the two columns compare at a glance. Reads sit at their times with now
/// (the newest read) at the right edge, so a chart that has just started fills in from the right, its oldest 8 DIP fading in
/// from transparent; an unknown read breaks the line. Hover or drag sets <see cref="Hover"/>, shared by both charts: each draws
/// a 1 DIP crosshair on the read nearest that place. An image named by its peak and average.
/// </summary>
internal sealed class SystemUsageChart : FrameworkElement
{
    private const double FillShare = 0.16;
    private const double LineShare = 0.55;
    private const double ZeroShare = 0.08;
    private const double ContrastLineShare = 0.75;
    private const double ContrastZeroShare = 0.25;
    private const double CrosshairShare = 0.35;

    /// <summary>The oldest reads' fade, always drawn, so the leading edge stays the same as the oldest second drops off.</summary>
    private const double FadeWidth = 8;

    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<SystemUsagePoint>), typeof(SystemUsageChart),
        new FrameworkPropertyMetadata(Array.Empty<SystemUsagePoint>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary), typeof(string), typeof(SystemUsageChart), new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(SystemUsageChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The pointer's place across the charts (0 at the left edge, 1 at now); null while neither is hovered.</summary>
    public static readonly DependencyProperty HoverProperty = DependencyProperty.Register(
        nameof(Hover), typeof(double?), typeof(SystemUsageChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private Point[] _run = new Point[SystemUsageHistory.WindowSeconds + 4];

    public SystemUsageChart()
    {
        Cursor = Cursors.Cross;
        Focusable = false;
    }

    /// <summary>The last minute, oldest first.</summary>
    public IReadOnlyList<SystemUsagePoint> Points
    {
        get => (IReadOnlyList<SystemUsagePoint>)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    /// <summary><c>system.a11y.cpuChart</c> / <c>system.a11y.memoryChart</c>.</summary>
    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    /// <summary>The label color; the area, line and hairline take their shares of it.</summary>
    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public double? Hover
    {
        get => (double?)GetValue(HoverProperty);
        set => SetValue(HoverProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ChartPeer(this);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Track(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        Track(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        if (!IsMouseOver)
        {
            Hover = null;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!IsMouseCaptured)
        {
            Hover = null;
        }
    }

    /// <summary>Hover or drag: the pointer's place across the chart, kept inside it while a drag leaves it.</summary>
    private void Track(MouseEventArgs e)
    {
        if (ActualWidth > 0)
        {
            Hover = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 4 || height <= 4)
        {
            return;
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var color = (Foreground as SolidColorBrush)?.Color ?? Colors.Gray;
        var contrast = SystemParameters.HighContrast;

        // The hairline fills the bottom device pixel row; 100 % keeps the 1 DIP line inside the top.
        var zero = (Math.Round(height * ppd) - 0.5) / ppd;
        var top = 0.5;
        dc.DrawLine(MediaColors.FrozenPen(MediaColors.Frozen(Sparkline.Alpha(color, contrast ? ContrastZeroShare : ZeroShare)), 1 / ppd),
            new Point(0, zero), new Point(width, zero));
        var points = Points;
        if (points.Count == 0)
        {
            return;
        }

        if (_run.Length < points.Count)
        {
            _run = new Point[points.Count];
        }

        var fill = MediaColors.Frozen(Sparkline.Alpha(color, FillShare));
        var line = Sparkline.LinePen(Sparkline.Alpha(color, contrast ? ContrastLineShare : LineShare));
        var newest = points[^1].TimeMs;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        // A run shorter than the fade fades over its own length, so the newest read always shows.
        var edge = LeadingEdge(points, newest, width) ?? 0;
        var fade = Math.Min(FadeWidth, width - edge);
        var fading = fade >= 1;
        if (fading)
        {
            var mask = new LinearGradientBrush(Colors.Transparent, Colors.Black, new Point(edge, 0), new Point(edge + fade, 0))
            {
                MappingMode = BrushMappingMode.Absolute,
            };
            mask.Freeze();
            dc.PushOpacityMask(mask);
        }

        var count = 0;
        foreach (var point in points)
        {
            if (point.Percent is { } percent)
            {
                _run[count++] = new Point(X(point.TimeMs, newest, width), zero - Math.Clamp(percent, 0, 100) / 100.0 * (zero - top));
                continue;
            }

            DrawRun(dc, count, zero, fill, line);
            count = 0;
        }

        DrawRun(dc, count, zero, fill, line);
        if (fading)
        {
            dc.Pop();
        }

        dc.Pop();
        if (Hover is { } place && SystemUsageHover.At(points, place) is { } hovered)
        {
            Sparkline.CrosshairLine(dc, hovered.Fraction * width, height, ppd,
                MediaColors.Frozen(contrast ? color : Sparkline.Alpha(color, CrosshairShare)));
        }
    }

    /// <summary>Where the oldest known read stands; null without one.</summary>
    private static double? LeadingEdge(IReadOnlyList<SystemUsagePoint> points, long newest, double width)
    {
        foreach (var point in points)
        {
            if (point.Percent is not null)
            {
                return X(point.TimeMs, newest, width);
            }
        }

        return null;
    }

    /// <summary>A run of known reads; a lone read between unknown ones is a dot in the line's color.</summary>
    private void DrawRun(DrawingContext dc, int count, double zero, Brush fill, Pen line)
    {
        if (count >= 2)
        {
            Sparkline.Run(dc, _run.AsSpan(0, count), zero, fill, line);
        }
        else if (count == 1)
        {
            dc.DrawEllipse(line.Brush, null, _run[0], 1, 1);
        }
    }

    private static double X(long timeMs, long newestMs, double width) => SystemUsageHover.Place(timeMs, newestMs) * width;

    private sealed class ChartPeer(SystemUsageChart owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetNameCore() => ((SystemUsageChart)Owner).Summary;
    }
}
