using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;
using AgentSpeed.Core.Traffic;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Orb;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.SystemUsage;
using AgentSpeed.Services;
using AgentSpeed.Taskbar;

namespace AgentSpeed.Windows.Tests;

/// <summary>
/// System usage on Windows (DESIGN 15, METRICS 12): the counters read this computer, the sampler runs only on demand and drops
/// its history when it stops, and the taskbar block keeps one width whatever it reads, right after the network block.
/// </summary>
public class SystemUsageTests
{
    private static readonly StringTable Table = Localizer.LoadEmbeddedTable();
    private static readonly Localizer ZhHant = new(Table, LanguageCodes.ZhHant);
    private static readonly AppSettings On = AppSettings.Default with { BarSystemUsage = true };

    private static BarSystemBlock Block(int? cpu, int? memory, Localizer? loc = null) =>
        BarSystemBlock.From(On, new SystemUsageSample(0, DateTimeOffset.Now, cpu, memory is { } m ? new SystemMemory((ulong)m, 100, m) : null),
            loc ?? ZhHant)!;

    [Fact]
    public async Task TheCountersReadThisComputer()
    {
        Assert.Equal(@"\Processor Information(_Total)\% Processor Time", SystemUsageReader.CpuCounterPath);
        Assert.InRange(SystemUsageReader.LogicalProcessors(), 1, 4096);
        using var reader = new SystemUsageReader();
        var baseline = reader.Read();
        Assert.NotNull(baseline.Memory);
        await Task.Delay(1100);
        var (cpu, memory) = reader.Read();
        Assert.NotNull(cpu);
        Assert.InRange(cpu.Value, 0, 100);
        Assert.NotNull(memory);
        Assert.InRange(memory.Value.Percent, 0, 100);
        Assert.True(memory.Value.TotalBytes > 0);
        Assert.True(memory.Value.UsedBytes <= memory.Value.TotalBytes);
    }

