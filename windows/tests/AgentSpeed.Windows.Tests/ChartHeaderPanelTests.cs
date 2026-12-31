using System.Windows;
using System.Windows.Controls;
using AgentSpeed.History;

namespace AgentSpeed.Windows.Tests;

/// <summary>DESIGN 4b, item 3, <i>Room</i>: the metric control is never squeezed; the legend beside it gives way.</summary>
public class ChartHeaderPanelTests
{
    [Fact]
    public void ALegendThatFitsStaysBetweenTheControlAndTheKey()
    {
        var (below, height, legend, key) = OnStaThread(() => Measure(room: 600, control: 280, legend: 160, key: 120));
        Assert.False(below);
        Assert.Equal(30, height);
        Assert.InRange(legend.Left, 280, 300);
        Assert.Equal(480, key.Left);
    }

    [Fact]
    public void ALegendThatDoesNotFitTakesItsOwnLine()
    {
        var (below, height, legend, key) = OnStaThread(() => Measure(room: 600, control: 280, legend: 200, key: 120));
        Assert.True(below);
        Assert.True(height > 50, $"{height}");
        Assert.Equal(0, legend.Left);
        Assert.True(legend.Top >= 30, $"{legend.Top}");
        Assert.Equal(480, key.Left);
    }

    [Fact]
    public void WithoutALegendThereIsOneLine()
    {
        var (below, height, _, _) = OnStaThread(() => Measure(room: 600, control: 500, legend: 0, key: 0));
        Assert.False(below);
        Assert.Equal(30, height);
    }

    private static (bool Below, double Height, Rect Legend, Rect Key) Measure(double room, double control, double legend, double key)
    {
        UIElement[] parts =
        [
            new Border { Width = control, Height = 30 },
            new Border
            {
                Width = legend, Height = 20, HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = legend > 0 ? Visibility.Visible : Visibility.Collapsed,
            },
            new Border { Width = key, Height = 16 },
        ];
        var panel = new ChartHeaderPanel();
        foreach (var part in parts)
        {
            panel.Children.Add(part);
        }

        panel.Measure(new Size(room, double.PositiveInfinity));
        panel.Arrange(new Rect(new Point(), panel.DesiredSize));
        return (panel.IsLegendBelow, panel.DesiredSize.Height, Bounds(parts[1]), Bounds(parts[2]));

        Rect Bounds(UIElement part) => part.TransformToAncestor(panel).TransformBounds(new Rect(part.RenderSize));
    }

    private static T OnStaThread<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return error is null ? result : throw new InvalidOperationException("Layout failed.", error);
    }
}
