using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentSpeed.App;
using AgentSpeed.Presentation.Character;
using AgentSpeed.Presentation.Characters;

namespace AgentSpeed.Share;

/// <summary>
/// A still of a character for a card (SHARE 4): the idle rig at rest (CHARACTERS 3, every parameter at its default),
/// composed at the rig's full canvas resolution and cropped to the figure. Each part copies its atlas pixels, clipped to
/// its triangles, at the one offset that maps its UVs to its rest vertices; a rig that does not keep that layout, or is
/// missing, gives the pack's preview instead.
/// </summary>
internal static class ShareCharacterStill
{
    private const long MaxRigBytes = 64L << 20;
    private const int MaxCanvas = 4096;
    private const int MaxAtlas = 8192;
    private static readonly Dictionary<string, BitmapSource> Cache = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>
    /// The still of an installed pack, composed once per pack version; frozen, so any thread can use it. Composing takes a
    /// few hundred milliseconds: the window runs it off the UI thread (<see cref="ComposeAsync"/>).
    /// </summary>
    public static BitmapSource? Image(InstalledCharacter character)
    {
        ArgumentNullException.ThrowIfNull(character);
        var key = $"{character.Id}#{character.Manifest.PackVersion}#{character.Folder}";
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        BitmapSource? image = null;
        try
        {
            image = Compose(character);
            if (image is null && Inside(character.PreviewPath, Path.GetFullPath(character.Folder)) is { } previewPath
                && Load(previewPath) is { } preview)
            {
                image = CropToContent(preview);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
            or InvalidOperationException or System.Text.Json.JsonException or CharacterRigException or FileFormatException
            or System.Runtime.InteropServices.COMException)
        {
            AppLog.Warn($"Share card: no still for character {character.Id}.", ex);
        }

        if (image is not null)
        {
            lock (Gate)
            {
                Cache[key] = image;
            }
        }

        return image;
    }

    /// <summary>
    /// Composes the still, the figure at its export pixels and its shadow on a background STA thread (WPF renders there
    /// too); nulls when the pack has no usable art.
    /// </summary>
    public static Task<(BitmapSource Image, BitmapSource Figure, BitmapSource? Shadow)?> ComposeAsync(InstalledCharacter character)
    {
        var done = new TaskCompletionSource<(BitmapSource, BitmapSource, BitmapSource?)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                if (Image(character) is { } image)
                {
                    var figure = Card.ShareFigureImage.Scale(image);
                    done.SetResult((image, figure, Card.ShareFigureShadow.Create(figure)));
                }
                else
                {
                    done.SetResult(null);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Warn($"Share card: composing character {character.Id} failed.", ex);
                done.SetResult(null);
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        })
        {
            IsBackground = true,
            Name = "Share character still",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static BitmapSource? Compose(InstalledCharacter character)
    {
        var folder = Path.GetFullPath(character.PoseFolder("idle"));
        var root = Path.GetFullPath(character.Folder);
        var rigPath = Inside(Path.Combine(folder, "rig.json"), root);
        if (rigPath is null || !File.Exists(rigPath) || new FileInfo(rigPath).Length > MaxRigBytes)
        {
            return null;
        }

        var rig = new CharacterRig(RigDocument.Decode(File.ReadAllBytes(rigPath)));
        var atlasPath = Inside(Path.Combine(folder, rig.AtlasFile.Replace('/', Path.DirectorySeparatorChar)), root);
        if (atlasPath is null || Load(atlasPath) is not { } atlas)
        {
            return null;
        }

        return Compose(rig, atlas) is { } composed ? CropToContent(composed) : null;
    }

    /// <summary>The rest pose drawn part by part, or null when a visible part does not sit on the atlas by a plain offset.</summary>
    public static BitmapSource? Compose(CharacterRig rig, BitmapSource atlas)
    {
        var width = (int)rig.CanvasWidth;
        var height = (int)rig.CanvasHeight;
        if (width <= 0 || height <= 0 || width > MaxCanvas || height > MaxCanvas)
        {
            return null;
        }

        var values = rig.Defaults();
        var world = Array.Empty<Affine2>();
        rig.WorldTransforms(values, ref world);
        var opacities = Array.Empty<double>();
        rig.Opacities(values, ref opacities);
        var skinned = Array.Empty<double>();
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Linear);
        using (var context = visual.RenderOpen())
        {
            for (var index = 0; index < rig.Parts.Length; index++)
            {
                if (opacities[index] < 0.002)
                {
                    continue;
                }

                var part = rig.Parts[index];
                rig.Skin(index, world, ref skinned);
                if (Offset(skinned, part.Uv) is not { } offset)
                {
                    return null;
                }

                var clip = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var outline = clip.Open())
                {
                    for (var t = 0; t + 2 < part.Triangles.Length; t += 3)
                    {
                        outline.BeginFigure(Vertex(skinned, part.Triangles[t]), true, true);
                        outline.LineTo(Vertex(skinned, part.Triangles[t + 1]), false, false);
                        outline.LineTo(Vertex(skinned, part.Triangles[t + 2]), false, false);
                    }
                }

                clip.Freeze();
                context.PushClip(clip);
                context.PushOpacity(Math.Min(opacities[index], 1));
                // Atlas pixel (u, v) lands on canvas (u + dx, v + dy).
                context.DrawImage(atlas, new Rect(offset.X, offset.Y, atlas.PixelWidth, atlas.PixelHeight));
                context.Pop();
                context.Pop();
            }
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    /// <summary>The single offset from atlas to canvas of a part at rest; null when its vertices do not keep the atlas layout.</summary>
    public static Vector? Offset(double[] vertices, double[] uv)
    {
        if (vertices.Length != uv.Length || vertices.Length < 2)
        {
            return null;
        }

        double dx = vertices[0] - uv[0], dy = vertices[1] - uv[1];
        for (var i = 0; i + 1 < vertices.Length; i += 2)
        {
            if (Math.Abs(vertices[i] - uv[i] - dx) > 0.75 || Math.Abs(vertices[i + 1] - uv[i + 1] - dy) > 0.75)
            {
                return null;
            }
        }

        return new Vector(dx, dy);
    }

    /// <summary>The image cut to its pixels with alpha above 8/255, so the card places the figure by its own bounds.</summary>
    public static BitmapSource? CropToContent(BitmapSource image)
    {
        BitmapSource source = image.Format == PixelFormats.Pbgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        int width = source.PixelWidth, height = source.PixelHeight;
        var pixels = new byte[width * height * 4];
        source.CopyPixels(pixels, width * 4, 0);
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                if (pixels[row + x * 4 + 3] > 8)
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            return null;
        }

        var cropped = new CroppedBitmap(source, new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        var result = new WriteableBitmap(cropped);
        result.Freeze();
        return result;
    }

    private static Point Vertex(double[] skinned, uint index) => new(skinned[2 * index], skinned[2 * index + 1]);

    private static BitmapSource? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var frame = decoder.Frames.FirstOrDefault();
        if (frame is null || frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || frame.PixelWidth > MaxAtlas || frame.PixelHeight > MaxAtlas)
        {
            return null;
        }

        var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        converted.Freeze();
        return converted;
    }

    /// <summary>The full path when it stays inside the pack folder (a pack never reaches outside itself).</summary>
    private static string? Inside(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
