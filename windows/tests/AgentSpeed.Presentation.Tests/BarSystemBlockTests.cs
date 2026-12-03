using AgentSpeed.Core.Intelligence;
using AgentSpeed.Core.Traffic;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.SystemUsage;

namespace AgentSpeed.Presentation.Tests;

/// <summary>
/// The system usage block and section (DESIGN 15): when the block shows (and so when the sampler needs to run with the
/// dashboard closed), its texts, red from 90 %, <c>–</c> while unknown, its words right after the network words, and the
/// dashboard columns' texts and words.
/// </summary>
public class BarSystemBlockTests
{
    private static readonly StringTable Table = Localizer.LoadEmbeddedTable();
    private static readonly Localizer ZhHant = new(Table, LanguageCodes.ZhHant);
    private static readonly Localizer En = new(Table, LanguageCodes.En);
    private static readonly AppSettings On = AppSettings.Default with { BarSystemUsage = true };
    private static readonly DateTimeOffset Clock = new(2026, 12, 3, 14, 0, 0, TimeSpan.FromHours(8));

    private static SystemUsageSample Sample(int? cpu, int? memory) =>
        new(1000, Clock, cpu, memory is { } m ? new SystemMemory((ulong)m, 100, m) : null);

    [Fact]
    public void TheSwitchIsOffByDefault()
    {
        Assert.False(AppSettings.Default.BarSystemUsage);
        Assert.False(BarSystemBlock.Shown(AppSettings.Default));
        Assert.Null(BarSystemBlock.From(AppSettings.Default, Sample(14, 52), ZhHant));
    }

    [Fact]
    public void GlyphOnlyAndAHiddenWidgetHideTheBlock()
    {
        Assert.True(BarSystemBlock.Shown(On));
        Assert.True(BarSystemBlock.Shown(On with { BarMode = BarDisplayMode.ValueOnly }));
        Assert.False(BarSystemBlock.Shown(On with { BarMode = BarDisplayMode.GlyphOnly }));
        Assert.False(BarSystemBlock.Shown(On with { ShowOnTaskbar = false }));
        Assert.Null(BarSystemBlock.From(On with { BarMode = BarDisplayMode.GlyphOnly }, Sample(14, 52), ZhHant));
    }

    [Fact]
    public void TheBlockReadsCpuOverMemoryInTheLanguage()
    {
        var zh = BarSystemBlock.From(On, Sample(14, 52), ZhHant)!;
        Assert.Equal(("CPU", "記憶體", "14%", "52%"), (zh.CpuLabel, zh.MemoryLabel, zh.Cpu, zh.Memory));
        Assert.Equal("CPU 使用率 14%，記憶體使用率 52%", zh.Spoken);
        Assert.Equal(LanguageCodes.ZhHant, zh.LanguageCode);

        var en = BarSystemBlock.From(On, Sample(7, 100), En)!;
        Assert.Equal(("CPU", "RAM", "7%", "100%"), (en.CpuLabel, en.MemoryLabel, en.Cpu, en.Memory));
        Assert.Equal("CPU 7%, memory 100%", en.Spoken);
        Assert.Equal("内存", BarSystemBlock.From(On, Sample(1, 2), new Localizer(Table, LanguageCodes.ZhHans))!.MemoryLabel);
        Assert.Equal("メモリ", BarSystemBlock.From(On, Sample(1, 2), new Localizer(Table, LanguageCodes.Ja))!.MemoryLabel);
    }

    [Fact]
    public void UnknownReadsADashAndIsSpokenAsUnknown()
    {
        var before = BarSystemBlock.From(On, null, ZhHant)!;
        Assert.Equal(("–", "–"), (before.Cpu, before.Memory));
        Assert.True(before.CpuUnknown && before.MemoryUnknown);
        Assert.False(before.CpuCritical || before.MemoryCritical);
        Assert.Equal("CPU 使用率 未知，記憶體使用率 未知", before.Spoken);

        var baseline = BarSystemBlock.From(On, Sample(null, 52), En)!;
        Assert.Equal(("–", "52%"), (baseline.Cpu, baseline.Memory));
        Assert.Equal("CPU unknown, memory 52%", baseline.Spoken);
    }

    [Theory]
    [InlineData(89, false)]
    [InlineData(90, true)]
    [InlineData(100, true)]
    public void ANumberTurnsRedFromNinety(int percent, bool critical)
    {
        var block = BarSystemBlock.From(On, Sample(percent, percent), ZhHant)!;
        Assert.Equal(critical, block.CpuCritical);
        Assert.Equal(critical, block.MemoryCritical);
    }

    [Fact]
    public void ColorsFollowTheQuotaBlock()
    {
        Assert.Equal(BarQuotaInk.Secondary, BarSystemBlock.InkOf(number: false, unknown: false, critical: false, highContrast: false));
        Assert.Equal(BarQuotaInk.Number, BarSystemBlock.InkOf(number: true, unknown: false, critical: false, highContrast: false));
        Assert.Equal(BarQuotaInk.Critical, BarSystemBlock.InkOf(number: true, unknown: false, critical: true, highContrast: false));
        Assert.Equal(BarQuotaInk.Secondary, BarSystemBlock.InkOf(number: true, unknown: true, critical: false, highContrast: false));
        Assert.Equal(BarQuotaInk.Text, BarSystemBlock.InkOf(number: true, unknown: false, critical: true, highContrast: true));
        Assert.Equal(BarQuotaInk.GrayText, BarSystemBlock.InkOf(number: false, unknown: false, critical: false, highContrast: true));
        Assert.Equal(BarQuotaInk.GrayText, BarSystemBlock.InkOf(number: true, unknown: true, critical: false, highContrast: true));
    }

