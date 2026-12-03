using System.Runtime.InteropServices;
using AgentSpeed.App;
using AgentSpeed.Presentation.SystemUsage;

namespace AgentSpeed.Services;

/// <summary>
/// This computer's CPU load and physical memory (METRICS 12.2–12.3): PDH's <c>\Processor Information(_Total)\% Processor
/// Time</c>, added by its English name (counter names follow the display language), and <c>GlobalMemoryStatusEx</c>. The
/// first read is the CPU baseline; each later read gives the CPU percent over the interval since the previous one.
/// </summary>
internal sealed partial class SystemUsageReader : IDisposable
{
    // Busy time averaged over every logical processor; not % Processor Utility, which follows the clock and passes 100.
    internal const string CpuCounterPath = @"\Processor Information(_Total)\% Processor Time";

    private const uint PdhFmtDouble = 0x00000200;
    private const ushort AllProcessorGroups = 0xFFFF;

    private nint _query;
    private nint _cpu;

    public SystemUsageReader()
    {
        try
        {
            var status = PdhOpenQuery(null, 0, out _query);
            if (status == 0)
            {
                status = PdhAddEnglishCounter(_query, CpuCounterPath, 0, out _cpu);
            }

            if (status != 0)
            {
                AppLog.Warn($"The CPU counter is unavailable (PDH 0x{status:X8}); CPU reads as unknown.");
                Dispose();
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Warn("The CPU counter is unavailable; CPU reads as unknown.", ex);
            Dispose();
        }
    }

    /// <summary>The logical processors in every group (the dashboard's caption).</summary>
    public static int LogicalProcessors()
    {
        var count = GetActiveProcessorCount(AllProcessorGroups);
        return count > 0 ? (int)count : Environment.ProcessorCount;
    }

    /// <summary>One read; a part that fails is unknown (null) and the next read tries again.</summary>
    public (int? Cpu, SystemMemory? Memory) Read()
    {
        int? cpu = null;
        if (_query != 0 && PdhCollectQueryData(_query) == 0 && PdhGetFormattedCounterValue(_cpu, PdhFmtDouble, out _, out var value) == 0)
        {
            cpu = SystemUsageMath.Cpu(value.Status, value.Value);
        }

        return (cpu, ReadMemory());
    }

    /// <summary>Physical memory now; null when it cannot be read.</summary>
    public static SystemMemory? ReadMemory()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? SystemUsageMath.Memory(memory.Total, memory.Available) : null;
    }

    public void Dispose()
    {
        if (_query != 0)
        {
            PdhCloseQuery(_query);
            _query = 0;
            _cpu = 0;
        }
    }

    /// <summary><c>PDH_FMT_COUNTERVALUE</c>: the status, then the value's union at offset 8.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong Total;
        public ulong Available;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQuery(string? dataSource, nuint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounter(nint query, string path, nuint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out CounterValue value);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus memory);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetActiveProcessorCount(ushort groupNumber);
}
