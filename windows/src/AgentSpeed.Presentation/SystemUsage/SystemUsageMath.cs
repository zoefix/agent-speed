namespace AgentSpeed.Presentation.SystemUsage;

/// <summary>Physical memory in use (METRICS 12.3): used and total bytes and the share in use as a whole percent.</summary>
public readonly record struct SystemMemory(ulong UsedBytes, ulong TotalBytes, int Percent);

/// <summary>
/// METRICS 12.2–12.3 on Windows: the CPU percent from PDH's <c>\Processor Information(_Total)\% Processor Time</c> and
/// memory from <c>GlobalMemoryStatusEx</c>, each rounded half-up to a whole percent; anything unusable is unknown (null),
/// never 0. Checked by the <c>windows</c> cases of <c>spec/fixtures/system-usage-cases.json</c>.
/// </summary>
public static class SystemUsageMath
{
    /// <summary>From this percent a number turns red (DESIGN 15).</summary>
    public const int CriticalPercent = 90;

    /// <summary><c>PDH_CSTATUS_VALID_DATA</c> and <c>PDH_CSTATUS_NEW_DATA</c>: the counter has a value.</summary>
    private const uint ValidData = 0;
    private const uint NewData = 1;

    /// <summary>The CPU percent of a formatted PDH value: clamped to 0–100 and rounded half-up; null unless its status is valid.</summary>
    public static int? Cpu(uint status, double value) =>
        status is ValidData or NewData && double.IsFinite(value)
            ? (int)Math.Round((decimal)Math.Clamp(value, 0, 100), MidpointRounding.AwayFromZero)
            : null;

    /// <summary>Memory from <c>ullTotalPhys</c> and <c>ullAvailPhys</c>; null for a total of 0 or more available than total.</summary>
    public static SystemMemory? Memory(ulong totalPhys, ulong availPhys) =>
        totalPhys == 0 || availPhys > totalPhys
            ? null
            : new SystemMemory(totalPhys - availPhys, totalPhys, Percent(totalPhys - availPhys, totalPhys));

    /// <summary>A number of 90 % or more reads red.</summary>
    public static bool Critical(int? percent) => percent >= CriticalPercent;

    /// <summary><paramref name="part"/> ÷ <paramref name="whole"/> × 100, rounded half-up; <paramref name="whole"/> must be above 0.</summary>
    private static int Percent(ulong part, ulong whole) =>
        (int)Math.Round((decimal)part * 100 / whole, MidpointRounding.AwayFromZero);
}
