using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using AgentSpeed.Core.Traffic;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Orb;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Taskbar;

namespace AgentSpeed.Windows.Tests;

/// <summary>
/// DESIGN 3, Size: the content is measured and drawn at the size's scale and stays centred in the visible taskbar, the hover
/// plate keeps the taskbar's measures, and a vertical taskbar's limit follows neither the digits nor the scale.
/// </summary>
public class TaskbarContentSizeTests
{
    private static readonly TaskbarState Value = TaskbarState.Initial with
    {
        Enabled = true,
        Value = 888,
        Tier = SpeedTier.Cruise,
        Mode = BarDisplayMode.ValueOnly,
        ShowUnit = false,
    };

    private static readonly TaskbarState WithNetwork = Value with
    {
        Mode = BarDisplayMode.GlyphAndValue,
        ShowUnit = true,
        Traffic = new BarTrafficBlock(new TrafficFormat.Parts("1.28", "MB/s"), new TrafficFormat.Parts("64.0", "KB/s"), false, null),
    };

    private sealed record Drawing(int Width, int Height, byte[] Pixels)
    {
        public int Alpha(int x, int y) => Pixels[(y * Width + x) * 4 + 3];

        /// <summary>The rows that hold drawn text: the first one and the one after the last.</summary>
        public (int Top, int Bottom) InkRows()
        {
            var rows = Enumerable.Range(0, Height).Where(y => Enumerable.Range(0, Width).Any(x => Alpha(x, y) > 64)).ToList();
            return (rows[0], rows[^1] + 1);
        }

        /// <summary>The columns that hold drawn text, likewise.</summary>
        public (int Left, int Right) InkColumns()
        {
            var columns = Enumerable.Range(0, Width).Where(x => Enumerable.Range(0, Height).Any(y => Alpha(x, y) > 64)).ToList();
            return (columns[0], columns[^1] + 1);
        }
    }

