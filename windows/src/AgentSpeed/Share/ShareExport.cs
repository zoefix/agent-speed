using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentSpeed.App;
using AgentSpeed.Presentation.Share;

namespace AgentSpeed.Share;

/// <summary>Turns a card into a PNG and hands it on (SHARE 7): the clipboard, a file, or the system share UI.</summary>
internal static class ShareExport
{
    public const double Scale = 2;

    /// <summary>The card at 2× (1080 × 1350), opaque.</summary>
    public static BitmapSource Render(Drawing card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var visual = new DrawingVisual();
        TextOptions.SetTextFormattingMode(visual, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, ShareCardLayout.Width, ShareCardLayout.Height));
            context.DrawDrawing(card);
        }

        var width = (int)(ShareCardLayout.Width * Scale);
        var height = (int)(ShareCardLayout.Height * Scale);
        var target = new RenderTargetBitmap(width, height, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        target.Render(visual);
        var opaque = new FormatConvertedBitmap(target, PixelFormats.Bgr24, null, 0);
        var frozen = new WriteableBitmap(opaque);
        frozen.Freeze();
        return frozen;
    }

    public static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>The PNG as a "PNG" stream (chat apps and browsers paste that) plus a device-independent bitmap (Paint, Office).</summary>
    public static bool Copy(BitmapSource image)
    {
        try
        {
            var data = new DataObject();
            data.SetImage(image);
            data.SetData("PNG", new MemoryStream(Png(image)), false);
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            AppLog.Warn("Copying the share card failed.", ex);
            return false;
        }
    }

    /// <summary>Asks where to save and writes the PNG there; false when the user cancels or it cannot be written.</summary>
    public static bool Save(BitmapSource image, string suggestedName, Window? owner, out Exception? failure)
    {
        failure = null;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = suggestedName,
            DefaultExt = ".png",
            Filter = "PNG (*.png)|*.png",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return false;
        }

        try
        {
            var path = dialog.FileName;
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                path += ".png";
            }

            var temporary = path + ".tmp-" + Environment.ProcessId;
            File.WriteAllBytes(temporary, Png(image));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            AppLog.Warn("Saving the share card failed.", ex);
            failure = ex;
            return false;
        }
    }

    /// <summary>
    /// Writes the PNG for the share UI into a new folder of the app's own temporary folder (folders older than an hour are
    /// removed), under the card's safe name; null when it cannot.
    /// </summary>
    public static string? WriteForSharing(BitmapSource image, string fileName)
    {
        try
        {
            // A fresh folder per share: a target may still be reading the last one's file.
            var root = Path.Combine(Path.GetTempPath(), "AgentSpeedShare");
            if (Directory.Exists(root))
            {
                foreach (var old in Directory.EnumerateDirectories(root))
                {
                    if (Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-1))
                    {
                        Directory.Delete(old, recursive: true);
                    }
                }
            }

            var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, Path.GetFileName(ShareFiles.SafeFileName(Path.GetFileNameWithoutExtension(fileName))) + ".png");
            if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            File.WriteAllBytes(path, Png(image));
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Preparing the share card for sharing failed.", ex);
            return null;
        }
    }
}
