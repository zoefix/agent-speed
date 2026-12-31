using AgentSpeed.Presentation.Orb.Gpu;

namespace AgentSpeed.Presentation.Tests.TestSupport;

/// <summary>
/// Measures allocations of a steady-state loop on the current thread. A per-frame allocation shows up in every round;
/// one-time runtime work (tiered JIT, static initializers) shows up in some rounds only, so the minimum must be zero.
/// </summary>
internal static class AllocationProbe
{
    public static (long Minimum, long Maximum) Measure(Action round, int rounds = 5)
    {
        var minimum = long.MaxValue;
        var maximum = 0L;
        for (var i = 0; i < rounds; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            round();
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            minimum = Math.Min(minimum, bytes);
            maximum = Math.Max(maximum, bytes);
        }

        return (minimum, maximum);
    }

    public static void AssertNone(Action round)
    {
        var (minimum, maximum) = Measure(round);
        Assert.True(minimum == 0, $"{minimum} bytes allocated in every round (max {maximum})");
        Assert.True(maximum < 16 * 1024, $"{maximum} bytes allocated in one round");
    }

    /// <summary>
    /// A round <paramref name="with"/> something allocates at most <paramref name="extra"/> bytes more than one
    /// <paramref name="without"/> it. The top compilation tier removes allocations that the lower ones make, and while
    /// other tests keep the compiler busy it can come seconds later: what stays above the limit until then fails.
    /// </summary>
    public static void AssertNoMoreThan(Action without, Action with, long extra)
    {
        var limit = Measure(without).Minimum + extra;
        var least = Measure(with).Minimum;
        for (var end = Environment.TickCount64 + 10_000; least > limit && Environment.TickCount64 < end;)
        {
            Thread.Sleep(50);
            least = Math.Min(least, Measure(with).Minimum);
        }

        Assert.True(least <= limit, $"{least} bytes a round, at most {limit} expected");
    }

    /// <summary>Rounds of <paramref name="count"/> frames of an orb, after a second to warm up.</summary>
    public static Action Frames(OrbGpuOrb orb, double time, int count)
    {
        Render(60);
        return () => Render(count);

        void Render(int frames)
        {
            for (var n = 0; n < frames; n++, time += 1 / 60.0)
            {
                orb.Render(time);
            }
        }
    }
}