    /// <summary>METRICS 12.1: nothing is read without demand; a start reads at once and each second; a stop drops the history.</summary>
    [Fact]
    public void TheSamplerRunsOnlyOnDemandAndStopsClean()
    {
        var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            using var service = new SystemUsageService(dispatcher!);
            var changes = 0;
            dispatcher!.Invoke(() => service.Changed += (_, _) => changes++);
            Thread.Sleep(300);
            Assert.Equal(0, dispatcher.Invoke(() => changes));

            dispatcher.Invoke(() => service.SetDemand(true));
            Thread.Sleep(2600);
            var (count, first, latest, running) = dispatcher.Invoke(() =>
                (service.History.Samples.Count, service.History.Samples[0], service.History.Latest!.Value, service.IsRunning));
            Assert.True(running);
            Assert.InRange(count, 2, 4);
            Assert.Null(first.Cpu);
            Assert.NotNull(first.Memory);
            Assert.NotNull(latest.Cpu);

            dispatcher.Invoke(() => service.SetDemand(false));
            var stopped = dispatcher.Invoke(() => (service.History.Samples.Count, service.IsRunning, changes));
            Assert.Equal((0, false), (stopped.Count, stopped.IsRunning));
            Thread.Sleep(1500);
            Assert.Equal(stopped.changes, dispatcher.Invoke(() => changes));
            Assert.Empty(dispatcher.Invoke(() => service.History.Samples));
        }
        finally
        {
            dispatcher!.InvokeShutdown();
            thread.Join();
        }
    }

    [Fact]
    public void TheBlockNeverResizesTheWidgetAndGlyphOnlyHidesIt()
    {
        OnStaThread(() =>
        {
            var renderer = new TaskbarRenderer();
            foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
            {
                foreach (var vertical in new[] { false, true })
                {
                    var off = TaskbarState.Initial with { Enabled = true, Value = 532 };
                    var on = off with { SystemUsage = Block(14, 52) };
                    var length = renderer.MeasureLength(on, scale, vertical);
                    Assert.True(length > renderer.MeasureLength(off, scale, vertical));
                    foreach (var other in new[] { Block(0, 0), Block(100, 100), Block(null, null), Block(93, 7), Block(null, 100) })
                    {
                        Assert.Equal(length, renderer.MeasureLength(on with { SystemUsage = other }, scale, vertical));
                        Assert.False(on.LayoutDiffers(on with { SystemUsage = other }));
                    }

                    Assert.True(on.LayoutDiffers(off));
                    Assert.True(on.LayoutDiffers(on with { SystemUsage = Block(14, 52, new Localizer(Table, LanguageCodes.En)) }));
                    Assert.Equal(renderer.MeasureLength(on with { Mode = BarDisplayMode.GlyphOnly }, scale, vertical),
                        renderer.MeasureLength(off with { Mode = BarDisplayMode.GlyphOnly }, scale, vertical));
                }
            }

            return 0;
        });
    }

    /// <summary>
    /// DESIGN 15, Place: the value, network, system usage, then 性能 — so adding the 性能 block leaves every pixel of the widget
    /// up to the system usage block's end as it was.
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void TheBlockSitsRightAfterTheNetworkBlock(double scale)
    {
        OnStaThread(() =>
        {
            var renderer = new TaskbarRenderer();
            var traffic = new BarTrafficBlock(new TrafficFormat.Parts("1.28", "MB/s"), new TrafficFormat.Parts("64.0", "KB/s"), false, null);
            var withSystem = TaskbarState.Initial with { Enabled = true, Value = 532, Traffic = traffic, SystemUsage = Block(93, 52) };
            var withIntelligence = withSystem with { Intelligence = BarIntelligenceBlock.Of(Core.Intelligence.IntelligenceSums.Zero, ZhHant) };
            var (width, before) = Render(renderer, withSystem, scale);
            var (wider, after) = Render(renderer, withIntelligence, scale);
            var height = before.Length / (width * 4);

            // Each widget hugs its content, which may start one device pixel in (rounding), so the two may sit a pixel apart.
            bool Same(int shift)
            {
                for (var y = 0; y < height; y++)
                {
                    for (var x = 2; x < width - 2; x++)
                    {
                        if (!before.AsSpan((y * width + x) * 4, 4).SequenceEqual(after.AsSpan((y * wider + x + shift) * 4, 4)))
                        {
                            return false;
                        }
                    }
                }

                return true;
            }

            Assert.True(wider > width);
            Assert.True(Same(0) || Same(1) || Same(-1));
            return 0;
        });
    }

    /// <summary>Glyphs and widths are cached: measuring the block again allocates nothing.</summary>
    [Fact]
    public void MeasuringTheBlockAgainAllocatesNothing()
    {
        var allocated = OnStaThread(() =>
        {
            var text = new TaskbarSystemUsageText();
            var block = Block(14, 52);
            var primary = Colors.White;
            var secondary = Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF);
            var width = text.Width(block, 1.5, primary, secondary, highContrast: false, dark: true);
            var same = true;
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                same &= text.Width(block, 1.5, primary, secondary, highContrast: false, dark: true) == width;
            }

            return (GC.GetAllocatedBytesForCurrentThread() - before, same);
        });
        Assert.True(allocated.same);
        Assert.Equal(0, allocated.Item1);
    }

    private static (int Width, byte[] Pixels) Render(TaskbarRenderer renderer, TaskbarState state, double scale)
    {
        var width = renderer.MeasureLength(state, scale, vertical: false);
        var height = (int)Math.Ceiling(48 * scale);
        var pixels = new byte[width * height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var scene = new BarScene();
            scene.SetTarget(state.Value, state.Tier);
            scene.Snap();
            renderer.Render(state, scene, width, height, scale, vertical: false, hovered: false, pressed: false, handle.AddrOfPinnedObject(), pixels.Length);
        }
        finally
        {
            handle.Free();
        }

        return (width, pixels);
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
