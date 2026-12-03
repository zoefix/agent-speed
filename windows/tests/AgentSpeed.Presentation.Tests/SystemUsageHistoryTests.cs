using AgentSpeed.Presentation.SystemUsage;

namespace AgentSpeed.Presentation.Tests;

/// <summary>
/// The sampler's last minute (METRICS 12.1): the first read is the CPU baseline, a read more than 3 s late starts over, a failed
/// read is unknown for its second only, and the window keeps one older read as its left anchor.
/// </summary>
public class SystemUsageHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 14, 0, 0, TimeSpan.FromHours(8));
    private static readonly SystemMemory Half = new(8, 16, 50);

    private static SystemUsageSample Add(SystemUsageHistory history, long ms, int? cpu, SystemMemory? memory = null) =>
        history.Add(ms, Start.AddMilliseconds(ms), cpu, memory ?? Half);

    [Fact]
    public void TheFirstReadIsTheCpuBaselineAndMemoryShowsAtOnce()
    {
        var history = new SystemUsageHistory();
        var first = Add(history, 0, 40);
        Assert.Null(first.Cpu);
        Assert.Equal(50, first.MemoryPercent);
        Assert.Equal(14, Add(history, 1000, 14).Cpu);
        Assert.Equal(2, history.Samples.Count);
    }

    [Fact]
    public void AReadMoreThanThreeSecondsLateStartsOver()
    {
        var history = new SystemUsageHistory();
        Add(history, 0, null);
        Add(history, 1000, 20);
        Assert.Equal(30, Add(history, 4000, 30).Cpu);
        Assert.Equal(3, history.Samples.Count);

        var late = Add(history, 7001, 90);
        Assert.Null(late.Cpu);
        Assert.Single(history.Samples);
        Assert.Equal(25, Add(history, 8001, 25).Cpu);
    }

    [Fact]
    public void AFailedReadIsUnknownForItsSecondOnly()
    {
        var history = new SystemUsageHistory();
        Add(history, 0, null);
        Add(history, 1000, 12);
        var failed = history.Add(2000, Start.AddSeconds(2), null, null);
        Assert.Null(failed.Cpu);
        Assert.Null(failed.MemoryPercent);
        Assert.Equal(15, Add(history, 3000, 15).Cpu);
        Assert.Equal(4, history.Samples.Count);
    }

    [Fact]
    public void TheWindowKeepsTheLastMinuteAndOneOlderRead()
    {
        var history = new SystemUsageHistory();
        for (var second = 0; second <= 90; second++)
        {
            Add(history, second * 1000L, second);
        }

        Assert.Equal(61, history.Samples.Count);
        Assert.Equal(30_000, history.Samples[0].TimeMs);
        Assert.Equal(90_000, history.Latest!.Value.TimeMs);

        Add(history, 91_500, 91);
        Assert.Equal(31_000, history.Samples[0].TimeMs);
        Assert.True(91_500 - history.Samples[1].TimeMs < SystemUsageHistory.WindowMs);
    }

    [Fact]
    public void TheSummaryReadsTheKnownReadsOfTheLastMinute()
    {
        var history = new SystemUsageHistory();
        Assert.Equal(default, history.Summary(memory: false));
        Add(history, 0, null, new SystemMemory(1, 4, 25));
        Assert.Equal(new SystemUsageSummary(null, null), history.Summary(memory: false));
        Assert.Equal(new SystemUsageSummary(25, 25), history.Summary(memory: true));

        Add(history, 1000, 46);
        history.Add(2000, Start.AddSeconds(2), null, null);
        Add(history, 3000, 11);
        Add(history, 4000, 10);

        // (46 + 11 + 10) / 3 = 22.33; memory (25 + 50 + 50 + 50) / 4 = 43.75.
        Assert.Equal(new SystemUsageSummary(46, 22), history.Summary(memory: false));
        Assert.Equal(new SystemUsageSummary(50, 44), history.Summary(memory: true));
    }

    [Fact]
    public void ClearingDropsEverySampleAndTheNextReadIsABaseline()
    {
        var history = new SystemUsageHistory();
        Add(history, 0, null);
        Add(history, 1000, 33);
        history.Clear();
        Assert.Empty(history.Samples);
        Assert.Null(history.Latest);
        Assert.Null(Add(history, 2000, 40).Cpu);
    }

    [Fact]
    public void ExactlyThreeSecondsIsNotAGap()
    {
        var history = new SystemUsageHistory();
        Add(history, 0, null);
        Assert.Equal(5, Add(history, SystemUsageHistory.GapMs, 5).Cpu);
    }
}
