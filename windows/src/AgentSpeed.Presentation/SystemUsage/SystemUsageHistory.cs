namespace AgentSpeed.Presentation.SystemUsage;

/// <summary>One read of the sampler (METRICS 12.1).</summary>
/// <param name="TimeMs">A monotonic clock that keeps counting while the computer sleeps (milliseconds), for gaps and the charts.</param>
/// <param name="Clock">The wall-clock time of the read, for the charts' crosshair.</param>
/// <param name="Cpu">The CPU percent over the interval since the previous read; null: unknown.</param>
/// <param name="Memory">Physical memory in use; null: unknown.</param>
public readonly record struct SystemUsageSample(long TimeMs, DateTimeOffset Clock, int? Cpu, SystemMemory? Memory)
{
    public int? MemoryPercent => Memory?.Percent;
}

/// <summary>A window's highest and average percent (rounded half-up), null without a known sample.</summary>
public readonly record struct SystemUsageSummary(int? Peak, int? Average);

/// <summary>
/// The sampler's last minute (METRICS 12.1), in memory only. The first read, and a read more than 3 s after the previous
/// one (the computer slept, the process was suspended), start over: the history is dropped and that read is a new CPU
/// baseline, so its CPU is unknown. One read older than the window stays as the left anchor, so a chart's line reaches
/// its left edge.
/// </summary>
public sealed class SystemUsageHistory
{
    public const int WindowSeconds = 60;
    public const long WindowMs = WindowSeconds * 1000L;

    /// <summary>A read later than this after the previous one starts over.</summary>
    public const long GapMs = 3000;

    private readonly List<SystemUsageSample> _samples = new(WindowSeconds + 4);

    /// <summary>Oldest first; the first may be up to one read older than the window.</summary>
    public IReadOnlyList<SystemUsageSample> Samples => _samples;

    public SystemUsageSample? Latest => _samples.Count > 0 ? _samples[^1] : null;

    /// <summary>Adds a read and returns it as kept (a baseline's CPU dropped).</summary>
    public SystemUsageSample Add(long timeMs, DateTimeOffset clock, int? cpu, SystemMemory? memory)
    {
        if (_samples.Count == 0 || timeMs - _samples[^1].TimeMs > GapMs)
        {
            _samples.Clear();
            cpu = null;
        }

        var sample = new SystemUsageSample(timeMs, clock, cpu, memory);
        _samples.Add(sample);
        while (_samples.Count > 1 && timeMs - _samples[1].TimeMs >= WindowMs)
        {
            _samples.RemoveAt(0);
        }

        return sample;
    }

    /// <summary>The sampler stopped: a later start begins empty.</summary>
    public void Clear() => _samples.Clear();

    /// <summary>The CPU (or memory) window's peak and average over the known samples of the last 60 s.</summary>
    public SystemUsageSummary Summary(bool memory)
    {
        if (_samples.Count == 0)
        {
            return default;
        }

        var newest = _samples[^1].TimeMs;
        var peak = 0;
        var sum = 0L;
        var count = 0;
        foreach (var sample in _samples)
        {
            if (newest - sample.TimeMs > WindowMs || (memory ? sample.MemoryPercent : sample.Cpu) is not { } value)
            {
                continue;
            }

            peak = Math.Max(peak, value);
            sum += value;
            count++;
        }

        return count == 0
            ? default
            : new SystemUsageSummary(peak, (int)Math.Round((decimal)sum / count, MidpointRounding.AwayFromZero));
    }
}
