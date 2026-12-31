using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Motion;

namespace AgentSpeed.Presentation.Tuck;

/// <summary>
/// Draws an edge handle (DESIGN 2, <i>Tuck into the edge</i>) into the premultiplied BGRA pixels of its window, one
/// <c>uint</c> per pixel: a pill flush with the edge whose inner corners alone are round, its rim and shadow, and the live
/// bar. The pill is kept, so a new reading blends only the pixels around the bar. The window covers the pointer's target, and
/// a layered window takes the pointer only where it has some alpha: its empty pixels keep the least there is.
/// </summary>
public sealed class EdgeHandleCanvas
{
    public const double BarLength = 28;
    public const double BarWidth = 3;
    private const double CornerRadius = 5;
    private const double StrokeWidth = 0.5;
    private const double GlowReach = 7;
    private const double ShadowDrop = 1;
    private const uint LeastAlpha = 0x01000000;

    private uint[] _pill = [];
    private (int Width, int Height, OrbEdge Edge, RectD Pill, double Scale, EdgeHandleLook Look)? _key;

    /// <param name="pixels">The window's pixels, row by row from the top.</param>
    /// <param name="growth">0 the handle at rest, 1 grown under the pointer.</param>
    /// <param name="opacity">Opacity of the whole handle.</param>
    public void Draw(Span<uint> pixels, int width, int height, in EdgeTuckPlace place, double growth, EdgeHandleLook look, in EdgeHandleBar bar,
        double opacity)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (width <= 0 || height <= 0 || pixels.Length < width * height)
        {
            throw new ArgumentException("The pixels do not cover the handle's window.", nameof(pixels));
        }

        var pill = place.Pill(growth);
        var key = (width, height, place.Edge, pill, place.Scale, look);
        if (_key != key)
        {
            _key = key;
            _pill = _pill.Length == width * height ? _pill : new uint[width * height];
            DrawPill(_pill, width, height, place, pill, look);
        }

