using System.Diagnostics;
using System.Windows.Threading;
using AgentSpeed.Core;
using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.History;

namespace AgentSpeed.Services;

/// <summary>
/// UI-thread view of the hub: the selected metric's live value, the hysteresis-filtered effect tier that drives every
/// effect, and the speed title every surface shows as its label.
/// </summary>
internal sealed class SpeedModel : IDisposable
{
    private readonly SpeedHub _hub;
    private readonly SpeedPresenter _presenter = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _deadline;

    public SpeedModel(SpeedHub hub, Dispatcher dispatcher)
    {
        _hub = hub;
        _deadline = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _deadline.Tick += (_, _) =>
        {
            _deadline.Stop();
            if (_presenter.Tick(Now))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }

            ScheduleDeadline();
        };

        _hub.SnapshotChanged += OnSnapshot;
        _hub.EventRaised += OnEvent;
    }

    public event EventHandler? Changed;

    public event EventHandler<SpeedEvent>? EventRaised;

    /// <summary>Monotonic seconds shared by every animation.</summary>
    public double Now => _clock.Elapsed.TotalSeconds;

    private bool _skydiveEnabled;
    private SkydivePricing _skydivePricing;

    // Project once for the taskbar, dashboard, boards and orbs. Reporting and history ingestion
    // still subscribe to the unmodified hub and never receive a synthetic token/request charge.
    public SpeedSnapshot Snapshot { get; private set; } = SpeedSnapshot.Empty;

    public void ConfigureSkydive(bool enabled, SkydivePricing pricing)
    {
        _skydiveEnabled = enabled;
        _skydivePricing = pricing;
        ProjectSnapshot();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ProjectSnapshot()
    {
        var raw = _presenter.Snapshot;
        Snapshot = raw.Skydive is null ? raw : _skydiveEnabled
            ? SkydiveUsage.IncludeToday(raw, _skydivePricing)
            : raw with { Skydive = null };
    }

    public double Value => _presenter.Value;

    public SpeedTier Tier => _presenter.Tier;

    public SpeedTitle Title => _presenter.Title;

    public double Redline => _presenter.Redline;

    public SpeedMetric Metric => _presenter.Metric;

    public bool IsPreviewing => _hub.IsPreviewing;

    public double ValueFor(Rate rate) => _presenter.ValueFor(rate);

    public void Configure(SpeedMetric metric, double redline)
    {
        _presenter.Configure(metric, redline, Now);
        Changed?.Invoke(this, EventArgs.Empty);
        ScheduleDeadline();
    }

    public void Dispose()
    {
        _deadline.Stop();
        _hub.SnapshotChanged -= OnSnapshot;
        _hub.EventRaised -= OnEvent;
    }

    private void OnSnapshot(object? sender, SpeedSnapshot snapshot)
    {
        _presenter.Update(snapshot, Now);
        ProjectSnapshot();
        Changed?.Invoke(this, EventArgs.Empty);
        ScheduleDeadline();
    }

    private void OnEvent(object? sender, SpeedEvent speedEvent) => EventRaised?.Invoke(this, speedEvent);

    private void ScheduleDeadline()
    {
        _deadline.Stop();
        if (_presenter.NextDeadline is not { } deadline)
        {
            return;
        }

        var wait = Math.Max(0.02, deadline - Now + 0.01);
        _deadline.Interval = TimeSpan.FromSeconds(wait);
        _deadline.Start();
    }
}
