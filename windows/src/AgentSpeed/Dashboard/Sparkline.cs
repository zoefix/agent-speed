using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AgentSpeed.Theme;

namespace AgentSpeed.Dashboard;

/// <summary>
/// What the dashboard's minute charts share (DESIGN 10, Network; DESIGN 15, System usage): an area in the label color down
/// to a baseline under a 1 DIP line, and the hover crosshair with its pill above the chart.
/// </summary>
internal static class Sparkline
{
    private static readonly Typeface BubbleFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Medium,
        FontStretches.Normal);

    public static Color Alpha(Color color, double share) => Color.FromArgb((byte)(color.A * share), color.R, color.G, color.B);

    /// <summary>A frozen 1 DIP line pen with round joins.</summary>
    public static Pen LinePen(Color color)
    {
        var pen = new Pen(MediaColors.Frozen(color), 1) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    /// <summary>One unbroken run of at least two points: the area between them and <paramref name="baseline"/>, then their line.</summary>
    public static void Run(DrawingContext dc, ReadOnlySpan<Point> points, double baseline, Brush fill, Pen line)
    {
        var stroke = new StreamGeometry();
        var area = new StreamGeometry();
        using (var l = stroke.Open())
        using (var f = area.Open())
        {
            l.BeginFigure(points[0], false, false);
            f.BeginFigure(new Point(points[0].X, baseline), true, true);
            f.LineTo(points[0], false, true);
            for (var i = 1; i < points.Length; i++)
            {
                l.LineTo(points[i], true, true);
                f.LineTo(points[i], false, true);
            }

            f.LineTo(new Point(points[^1].X, baseline), false, false);
        }

        stroke.Freeze();
        area.Freeze();
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, line, stroke);
    }

    /// <summary>A 1 DIP crosshair at <paramref name="x"/> across the chart, on whole device pixels so it stays crisp.</summary>
    public static void CrosshairLine(DrawingContext dc, double x, double height, double ppd, Brush brush)
    {
        var pixels = Math.Max(1, Math.Round(ppd));
        var left = Math.Round(x * ppd - pixels / 2) / ppd;
        dc.DrawRectangle(brush, null, new Rect(left, 0, pixels / ppd, height));
    }

    /// <summary>
    /// The crosshair at <paramref name="x"/> across the chart and its pill with <paramref name="text"/> above the chart, kept inside
    /// the chart's width (the Network chart).
    /// </summary>
    public static void Crosshair(DrawingContext dc, double x, double width, double height, double ppd, string text, Brush foreground,
        Brush bubble, Brush border)
    {
        x = Math.Round(x * ppd) / ppd;
        dc.DrawLine(MediaColors.FrozenPen(foreground, 1), new Point(x, 0), new Point(x, height));
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, BubbleFace, 10, foreground, ppd);
        var bubbleWidth = label.WidthIncludingTrailingWhitespace + 14;
        var bubbleX = Math.Clamp(x - bubbleWidth / 2, 0, Math.Max(0, width - bubbleWidth));
        var rect = new Rect(bubbleX, -label.Height - 8, bubbleWidth, label.Height + 4);
        dc.DrawRoundedRectangle(bubble, MediaColors.FrozenPen(border, 1), rect, rect.Height / 2, rect.Height / 2);
        dc.DrawText(label, new Point(bubbleX + 7, rect.Y + 2));
    }
}
