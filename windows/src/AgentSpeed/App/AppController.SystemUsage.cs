using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Services;

namespace AgentSpeed.App;

/// <summary>
/// This computer's CPU and memory (DESIGN 15, METRICS 12): the sampler runs only while the taskbar block or the open dashboard
/// shows its values; each read updates the block, the tooltip and the dashboard's System usage section.
/// </summary>
internal sealed partial class AppController
{
    private SystemUsageService _systemUsage = null!;

    /// <summary>METRICS 12.1: the block shows (switch on, a value shown, the widget on the taskbar) or the dashboard is open.</summary>
    private void UpdateSystemUsageDemand() =>
        _systemUsage.SetDemand(BarSystemBlock.Shown(Settings) || (_dashboard?.IsVisible ?? false));

    /// <summary>The taskbar block for the latest read; null while it does not show.</summary>
    private BarSystemBlock? BarSystem() => BarSystemBlock.From(Settings, _systemUsage.History.Latest, _loc);

    /// <summary>A read (once per second), or the sampler stopped.</summary>
    private void OnSystemUsageChanged()
    {
        if (BarSystemBlock.Shown(Settings))
        {
            UpdateTaskbar();
            RefreshTooltip();
        }

        RefreshDashboardSystem();
    }

    /// <summary>
    /// The dashboard is about to show: the sampler runs (its memory read is synchronous) and the section takes the reads before
    /// the first frame, so it never opens on dashes it already has the values for.
    /// </summary>
    private void OpenDashboardSystem()
    {
        _systemUsage.SetDemand(true);
        _dashboardModel.UpdateSystem(_systemUsage.History, _systemUsage.LogicalProcessors, _loc);
    }

    /// <summary>
    /// Developer capture operations (only with <c>--capture-dir</c>): <c>system-hover-&lt;0–100&gt;</c> puts the charts' pointer
    /// that far across them, <c>system-hover-off</c> takes it away.
    /// </summary>
    private bool RunSystemCaptureOperation(string op)
    {
        if (op == "system-hover-off")
        {
            _dashboardModel.SystemHover = null;
            return true;
        }

        if (op.StartsWith("system-hover-", StringComparison.Ordinal)
            && int.TryParse(op["system-hover-".Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var percent) && percent <= 100)
        {
            _dashboardModel.SystemHover = percent / 100.0;
            return true;
        }

        return false;
    }

    /// <summary>The dashboard's System usage section, while it shows.</summary>
    private void RefreshDashboardSystem()
    {
        if (_dashboard is { IsShown: true })
        {
            _dashboardModel.UpdateSystem(_systemUsage.History, _systemUsage.LogicalProcessors, _loc);
        }
    }
}
