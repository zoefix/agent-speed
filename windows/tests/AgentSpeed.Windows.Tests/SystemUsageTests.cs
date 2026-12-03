using AgentSpeed.Services;
using AgentSpeed.Taskbar;
using AgentSpeed.Presentation.Settings;

namespace AgentSpeed.Windows.Tests;

public class SystemUsageTests
{
    [Fact]
    public async Task WindowsCountersReturnWholeMachineReadings()
    {
        Assert.Equal(@"\Processor Information(_Total)\% Processor Time", SystemUsageReader.CpuCounterPath);
        using var reader = new SystemUsageReader();
        await Task.Delay(1100);
        var snapshot = reader.Read();
        Assert.NotNull(snapshot.CpuPercent);
        Assert.InRange(snapshot.CpuPercent.Value, 0, 100);
        Assert.NotNull(snapshot.MemoryPercent);
        Assert.InRange(snapshot.MemoryPercent.Value, 0u, 100u);
        Assert.True(snapshot.TotalMemoryBytes > 0);
        Assert.True(snapshot.AvailableMemoryBytes <= snapshot.TotalMemoryBytes);
    }

    [Theory]
    [InlineData(0u, 13.9, 14)]
    [InlineData(0u, 99.5, 100)]
    [InlineData(1u, 120.0, 100)]
    [InlineData(0u, -1.0, 0)]
    [InlineData(0xC0000BBAu, 50.0, null)]
    [InlineData(0u, double.NaN, null)]
    [InlineData(0u, double.PositiveInfinity, null)]
    public void ValidCpuReadingsRoundToWholePercentAndInvalidReadingsAreUnavailable(uint status, double value, int? expected)
        => Assert.Equal(expected, SystemUsageReader.CpuPercent(status, value));

    [Fact]
    public void PercentagesDoNotResizeTaskbarAndGlyphOnlyHidesTheBlock()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var renderer = new TaskbarRenderer();
                foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
                {
                    foreach (var vertical in new[] { false, true })
                    {
                        var off = TaskbarState.Initial;
                        var on = off with { SystemUsage = new("0%", "0%", "内存") };
                        var full = on with { SystemUsage = new("100%", "100%", "内存") };
                        Assert.True(renderer.MeasureLength(on, scale, vertical) > renderer.MeasureLength(off, scale, vertical));
                        Assert.Equal(renderer.MeasureLength(on, scale, vertical), renderer.MeasureLength(full, scale, vertical));
                        Assert.False(on.LayoutDiffers(full));
                        Assert.True(on.LayoutDiffers(off));
                        Assert.Equal(renderer.MeasureLength(on with { Mode = BarDisplayMode.GlyphOnly }, scale, vertical),
                            renderer.MeasureLength(off with { Mode = BarDisplayMode.GlyphOnly }, scale, vertical));
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
