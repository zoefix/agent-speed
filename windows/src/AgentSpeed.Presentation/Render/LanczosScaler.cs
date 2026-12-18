namespace AgentSpeed.Presentation.Render;

/// <summary>
/// Separable Lanczos-3 resampling of premultiplied 32-bit pixels (BGRA or RGBA alike), for downscaling art to the exact
/// pixels it is shown at: sharper than a box or Fant filter, the way Core Graphics' high-quality interpolation draws it.
/// </summary>
public static class LanczosScaler
{
    private const int Lobes = 3;

    public static byte[] Scale(byte[] source, int width, int height, int targetWidth, int targetHeight)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (width <= 0 || height <= 0 || targetWidth <= 0 || targetHeight <= 0 || source.Length < width * height * 4)
        {
            throw new ArgumentException("Invalid image size.");
        }

        var horizontal = Weights(width, targetWidth);
        var vertical = Weights(height, targetHeight);
        var middle = new float[targetWidth * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            for (var x = 0; x < targetWidth; x++)
            {
                var (start, weights) = horizontal[x];
                float c0 = 0, c1 = 0, c2 = 0, c3 = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var i = row + (start + k) * 4;
                    var w = weights[k];
                    c0 += source[i] * w;
                    c1 += source[i + 1] * w;
                    c2 += source[i + 2] * w;
                    c3 += source[i + 3] * w;
                }

                var o = (y * targetWidth + x) * 4;
                middle[o] = c0;
                middle[o + 1] = c1;
                middle[o + 2] = c2;
                middle[o + 3] = c3;
            }
        }

        var result = new byte[targetWidth * targetHeight * 4];
        for (var y = 0; y < targetHeight; y++)
        {
            var (start, weights) = vertical[y];
            for (var x = 0; x < targetWidth; x++)
            {
                float c0 = 0, c1 = 0, c2 = 0, c3 = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var i = ((start + k) * targetWidth + x) * 4;
                    var w = weights[k];
                    c0 += middle[i] * w;
                    c1 += middle[i + 1] * w;
                    c2 += middle[i + 2] * w;
                    c3 += middle[i + 3] * w;
                }

                // Premultiplied: no color channel may exceed alpha after the filter's ringing.
                var alpha = Clamp(c3);
                var o = (y * targetWidth + x) * 4;
                result[o] = Math.Min(Clamp(c0), alpha);
                result[o + 1] = Math.Min(Clamp(c1), alpha);
                result[o + 2] = Math.Min(Clamp(c2), alpha);
                result[o + 3] = alpha;
            }
        }

        return result;
    }

    /// <summary>For each target sample, the first source index and the normalized filter weights from there.</summary>
    private static (int Start, float[] Weights)[] Weights(int source, int target)
    {
        var scale = (double)source / target;
        var support = Lobes * Math.Max(1, scale);
        var filterScale = Math.Max(1, scale);
        var result = new (int, float[])[target];
        for (var i = 0; i < target; i++)
        {
            var center = (i + 0.5) * scale - 0.5;
            var start = Math.Max(0, (int)Math.Floor(center - support + 1));
            var end = Math.Min(source - 1, (int)Math.Ceiling(center + support - 1));
            var weights = new float[end - start + 1];
            double sum = 0;
            for (var j = start; j <= end; j++)
            {
                var w = Kernel((j - center) / filterScale);
                weights[j - start] = (float)w;
                sum += w;
            }

            if (sum != 0)
            {
                for (var k = 0; k < weights.Length; k++)
                {
                    weights[k] = (float)(weights[k] / sum);
                }
            }

            result[i] = (start, weights);
        }

        return result;
    }

    private static double Kernel(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-9)
        {
            return 1;
        }

        if (x >= Lobes)
        {
            return 0;
        }

        var px = Math.PI * x;
        return Lobes * Math.Sin(px) * Math.Sin(px / Lobes) / (px * px);
    }

    private static byte Clamp(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);
}
