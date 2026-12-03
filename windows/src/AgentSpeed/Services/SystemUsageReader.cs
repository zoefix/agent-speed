using System.Runtime.InteropServices;
using AgentSpeed.App;

namespace AgentSpeed.Services;

internal sealed record SystemUsageSnapshot(int? CpuPercent = null, uint? MemoryPercent = null,
    ulong? TotalMemoryBytes = null, ulong? AvailableMemoryBytes = null)
{
    public string CpuText => CpuPercent is { } cpu ? $"{cpu}%" : "–";
    public string MemoryText => MemoryPercent is { } memory ? $"{memory}%" : "–";
    public string MemoryDetail => TotalMemoryBytes is { } total && AvailableMemoryBytes is { } available
        ? FormattableString.Invariant($"{(total - available) / 1073741824.0:F1} / {total / 1073741824.0:F1} GiB") : "–";
}

/// <summary>Whole-computer CPU busy time and physical memory.</summary>
internal sealed partial class SystemUsageReader : IDisposable
{
    // Average busy time across all logical processors, independent of CPU frequency.
    internal const string CpuCounterPath = @"\Processor Information(_Total)\% Processor Time";
    private nint _query;
    private nint _cpu;

    public SystemUsageReader()
    {
        var status = PdhOpenQuery(null, 0, out _query);
        if (status == 0)
        {
            status = PdhAddEnglishCounter(_query, CpuCounterPath, 0, out _cpu);
        }

        if (status != 0)
        {
            AppLog.Warn($"System CPU counter unavailable (PDH 0x{status:X8}).");
            Dispose();
        }
        else
        {
            // Rate counters require a baseline and a second sample one second later.
            PdhCollectQueryData(_query);
        }
    }

    public SystemUsageSnapshot Read()
    {
        int? cpu = null;
        if (_query != 0 && PdhCollectQueryData(_query) == 0
            && PdhGetFormattedCounterValue(_cpu, 0x200, out _, out var value) == 0)
        {
            cpu = CpuPercent(value.Status, value.Value);
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) && memory.Load <= 100 && memory.Available <= memory.Total
            ? new(cpu, memory.Load, memory.Total, memory.Available)
            : new(cpu);
    }

    internal static int? CpuPercent(uint status, double value) =>
        status is 0 or 1 && double.IsFinite(value)
            ? (int)Math.Round(Math.Clamp(value, 0, 100), MidpointRounding.AwayFromZero)
            : null;

    public void Dispose()
    {
        if (_query != 0)
        {
            PdhCloseQuery(_query);
            _query = 0;
            _cpu = 0;
        }
    }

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
}
