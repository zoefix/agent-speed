using AgentSpeed.Controls;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.SystemUsage;

namespace AgentSpeed.Dashboard;

/// <summary>
/// A column of the System usage section (DESIGN 15, Dashboard): its line, chart and caption, its words, and while a chart is
/// hovered the capsule with that second's time and this column's percent.
/// </summary>
internal sealed class SystemUsageColumn : ObservableObject
{
    private string _label = string.Empty;
    private string _text = SystemUsageText.Dash;
    private bool _critical;
    private bool _unknown = true;
    private string _caption = SystemUsageText.Dash;
    private string? _captionHint;
    private string _spoken = string.Empty;
    private string _chartSummary = string.Empty;
    private IReadOnlyList<SystemUsagePoint> _points = [];
    private double? _hover;
    private bool _hovering;
    private string _hoverTime = string.Empty;
    private string _hoverText = SystemUsageText.Dash;
    private bool _hoverCritical;
    private bool _hoverUnknown;
    private double _hoverPlace;

    public string Label { get => _label; private set => Set(ref _label, value); }

    public string Text { get => _text; private set => Set(ref _text, value); }

    /// <summary>From 90 %: the percent in the bar's red.</summary>
    public bool Critical { get => _critical; private set => Set(ref _critical, value); }

    /// <summary>The tertiary <c>–</c>.</summary>
    public bool Unknown { get => _unknown; private set => Set(ref _unknown, value); }

    public string Caption { get => _caption; private set => Set(ref _caption, value); }

    public string? CaptionHint { get => _captionHint; private set => Set(ref _captionHint, value); }

    public string Spoken { get => _spoken; private set => Set(ref _spoken, value); }

    public string ChartSummary { get => _chartSummary; private set => Set(ref _chartSummary, value); }

    public IReadOnlyList<SystemUsagePoint> Points { get => _points; private set => Set(ref _points, value); }

    /// <summary>A chart is hovered: the capsule takes the line's place.</summary>
    public bool Hovering { get => _hovering; private set => Set(ref _hovering, value); }

    /// <summary>The hovered second, <c>HH:mm:ss</c>.</summary>
    public string HoverTime { get => _hoverTime; private set => Set(ref _hoverTime, value); }

    /// <summary>This column's percent at the hovered second.</summary>
    public string HoverText { get => _hoverText; private set => Set(ref _hoverText, value); }

    public bool HoverCritical { get => _hoverCritical; private set => Set(ref _hoverCritical, value); }

    public bool HoverUnknown { get => _hoverUnknown; private set => Set(ref _hoverUnknown, value); }

    /// <summary>Where the crosshair stands across the column (0–1); the capsule centres on it.</summary>
    public double HoverPlace { get => _hoverPlace; private set => Set(ref _hoverPlace, value); }

    public void Apply(DashboardSystemColumn column)
    {
        Label = column.Label;
        Text = column.Text;
        Critical = column.Critical;
        Unknown = column.Unknown;
        Caption = column.Caption;
        CaptionHint = column.CaptionHint;
        Spoken = column.Spoken;
        ChartSummary = column.ChartSummary;
        Points = column.Points;
        Hover(_hover);
    }

    /// <summary>The pointer's place across the charts (0 at the left edge, 1 at now), or null once it leaves.</summary>
    public void Hover(double? place)
    {
        _hover = place;
        if (place is not { } at || SystemUsageHover.At(Points, at) is not { } hovered)
        {
            Hovering = false;
            return;
        }

        var percent = hovered.Point.Percent;
        HoverTime = SystemUsageHover.Time(hovered.Point);
        HoverText = SystemUsageText.Percent(percent);
        HoverCritical = SystemUsageMath.Critical(percent);
        HoverUnknown = percent is null;
        HoverPlace = hovered.Fraction;
        Hovering = true;
    }
}

internal sealed partial class DashboardViewModel
{
    private double? _systemHover;

    public SystemUsageColumn SystemCpu { get; } = new();

    public SystemUsageColumn SystemMemory { get; } = new();

    /// <summary>The pointer's place across either System usage chart (0 at the left edge, 1 at now); both charts and columns follow it.</summary>
    public double? SystemHover
    {
        get => _systemHover;
        set
        {
            if (Set(ref _systemHover, value))
            {
                SystemCpu.Hover(value);
                SystemMemory.Hover(value);
            }
        }
    }

    /// <summary>Applies the sampler's last minute (once per second while the dashboard shows).</summary>
    public void UpdateSystem(SystemUsageHistory history, int logicalProcessors, Localizer loc)
    {
        SystemCpu.Apply(DashboardSystemUsage.Cpu(history, logicalProcessors, loc));
        SystemMemory.Apply(DashboardSystemUsage.Memory(history, loc));
    }
}