    /// <summary>The widget as the host draws it on a taskbar <paramref name="thickness"/> DIPs thick.</summary>
    private static Drawing Draw(TaskbarState state, double dpiScale, bool hovered = false, bool vertical = false, double thickness = 48)
    {
        var renderer = new TaskbarRenderer();
        var factor = TaskbarSizes.Factor(state.Size, thickness, renderer.Extent(state, vertical));
        var length = renderer.MeasureLength(state, dpiScale * factor, vertical);
        var across = (int)Math.Round(thickness * dpiScale);
        var (width, height) = vertical ? (across, length) : (length, across);
        var pixels = new byte[width * height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var scene = new BarScene();
            scene.SetTarget(state.Value, state.Tier);
            scene.Snap();
            renderer.Render(state, scene, width, height, dpiScale * factor, vertical, hovered, pressed: false,
                handle.AddrOfPinnedObject(), pixels.Length, factor);
        }
        finally
        {
            handle.Free();
        }

        return new Drawing(width, height, pixels);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void EverySizeStaysCentredInTheTaskbar(double dpiScale)
    {
        OnStaThread(() =>
        {
            foreach (var size in Enum.GetValues<TaskbarSize>())
            {
                var drawing = Draw(Value with { Size = size }, dpiScale);
                var (top, bottom) = drawing.InkRows();
                Assert.InRange((top + bottom) / 2.0 - drawing.Height / 2.0, -1.5, 1.5);
            }

            return 0;
        });
    }

    [Fact]
    public void TheTextGrowsWithTheSize()
    {
        var (compact, standard, large) = OnStaThread(() =>
        {
            int Height(TaskbarSize size)
            {
                var (top, bottom) = Draw(Value with { Size = size }, 2).InkRows();
                return bottom - top;
            }

            return (Height(TaskbarSize.Compact), Height(TaskbarSize.Standard), Height(TaskbarSize.Large));
        });
        Assert.True(compact < standard && standard < large, $"{compact}, {standard}, {large}");
        Assert.InRange(large, standard * 1.2 - 2, standard * 1.2 + 2);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void TheWidgetsLengthFollowsTheSize(double dpiScale)
    {
        OnStaThread(() =>
        {
            foreach (var state in new[] { Value, WithNetwork })
            {
                var standard = Draw(state, dpiScale).Width;
                foreach (var size in new[] { TaskbarSize.Compact, TaskbarSize.Large })
                {
                    var factor = TaskbarSizes.Factor(size);
                    Assert.InRange(Draw(state with { Size = size }, dpiScale).Width, (standard - 1) * factor - 1, standard * factor + 2);
                }
            }

            return 0;
        });
    }

    /// <summary>The plate matches the taskbar's own: 40 DIP high and centred at every size.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TheHoverPlateKeepsItsHeight(double dpiScale)
    {
        OnStaThread(() =>
        {
            foreach (var size in Enum.GetValues<TaskbarSize>())
            {
                var drawing = Draw(Value with { Size = size }, dpiScale, hovered: true);
                var column = (int)(7 * dpiScale);
                var rows = Enumerable.Range(0, drawing.Height).Where(y => drawing.Alpha(column, y) > 8).ToList();
                Assert.Equal((int)(4 * dpiScale), rows[0]);
                Assert.Equal((int)(40 * dpiScale), rows.Count);
            }

            return 0;
        });
    }

    [Fact]
    public void TheTallestPartIsATwoLineBlockOrTheValue()
    {
        OnStaThread(() =>
        {
            var renderer = new TaskbarRenderer();
            Assert.Equal(15, renderer.Extent(Value, vertical: false));
            Assert.Equal(22, renderer.Extent(WithNetwork, vertical: false));
            Assert.Equal(22, renderer.Extent(Value with { SkydiveRate = "1.3 cmd/s" }, vertical: false));
            Assert.Equal(14, renderer.Extent(WithNetwork with { Mode = BarDisplayMode.GlyphOnly }, vertical: false));
            Assert.Equal(14, renderer.Extent(WithNetwork with { Mode = BarDisplayMode.GlyphOnly }, vertical: true));
            return 0;
        });
    }

    [Fact]
    public void AVerticalTaskbarsLimitFollowsNeitherTheDigitsNorTheScale()
    {
        OnStaThread(() =>
        {
            var renderer = new TaskbarRenderer();
            var value = renderer.Extent(Value, vertical: true);
            Assert.Equal(value, renderer.Extent(Value with { Value = 3 }, vertical: true));
            Assert.Equal(value, renderer.Extent(Value with { Value = 12_800 }, vertical: true));

            var network = renderer.Extent(WithNetwork, vertical: true);
            Assert.True(network > value);
            foreach (var scale in new[] { 0.88, 1.32, 1.75, 2.1 })
            {
                renderer.MeasureLength(WithNetwork, scale, vertical: true);
                Assert.Equal(network, renderer.Extent(WithNetwork, vertical: true), 3);
            }

            return 0;
        });
    }

    /// <summary>The network block is the widest part: at every size it keeps its margin on a 62 DIP wide taskbar.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void AVerticalTaskbarKeepsTheContentInsideItsWidth(double dpiScale)
    {
        OnStaThread(() =>
        {
            foreach (var size in Enum.GetValues<TaskbarSize>())
            {
                var drawing = Draw(WithNetwork with { Size = size }, dpiScale, vertical: true, thickness: 62);
                var (left, right) = drawing.InkColumns();
                var margin = TaskbarSizes.Margin * dpiScale - 2;
                Assert.True(left >= margin && drawing.Width - right >= margin, $"{size}: {left} to {right} of {drawing.Width} px");
            }

            return 0;
        });
    }

    [Fact]
    public void AnotherSizeIsAnotherLayout()
    {
        Assert.True(Value.LayoutDiffers(Value with { Size = TaskbarSize.Large }));
        Assert.False(Value.LayoutDiffers(Value with { Value = 12 }));
    }

    [Fact]
    public void TheDeveloperCaptureTakesTheSize()
    {
        OnStaThread(() =>
        {
            BitmapSource Capture(TaskbarSize size) =>
                TaskbarCapture.Render(WithNetwork with { Size = size }, 888, SpeedTier.Cruise, HeatMath.DefaultRedline, scale: 1.5);
            var (compact, standard, large) = (Capture(TaskbarSize.Compact), Capture(TaskbarSize.Standard), Capture(TaskbarSize.Large));
            Assert.True(compact.PixelWidth < standard.PixelWidth && standard.PixelWidth < large.PixelWidth);
            Assert.All(new[] { compact, standard, large }, capture => Assert.Equal(72, capture.PixelHeight));
            return 0;
        });
    }

    private static T OnStaThread<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        return result;
    }
}