    [Fact]
    public void TheDrawKeyChangesWithEveryDrawnPart()
    {
        var block = BarSystemBlock.From(On, Sample(14, 52), ZhHant)!;
        Assert.NotEqual(block.DrawKey, BarSystemBlock.From(On, Sample(15, 52), ZhHant)!.DrawKey);
        Assert.NotEqual(block.DrawKey, BarSystemBlock.From(On, Sample(14, 53), ZhHant)!.DrawKey);
        Assert.NotEqual(block.DrawKey, BarSystemBlock.From(On, Sample(14, 52), En)!.DrawKey);
        Assert.Equal(block.DrawKey, BarSystemBlock.From(On, Sample(14, 52), ZhHant)!.DrawKey);
    }

    [Fact]
    public void ItsWordsComeRightAfterTheNetworkWords()
    {
        var traffic = new BarTrafficBlock(new TrafficFormat.Parts("1.28", "MB/s"), new TrafficFormat.Parts("64.0", "KB/s"), false, "下載每秒 1.28 MB");
        var system = BarSystemBlock.From(On, Sample(14, 52), ZhHant)!;
        var intelligence = BarIntelligenceBlock.Of(IntelligenceSums.Zero, ZhHant);
        Assert.Equal("v · 下載每秒 1.28 MB · CPU 使用率 14%，記憶體使用率 52% · 性能：尚無分數",
            BarReadouts.Append("v", " · ", traffic, intelligence, system: system));
        Assert.Equal("v，CPU 使用率 14%，記憶體使用率 52%", BarReadouts.Append("v", "，", null, null, system: system));
    }

    [Fact]
    public void TheDashboardColumnsReadThePercentsCaptionsAndWords()
    {
        var history = new SystemUsageHistory();
        var memory = new SystemMemory(17_824_114_278, 34_253_180_928, 52);
        history.Add(0, Clock, null, memory);
        history.Add(1000, Clock.AddSeconds(1), 46, memory);
        history.Add(2000, Clock.AddSeconds(2), 14, memory);

        var cpu = DashboardSystemUsage.Cpu(history, 16, ZhHant);
        Assert.Equal(("CPU", "14%", false, false), (cpu.Label, cpu.Text, cpu.Critical, cpu.Unknown));
        Assert.Equal("16 個邏輯處理器", cpu.Caption);
        Assert.Null(cpu.CaptionHint);
        Assert.Equal("CPU 使用率 14%，16 個邏輯處理器", cpu.Spoken);
        Assert.Equal("過去一分鐘的 CPU 使用率：最高 46%，平均 30%", cpu.ChartSummary);
        Assert.Equal([null, 46, 14], cpu.Points.Select(p => p.Percent));

        var ram = DashboardSystemUsage.Memory(history, ZhHant);
        Assert.Equal(("記憶體", "52%", false, false), (ram.Label, ram.Text, ram.Critical, ram.Unknown));
        Assert.Equal("16.6 / 31.9 GB", ram.Caption);
        Assert.Equal("已用／實體記憶體總量", ram.CaptionHint);
        Assert.Equal("記憶體使用率 52%，已用 16.6 GB，共 31.9 GB", ram.Spoken);
        Assert.Equal("過去一分鐘的記憶體使用率：最高 52%，平均 52%", ram.ChartSummary);
    }

    [Fact]
    public void TheHoverPicksTheNearestReadForBothColumns()
    {
        Assert.Null(SystemUsageHover.At([], 0.5));
        var points = new SystemUsagePoint[]
        {
            new(0, Clock, null),
            new(1000, Clock.AddSeconds(1), 46),
            new(2000, Clock.AddSeconds(2), 14),
        };

        // Two reads in a minute's chart: the newest at the right edge, the others 1/60 and 2/60 to its left.
        var newest = SystemUsageHover.At(points, 1)!.Value;
        Assert.Equal((14, 1.0), (newest.Point.Percent, newest.Fraction));
        var middle = SystemUsageHover.At(points, 1 - 1.2 / 60)!.Value;
        Assert.Equal(46, middle.Point.Percent);
        Assert.Equal(1 - 1.0 / 60, middle.Fraction, 9);
        var oldest = SystemUsageHover.At(points, 0)!.Value;
        Assert.Null(oldest.Point.Percent);
        Assert.Equal(Clock.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), SystemUsageHover.Time(oldest.Point));
    }

    [Fact]
    public void TheDashboardColumnsReadADashWhileUnknown()
    {
        var empty = new SystemUsageHistory();
        var cpu = DashboardSystemUsage.Cpu(empty, 8, En);
        Assert.Equal(("–", true, false), (cpu.Text, cpu.Unknown, cpu.Critical));
        Assert.Equal("CPU unknown", cpu.Spoken);
        Assert.Equal("CPU 未知", DashboardSystemUsage.Cpu(empty, 8, ZhHant).Spoken);
        Assert.Equal("記憶體 未知", DashboardSystemUsage.Memory(empty, ZhHant).Spoken);
        Assert.Equal("CPU usage over the last minute: peak unknown, average unknown", cpu.ChartSummary);
        Assert.Empty(cpu.Points);

        var ram = DashboardSystemUsage.Memory(empty, En);
        Assert.Equal(("–", "–", true), (ram.Text, ram.Caption, ram.Unknown));
        Assert.Equal("Memory unknown", ram.Spoken);

        var full = new SystemUsageHistory();
        full.Add(0, Clock, null, new SystemMemory(93, 100, 93));
        var busy = DashboardSystemUsage.Memory(full, En);
        Assert.True(busy.Critical);
        Assert.Equal("93%", busy.Text);
    }
}