        var target = pixels[..(width * height)];
        _pill.AsSpan().CopyTo(target);
        DrawBar(target, width, height, place, pill, look, bar);
        Finish(target, Easing.Clamp01(opacity));
    }

    private static void DrawPill(uint[] pixels, int width, int height, in EdgeTuckPlace place, RectD pill, EdgeHandleLook look)
    {
        var scale = place.Scale;
        var radius = CornerRadius * scale;
        var shape = PastEdge(pill, place.Edge, 2 * radius + 2);
        var hairline = Math.Max(1, Math.Floor(scale));
        var stroke = StrokeWidth * scale;

        // The shadow ends where the window does, at either depth.
        var depth = OrbEdges.IsVertical(place.Edge) ? pill.Width : pill.Height;
        var reach = Math.Max(1, (OrbEdges.IsVertical(place.Edge) ? width : height) - depth);
        for (var y = 0; y < height; y++)
        {
            var down = Easing.Clamp01((y + 0.5 - pill.Y) / pill.Height);
            var body = Rgba.Lerp(look.BodyTop, look.BodyBottom, down);
            var rim = look.Rim.MultiplyAlpha(1 - down);
            for (var x = 0; x < width; x++)
            {
                var distance = Distance(x + 0.5, y + 0.5, shape, radius);
                var inside = Coverage(distance);
                var shadow = Easing.Clamp01((reach - Distance(x + 0.5, y + 0.5 - ShadowDrop * scale, shape, radius)) / (2 * reach));
                var pixel = Over(0, look.Shadow, shadow * shadow * (3 - 2 * shadow) * (1 - inside));
                pixel = Over(pixel, look.Stroke, Line(distance - stroke / 2, stroke));
                pixel = Over(pixel, body, inside);
                var line = Line(distance + hairline / 2, hairline);
                pixel = Over(pixel, rim, line);
                pixels[y * width + x] = Over(pixel, look.Outline, line);
            }
        }
    }

    private static void DrawBar(Span<uint> pixels, int width, int height, in EdgeTuckPlace place, RectD pill, EdgeHandleLook look, in EdgeHandleBar bar)
    {
        var scale = place.Scale;
        var thickness = Math.Max(2, Math.Round(BarWidth * scale, MidpointRounding.AwayFromZero));
        var length = BarLength * scale;
        var track = Bar(place.Edge, pill, thickness, length);
        var fill = Bar(place.Edge, pill, thickness, Math.Max(thickness, length * Easing.Clamp01(bar.Heat)));
        var trackColor = Rgba.Lerp(look.IdleBar, look.Track, bar.Activity);
        var fillColor = look.Fill(bar.Heat);
        var glow = look.Glow * bar.Glow * bar.Activity;
        var reach = GlowReach * scale;
        var margin = glow > 0 ? reach : 1;
        var left = Math.Max(0, (int)Math.Floor(track.X - margin));
        var top = Math.Max(0, (int)Math.Floor(track.Y - margin));
        var right = Math.Min(width, (int)Math.Ceiling(track.Right + margin));
        var bottom = Math.Min(height, (int)Math.Ceiling(track.Bottom + margin));
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                ref var pixel = ref pixels[y * width + x];
                pixel = Over(pixel, trackColor, Coverage(Distance(x + 0.5, y + 0.5, track, thickness / 2)));
                if (bar.Activity <= 0)
                {
                    continue;
                }

                var distance = Distance(x + 0.5, y + 0.5, fill, thickness / 2);
                if (glow > 0)
                {
                    var near = Easing.Clamp01(1 - distance / reach);
                    pixel = Over(pixel, fillColor, glow * near * near);
                }

                pixel = Over(pixel, fillColor, bar.Activity * Coverage(distance));
            }
        }
    }

    /// <summary>The bar in the middle of the pill, on whole pixels across it while the pill is at rest or fully grown.</summary>
    private static RectD Bar(OrbEdge edge, RectD pill, double thickness, double length)
    {
        var vertical = OrbEdges.IsVertical(edge);
        var depth = vertical ? pill.Width : pill.Height;
        var inset = (depth - thickness) / 2;
        if (depth == Math.Floor(depth))
        {
            inset = Math.Floor(inset);
        }

        var center = pill.Center;
        return edge switch
        {
            OrbEdge.Left => new RectD(pill.X + inset, center.Y - length / 2, thickness, length),
            OrbEdge.Right => new RectD(pill.Right - inset - thickness, center.Y - length / 2, thickness, length),
            OrbEdge.Top => new RectD(center.X - length / 2, pill.Y + inset, length, thickness),
            _ => new RectD(center.X - length / 2, pill.Bottom - inset - thickness, length, thickness),
        };
    }

    /// <summary>The pill goes on past the edge, where its window ends, so its outer corners and lines never show.</summary>
    private static RectD PastEdge(RectD pill, OrbEdge edge, double by) => edge switch
    {
        OrbEdge.Left => pill with { X = pill.X - by, Width = pill.Width + by },
        OrbEdge.Right => pill with { Width = pill.Width + by },
        OrbEdge.Top => pill with { Y = pill.Y - by, Height = pill.Height + by },
        _ => pill with { Height = pill.Height + by },
    };

    /// <summary>Signed distance (pixels) from a point to a rounded rectangle: negative inside.</summary>
    private static double Distance(double x, double y, RectD rect, double radius)
    {
        var center = rect.Center;
        var dx = Math.Abs(x - center.X) - rect.Width / 2 + radius;
        var dy = Math.Abs(y - center.Y) - rect.Height / 2 + radius;
        var ox = Math.Max(dx, 0);
        var oy = Math.Max(dy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(dx, dy), 0) - radius;
    }

    private static double Coverage(double distance) => Easing.Clamp01(0.5 - distance);

    /// <summary>Coverage of a line of <paramref name="width"/> pixels around distance 0.</summary>
    private static double Line(double distance, double width) => Easing.Clamp01(0.5 + width / 2 - Math.Abs(distance));

    private static uint Over(uint below, Rgba color, double coverage)
    {
        var alpha = color.A * coverage;
        if (alpha <= 0)
        {
            return below;
        }

        var keep = 1 - alpha;
        uint Mix(double component, int shift) => (uint)Math.Clamp(component * alpha * 255 + ((below >> shift) & 0xFF) * keep + 0.5, 0, 255) << shift;
        return Mix(1, 24) | Mix(color.R, 16) | Mix(color.G, 8) | Mix(color.B, 0);
    }

    private static void Finish(Span<uint> pixels, double opacity)
    {
        var share = (uint)Math.Round(opacity * 256);
        foreach (ref var pixel in pixels)
        {
            var faded = share == 256
                ? pixel
                : (((pixel >> 8) & 0x00FF00FF) * share & 0xFF00FF00) | (((pixel & 0x00FF00FF) * share >> 8) & 0x00FF00FF);
            pixel = faded < LeastAlpha ? LeastAlpha : faded;
        }
    }
}
