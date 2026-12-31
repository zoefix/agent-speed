using System.Windows;
using System.Windows.Controls;
using AgentSpeed.Presentation.Layout;

namespace AgentSpeed.History;

/// <summary>
/// The chart card's header (DESIGN 4b, item 3), three children in this order: the metric control at the left, the legend after
/// it and the key at the right edge. The control and the key keep their natural width; a legend that does not fit between them
/// on one line takes a line of its own under them, across the card, and wraps there.
/// </summary>
internal sealed class ChartHeaderPanel : Panel
{
    /// <summary>Space on each side of the legend beside the control, and above it on its own line.</summary>
    private const double SideGap = 14;
    private const double LineGap = 8;

    /// <summary>The legend is on its own line.</summary>
    public bool IsLegendBelow { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (control, legend, key) = (InternalChildren[0], InternalChildren[1], InternalChildren[2]);
        var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
        control.Measure(natural);
        key.Measure(natural);
        legend.Measure(natural);
        var shown = legend.DesiredSize.Width > 0;
        var width = control.DesiredSize.Width + key.DesiredSize.Width + (shown ? legend.DesiredSize.Width + 2 * SideGap : 0);
        IsLegendBelow = shown && !FirstFit.Fits(width, availableSize.Width);
        if (IsLegendBelow)
        {
            legend.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : width,
            FirstLine(control, legend, key) + (IsLegendBelow ? LineGap + legend.DesiredSize.Height : 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (control, legend, key) = (InternalChildren[0], InternalChildren[1], InternalChildren[2]);
        var line = FirstLine(control, legend, key);
        control.Arrange(new Rect(0, 0, control.DesiredSize.Width, line));
        key.Arrange(new Rect(Math.Max(0, finalSize.Width - key.DesiredSize.Width), 0, key.DesiredSize.Width, line));
        legend.Arrange(IsLegendBelow
            ? new Rect(0, line + LineGap, finalSize.Width, legend.DesiredSize.Height)
            : new Rect(control.DesiredSize.Width + SideGap, 0, legend.DesiredSize.Width, line));
        return finalSize;
    }

    private double FirstLine(UIElement control, UIElement legend, UIElement key) => Math.Max(
        Math.Max(control.DesiredSize.Height, key.DesiredSize.Height), IsLegendBelow ? 0 : legend.DesiredSize.Height);
}
