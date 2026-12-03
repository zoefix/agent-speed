using System.Windows.Threading;
using AgentSpeed.App;
using AgentSpeed.Presentation.SystemUsage;

namespace AgentSpeed.Services;

/// <summary>
/// The system usage sampler (METRICS 12.1). It runs only while something shows its values (<see cref="SetDemand"/>: the
/// taskbar block or the open dashboard): on start it reads memory at once on the UI thread, so the first frame of the dashboard
/// already shows it, while the loop takes the CPU baseline; then it reads once per second off the UI thread and publishes each
/// read on the UI thread into <see cref="History"/>. Stopping drops the history; a read that fails is unknown for that second
/// and the next one tries again. UI thread, except the sampling loop.
/// </summary>
internal sealed class SystemUsageService(Dispatcher dispatcher) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private CancellationTokenSource? _run;
    private int _generation;
    private bool _disposed;
    private int? _logicalProcessors;

    /// <summary>A read was added, or the sampler stopped and dropped its history.</summary>
    public event EventHandler? Changed;

    /// <summary>The last minute, while the sampler runs; empty otherwise.</summary>
    public SystemUsageHistory History { get; } = new();

    public bool IsRunning => _run is not null;

    /// <summary>The logical processors in every group (METRICS 12.3), read once.</summary>
    public int LogicalProcessors => _logicalProcessors ??= SystemUsageReader.LogicalProcessors();

    /// <summary>Starts the sampler while its values are shown and stops it (dropping the history) once nothing shows them.</summary>
    public void SetDemand(bool shown)
    {
        if (_disposed || shown == (_run is not null))
        {
            return;
        }

        var generation = ++_generation;
        if (shown)
        {
            var run = new CancellationTokenSource();
            _run = run;
            var token = run.Token;
            Publish(generation, Environment.TickCount64, DateTimeOffset.Now, null, ReadMemory());
            _ = Task.Run(() => SampleAsync(token, generation));
            return;
        }

        Stop();
        History.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _generation++;
        Stop();
    }

    /// <summary>Cancels the loop; a later read of the cancelled run is never published (its generation is old).</summary>
    private void Stop()
    {
        if (_run is { } run)
        {
            _run = null;
            run.Cancel();
            run.Dispose();
        }
    }

    /// <summary>The start's read: memory alone (the CPU baseline is the loop's).</summary>
    private static SystemMemory? ReadMemory()
    {
        try
        {
            return SystemUsageReader.ReadMemory();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Warn("Reading memory failed; it reads as unknown.", ex);
            return null;
        }
    }

    /// <summary>The sampling loop: it owns the reader, takes the CPU baseline at once and publishes a read each second.</summary>
    private async Task SampleAsync(CancellationToken token, int generation)
    {
        SystemUsageReader? reader = null;
        var failed = false;
        (int? Cpu, SystemMemory? Memory) Read()
        {
            try
            {
                return reader!.Read();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!failed)
                {
                    AppLog.Warn("A system usage read failed; it reads as unknown and the next one tries again.", ex);
                    failed = true;
                }

                return (null, null);
            }
        }

        try
        {
            using var timer = new PeriodicTimer(Interval);
            reader = new SystemUsageReader();
            Read();
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var time = Environment.TickCount64;
                var read = Read();
                var clock = DateTimeOffset.Now;
                _ = dispatcher.InvokeAsync(() => Publish(generation, time, clock, read.Cpu, read.Memory), DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error("System usage sampling stopped.", ex);
        }
        finally
        {
            reader?.Dispose();
        }
    }

    private void Publish(int generation, long time, DateTimeOffset clock, int? cpu, SystemMemory? memory)
    {
        if (generation != _generation)
        {
            return;
        }

        History.Add(time, clock, cpu, memory);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
