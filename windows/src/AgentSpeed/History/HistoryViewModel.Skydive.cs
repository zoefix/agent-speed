using System.Windows.Media;
using AgentSpeed.Core;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Settings;

namespace AgentSpeed.History;

internal sealed partial class HistoryViewModel
{
    public static Color SkydiveColor => Color.FromRgb(40, 173, 150);
    private static readonly Brush SkydiveBrush = CreateBrush();
    public Brush ActivityBrush => SkydiveBrush;
    private SkydiveDay? _liveSkydive;
    private string _chartSpeedUnit = string.Empty;
    private bool _showBreakdown;
    private bool? _showMinutes;
    private string? _skydiveSummary;

    public string? SkydiveSummary { get => _skydiveSummary; private set => Set(ref _skydiveSummary, value); }

    public string ChartSpeedUnit { get => _chartSpeedUnit; private set => Set(ref _chartSpeedUnit, value); }
    public bool ShowBreakdown { get => _showBreakdown; private set => Set(ref _showBreakdown, value); }
    public SkydiveMetric ActivityMetric { get; private set; }
    public SkydiveColumn ActivitySort { get; private set; }
    public bool ActivityDescending { get; private set; } = true;

    private static SolidColorBrush CreateBrush()
    {
        var brush = new SolidColorBrush(SkydiveColor);
        brush.Freeze();
        return brush;
    }

    public void SetActivityMetric(SkydiveMetric metric)
    {
        if (IsSkydive && metric != ActivityMetric)
        {
            ActivityMetric = metric;
            Recompute(HistoryUpdate.Filter);
        }
    }

    public void SetActivityScale(bool minutes)
    {
        if (IsSkydive && Skydive is { CanChangeScale: true } page && minutes != page.IsMinutes)
        {
            _showMinutes = minutes;
            Recompute(HistoryUpdate.Filter);
        }
    }

    public void SortActivity(SkydiveColumn column)
    {
        if (IsSkydive)
        {
            ActivityDescending = column != ActivitySort || !ActivityDescending;
            ActivitySort = column;
            Recompute(HistoryUpdate.Sort);
        }
    }
    private AppSettings _skydiveSettings = AppSettings.Default;
    private SkydiveHistory? _skydive;
    private bool _isSkydive;
    private bool _showSkydiveSummary;

    public SkydiveHistory? Skydive { get => _skydive; private set => Set(ref _skydive, value); }
    public bool IsSkydive { get => _isSkydive; private set => Set(ref _isSkydive, value); }
    public bool ShowSkydiveSummary { get => _showSkydiveSummary; private set => Set(ref _showSkydiveSummary, value); }

    public void SetSkydive(AppSettings settings, SkydiveDay? live)
    {
        var configurationChanged = _skydiveSettings.SkydiveEnabled != settings.SkydiveEnabled ||
            _skydiveSettings.SkydivePricing != settings.SkydivePricing;
        var refresh = _source is null or SourceKind.Codex || (_liveSkydive is null) != (live is null);
        _skydiveSettings = settings;
        _liveSkydive = live;
        if (configurationChanged && !_disposed)
        {
            Recompute(HistoryUpdate.Filter);
        }
        else if (refresh && !_disposed)
        {
            ScheduleRecompute();
        }
    }

    private IReadOnlyList<SkydiveDay> SkydiveDays()
    {
        if (!_skydiveSettings.SkydiveEnabled)
        {
            return [];
        }

        return SkydiveUsage.WithLive(_hub.SkydiveDays, _liveSkydive, Today);
    }
}
