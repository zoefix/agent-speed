using System.Windows;
using System.Windows.Media;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Theme;

namespace AgentSpeed.Share.Card;

/// <summary>
/// The card's night backdrop and glass panel (SHARE 6): deep ink, the character's color glowing behind her, a faint 270°
/// LED sweep (the orb's dial) and fine grain, which also keeps the gradients from banding once a chat app recompresses the
/// image.
/// </summary>
internal static class ShareCardBackdrop
{
    public static readonly Point FigureCenter = new(400, 300);

    private static readonly Rect Card = new(0, 0, ShareCardLayout.Width, ShareCardLayout.Height);
    private static Drawing? _grain;
    private static Drawing? _panel;

    public static void Draw(DrawingContext context, Rgba accent, Rgba tint, bool hasCharacter)
    {
        var ink = new LinearGradientBrush(Color.FromRgb(14, 15, 23), Color.FromRgb(6, 7, 11), 90);
        ink.Freeze();
        context.DrawRectangle(ink, null, Card);
        Glow(context, tint, 0.2, 520, new Point(30, 10));
        Glow(context, accent, hasCharacter ? 0.5 : 0.36, 640, FigureCenter);
        Glow(context, accent, 0.32, 300, new Point(400, 600), squash: 0.16);
        Dial(context, accent, new Point(FigureCenter.X + 10, 262), 150);
        context.DrawDrawing(_grain ??= Grain());
        context.DrawDrawing(_panel ??= Panel());
    }

    /// <summary>A radial glow, its alpha falling to 0 at the rim (half-way at 35 %).</summary>
    private static void Glow(DrawingContext context, Rgba color, double opacity, double diameter, Point center, double squash = 1)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(color.ToColor(opacity), 0),
            new(color.ToColor(opacity * 0.35), 0.5),
            new(color.ToColor(0), 1),
        });
        brush.Freeze();
        context.DrawEllipse(brush, null, center, diameter / 2, diameter / 2 * squash);
    }

    /// <summary>36 ticks on a 270° sweep, lit from faint to bright in the accent, like the orb's LED gauge at speed.</summary>
    private static void Dial(DrawingContext context, Rgba accent, Point center, double radius)
    {
        const int count = 36;
        var unlit = MediaColors.FrozenPen(MediaColors.Frozen(Color.FromArgb(Byte(0.06), 255, 255, 255)), 3.2, PenLineCap.Round);
        for (var i = 0; i < count; i++)
        {
            var progress = i / (double)(count - 1);
            var angle = (135 + 270 * progress) * Math.PI / 180;
            var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
            var pen = progress < 0.8
                ? MediaColors.FrozenPen(MediaColors.Frozen(accent.ToColor(0.08 + 0.42 * progress)), 3.2, PenLineCap.Round)
                : unlit;
            context.DrawLine(pen, new Point(center.X + cos * (radius - 13), center.Y + sin * (radius - 13)),
                new Point(center.X + cos * radius, center.Y + sin * radius));
        }

        var ring = MediaColors.FrozenPen(MediaColors.Frozen(Color.FromArgb(Byte(0.035), 255, 255, 255)), 1);
        context.DrawEllipse(null, ring, center, radius - 24, radius - 24);
    }

    /// <summary>Film grain from the reference's fixed seed and generator, so every export of a card is identical.</summary>
    private static Drawing Grain()
    {
        var state = 0x9E3779B97F4A7C15UL;
        double Next()
        {
            state = unchecked(state * 6364136223846793005UL + 1442695040888963407UL);
            return (state >> 11) / (double)(1UL << 53);
        }

        var buckets = new Dictionary<byte, StreamGeometry>();
        var contexts = new Dictionary<byte, StreamGeometryContext>();
        for (var i = 0; i < 5200; i++)
        {
            var x = Next() * ShareCardLayout.Width;
            var y = Next() * ShareCardLayout.Height;
            var alpha = Byte(0.018 + Next() * 0.035);
            if (!contexts.TryGetValue(alpha, out var dots))
            {
                var geometry = new StreamGeometry();
                buckets[alpha] = geometry;
                dots = geometry.Open();
                contexts[alpha] = dots;
            }

            // A 0.7 pt dot as a closed circle of two arcs.
            const double r = 0.35;
            dots.BeginFigure(new Point(x, y + r), true, true);
            dots.ArcTo(new Point(x + 2 * r, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            dots.ArcTo(new Point(x, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
        }

        var group = new DrawingGroup();
        foreach (var (alpha, geometry) in buckets)
        {
            contexts[alpha].Close();
            geometry.Freeze();
            group.Children.Add(new GeometryDrawing(MediaColors.Frozen(Color.FromArgb(alpha, 255, 255, 255)), null, geometry));
        }

        group.Freeze();
        return group;
    }

    /// <summary>The glass sheet the content sits on: inset 18, continuous radius 28, a diagonal sheen and edge light.</summary>
    private static Drawing Panel()
    {
        var inset = ShareCardLayout.Inset;
        var rect = new Rect(inset, inset, ShareCardLayout.Width - 2 * inset, ShareCardLayout.Height - 2 * inset);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Diagonal(rect, 0.05, 0.012, 0.03), null,
            ShareCardShapes.ContinuousRectangle(rect, ShareCardLayout.PanelRadius)));
        var edge = new Pen(Diagonal(rect, 0.2, 0.04, 0.1), 1);
        edge.Freeze();
        var border = rect;
        border.Inflate(-0.5, -0.5);
        group.Children.Add(new GeometryDrawing(null, edge, ShareCardShapes.ContinuousRectangle(border, ShareCardLayout.PanelRadius - 0.5)));
        group.Freeze();
        return group;
    }

    /// <summary>White from the top-left corner to the bottom-right one through three alphas (perpendicular stripes, as Core Graphics draws).</summary>
    private static LinearGradientBrush Diagonal(Rect rect, double start, double middle, double end)
    {
        var brush = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(Byte(start), 255, 255, 255), 0),
            new(Color.FromArgb(Byte(middle), 255, 255, 255), 0.5),
            new(Color.FromArgb(Byte(end), 255, 255, 255), 1),
        }, rect.TopLeft, rect.BottomRight)
        {
            MappingMode = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    private static byte Byte(double alpha) => (byte)Math.Clamp(Math.Round(alpha * 255), 0, 255);
}
