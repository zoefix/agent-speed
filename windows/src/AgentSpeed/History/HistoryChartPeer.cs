using System.Windows;
using System.Windows.Automation.Peers;

namespace AgentSpeed.History;

/// <summary>Exposes the chart as a list of days with data, each named with every value of that day.</summary>
internal sealed class HistoryChartPeer(HistoryChart owner) : FrameworkElementAutomationPeer(owner)
{
    private readonly Dictionary<(DateOnly Day, int Minute, int Step), DayPeer> _days = new();

    private HistoryChart Chart => (HistoryChart)Owner;

    public void RaiseFocusChanged(int index)
    {
        if (!ListenerExists(AutomationEvents.AutomationFocusChanged))
        {
            return;
        }

        if (Chart.Bars.Count > index && index >= 0 && Chart.Bars.HasData(index))
        {
            Day(index).RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
        }
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

    protected override string GetClassNameCore() => nameof(HistoryChart);

    protected override List<AutomationPeer> GetChildrenCore()
    {
        var children = new List<AutomationPeer>();
        var live = new HashSet<(DateOnly Day, int Minute, int Step)>();
        foreach (var index in Chart.IndicesWithData())
        {
            var peer = Day(index);
            live.Add(peer.Key);
            children.Add(peer);
        }

        foreach (var stale in _days.Keys.Where(k => !live.Contains(k)).ToArray())
        {
            _days.Remove(stale);
        }

        return children;
    }

    private DayPeer Day(int index)
    {
        var axis = Chart.Bars.TimeAxis;
        var date = (Chart.Bars.DateAt(index), axis?.MinuteAt(index) ?? -1, axis?.StepMinutes ?? 0);
        if (!_days.TryGetValue(date, out var peer))
        {
            peer = new DayPeer(Chart, date);
            _days[date] = peer;
        }

        return peer;
    }

    private sealed class DayPeer(HistoryChart chart, (DateOnly Day, int Minute, int Step) date) : AutomationPeer
    {
        public (DateOnly Day, int Minute, int Step) Key { get; } = date;

        private int Index => !chart.Range.Contains(Key.Day) || (chart.Bars.TimeAxis?.StepMinutes ?? 0) != Key.Step
            ? -1 : chart.Bars.TimeAxis?.IndexAt(Key.Minute) ?? chart.Range.IndexOf(Key.Day);

        public override object GetPattern(PatternInterface patternInterface) => null!;

        protected override string GetAcceleratorKeyCore() => string.Empty;

        protected override string GetAccessKeyCore() => string.Empty;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

        protected override string GetAutomationIdCore() => Key.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            + (Key.Minute < 0 ? "" : $"T{Key.Minute / 60:00}:{Key.Minute % 60:00}-{Key.Step}");

        protected override Rect GetBoundingRectangleCore()
        {
            var index = Index;
            if (index < 0 || PresentationSource.FromVisual(chart) is null)
            {
                return Rect.Empty;
            }

            var slot = chart.SlotBounds(index);
            if (slot.IsEmpty)
            {
                return Rect.Empty;
            }

            return new Rect(chart.PointToScreen(slot.TopLeft), chart.PointToScreen(slot.BottomRight));
        }

        protected override List<AutomationPeer> GetChildrenCore() => [];

        protected override string GetClassNameCore() => "HistoryChartDay";

        protected override Point GetClickablePointCore()
        {
            var bounds = GetBoundingRectangleCore();
            return bounds.IsEmpty ? new Point(double.NaN, double.NaN) : new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        }

        protected override string GetHelpTextCore() => string.Empty;

        protected override string GetItemStatusCore() => string.Empty;

        protected override string GetItemTypeCore() => string.Empty;

        protected override AutomationPeer GetLabeledByCore() => null!;

        protected override string GetNameCore() => Index >= 0 ? chart.AccessibleName(Index) : string.Empty;

        protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.None;

        protected override bool HasKeyboardFocusCore() => chart.IsKeyboardFocused && chart.KeyIndex == Index;

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;

        protected override bool IsEnabledCore() => true;

        protected override bool IsKeyboardFocusableCore() => false;

        protected override bool IsOffscreenCore() => !chart.IsVisible;

        protected override bool IsPasswordCore() => false;

        protected override bool IsRequiredForFormCore() => false;

        protected override void SetFocusCore()
        {
        }
    }
}
