using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AgentSpeed.Share.Card;

/// <summary>
/// The figure's drop shadow (SHARE 6: black α 0.45, radius 18, 10 pt down): its silhouette at the card's export resolution,
/// blurred once with three box passes (a Gaussian of σ 9 pt), so the preview and the PNG draw the same pixels.
/// </summary>
internal static class ShareFigureShadow
{
    private const double Sigma = 9;
    private const double OffsetY = 10;
    private const double Opacity = 0.45;
    private const double Pad = 3 * Sigma;
    private const double PixelsPerPoint = 2;

    /// <summary>Where the shadow bitmap goes on the card for a figure in <paramref name="figure"/>.</summary>
    public static Rect Bounds(Rect figure) =>
        new(figure.X - Pad, figure.Y - Pad + OffsetY, figure.Width + 2 * Pad, figure.Height + 2 * Pad);

    /// <param name="figure">The figure at its export pixels (<see cref="ShareFigureImage.Scale"/>).</param>
    public static BitmapSource? Create(BitmapSource figure)
    {
        BitmapSource scaled = figure.Format == PixelFormats.Pbgra32 ? figure : new FormatConvertedBitmap(figure, PixelFormats.Pbgra32, null, 0);
        var width = scaled.PixelWidth;
        var height = scaled.PixelHeight;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var source = new byte[width * height * 4];
        scaled.CopyPixels(source, width * 4, 0);

        var pad = (int)Math.Ceiling(Pad * PixelsPerPoint);
        var w = width + 2 * pad;
        var h = height + 2 * pad;
        var alpha = new float[w * h];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                alpha[(y + pad) * w + x + pad] = source[(y * width + x) * 4 + 3] / 255f;
            }
        }

        var scratch = new float[w * h];
        foreach (var size in BoxSizes(Sigma * PixelsPerPoint))
        {
            Box(alpha, scratch, w, h, (size - 1) / 2, horizontal: true);
            Box(scratch, alpha, w, h, (size - 1) / 2, horizontal: false);
        }

        var pixels = new byte[w * h * 4];
        for (var i = 0; i < alpha.Length; i++)
        {
            pixels[i * 4 + 3] = (byte)Math.Clamp(Math.Round(alpha[i] * Opacity * 255), 0, 255);
        }

        var result = BitmapSource.Create(w, h, 96 * PixelsPerPoint, 96 * PixelsPerPoint, PixelFormats.Pbgra32, null, pixels, w * 4);
        result.Freeze();
        return result;
    }

    /// <summary>Three box widths whose passes approximate a Gaussian of <paramref name="sigma"/> pixels.</summary>
    private static int[] BoxSizes(double sigma)
    {
        const int n = 3;
        var ideal = Math.Sqrt(12 * sigma * sigma / n + 1);
        var lower = (int)Math.Floor(ideal);
        if (lower % 2 == 0)
        {
            lower--;
        }

        var upper = lower + 2;
        var m = (int)Math.Round((12 * sigma * sigma - n * lower * lower - 4 * n * lower - 3 * n) / (-4.0 * lower - 4));
        return Enumerable.Range(0, n).Select(i => i < m ? lower : upper).ToArray();
    }

    /// <summary>A running-sum box blur of radius <paramref name="r"/> along rows or columns; outside the image is clear.</summary>
    private static void Box(float[] from, float[] to, int w, int h, int r, bool horizontal)
    {
        var lines = horizontal ? h : w;
        var length = horizontal ? w : h;
        var step = horizontal ? 1 : w;
        var scale = 1f / (2 * r + 1);
        for (var line = 0; line < lines; line++)
        {
            var start = horizontal ? line * w : line;
            var sum = 0f;
            for (var k = 0; k <= Math.Min(r, length - 1); k++)
            {
                sum += from[start + k * step];
            }

            for (var i = 0; i < length; i++)
            {
                to[start + i * step] = sum * scale;
                var add = i + r + 1;
                var remove = i - r;
                if (add < length)
                {
                    sum += from[start + add * step];
                }

                if (remove >= 0)
                {
                    sum -= from[start + remove * step];
                }
            }
        }
    }
}
