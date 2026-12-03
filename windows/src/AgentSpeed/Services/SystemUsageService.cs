using System.Windows.Threading;
using AgentSpeed.App;
using AgentSpeed.Controls;

namespace AgentSpeed.Services;

/// <summary>Samples once per second off the UI thread; publishes immutable readings on the UI thread.</summary>
internal sealed class SystemUsageService(Dispatcher dispatcher) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _sampling;
    private SystemUsageSnapshot _snapshot = new();

    public SystemUsageSnapshot Snapshot { get => _snapshot; private set => Set(ref _snapshot, value); }
    public event EventHandler? Changed;

    public void Start() => _sampling ??= Task.Run(SampleAsync);

    private async Task SampleAsync()
    {
        var token = _stop.Token;
        try
        {
            using var reader = new SystemUsageReader();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token))
            {
                var snapshot = reader.Read();
                await dispatcher.InvokeAsync(() =>
                {
                    Snapshot = snapshot;
                    Changed?.Invoke(this, EventArgs.Empty);
                }, DispatcherPriority.Background, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // This is the background-service boundary: surface failure instead of keeping stale percentages.
            AppLog.Error("System usage sampling stopped.", ex);
            if (!token.IsCancellationRequested)
            {
                await dispatcher.InvokeAsync(() =>
                {
                    Snapshot = new();
                    Changed?.Invoke(this, EventArgs.Empty);
                }, DispatcherPriority.Background, token);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        // Do not wait on the UI thread: a pending publication also needs that thread.
        if (_sampling is { } sampling)
        {
            _ = sampling.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
        }
        else
        {
            _stop.Dispose();
        }
    }
}
