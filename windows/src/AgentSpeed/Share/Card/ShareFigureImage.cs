using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentSpeed.Presentation.Render;
using AgentSpeed.Presentation.Share;

namespace AgentSpeed.Share.Card;

/// <summary>
/// The figure at the exact pixels the 2× export shows it at, resampled once with Lanczos-3 so it stays as crisp as the
/// reference's high-quality interpolation, placed on whole export pixels with its feet on the floor.
/// </summary>
internal static class ShareFigureImage
{
    public const double PixelsPerPoint = 2;

    /// <summary>Where the figure goes, snapped to the export's pixel grid.</summary>
    public static Rect Box(int imageWidth, int imageHeight)
    {
        var box = ShareCardLayout.Figure(imageWidth, imageHeight);
        var (width, height) = Pixels(box.Width, box.Height);
        var x = Math.Round(box.X * PixelsPerPoint) / PixelsPerPoint;
        return new Rect(x, ShareCardLayout.FigureFloor - height / PixelsPerPoint, width / PixelsPerPoint, height / PixelsPerPoint);
    }

    public static BitmapSource Scale(BitmapSource still)
    {
        var box = ShareCardLayout.Figure(still.PixelWidth, still.PixelHeight);
        var (width, height) = Pixels(box.Width, box.Height);
        BitmapSource source = still.Format == PixelFormats.Pbgra32 ? still : new FormatConvertedBitmap(still, PixelFormats.Pbgra32, null, 0);
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        var scaled = LanczosScaler.Scale(pixels, source.PixelWidth, source.PixelHeight, width, height);
        var result = BitmapSource.Create(width, height, 96 * PixelsPerPoint, 96 * PixelsPerPoint, PixelFormats.Pbgra32, null, scaled, width * 4);
        result.Freeze();
        return result;
    }

    private static (int Width, int Height) Pixels(double width, double height) =>
        (Math.Max(1, (int)Math.Round(width * PixelsPerPoint)), Math.Max(1, (int)Math.Round(height * PixelsPerPoint)));
}
