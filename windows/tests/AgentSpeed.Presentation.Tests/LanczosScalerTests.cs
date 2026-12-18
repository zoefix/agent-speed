using AgentSpeed.Presentation.Render;

namespace AgentSpeed.Presentation.Tests;

public sealed class LanczosScalerTests
{
    [Fact]
    public void AFlatImageStaysFlat()
    {
        var source = Enumerable.Range(0, 40 * 30).SelectMany(_ => new byte[] { 60, 120, 180, 255 }).ToArray();
        var scaled = LanczosScaler.Scale(source, 40, 30, 13, 9);
        Assert.Equal(13 * 9 * 4, scaled.Length);
        Assert.All(scaled.Chunk(4), p => Assert.Equal(new byte[] { 60, 120, 180, 255 }, p));
    }

    [Fact]
    public void ColorNeverExceedsAlphaAfterRinging()
    {
        // A hard edge between opaque white and clear makes Lanczos overshoot; premultiplied channels stay within alpha.
        var source = new byte[16 * 16 * 4];
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                source.AsSpan((y * 16 + x) * 4, 4).Fill(255);
            }
        }

        var scaled = LanczosScaler.Scale(source, 16, 16, 5, 5);
        Assert.All(scaled.Chunk(4), p => Assert.True(p[0] <= p[3] && p[1] <= p[3] && p[2] <= p[3]));
        Assert.True(scaled[3] >= 250);
        Assert.True(scaled[4 * 4 + 3] <= 5);
    }
}
