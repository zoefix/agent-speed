using AgentSpeed.Interop;
using AgentSpeed.Taskbar;

namespace AgentSpeed.Windows.Tests;

/// <summary>
/// DESIGN 3, Position on the taskbar, <i>Visible taskbar</i>: a located taskbar whose window is thicker than what the user sees
/// (issue #135) places the widget, and judges a slid-out taskbar, by the visible part.
/// </summary>
public class TaskbarVisibleLocatorTests
{
    /// <summary>Windows 11 26H2 (build 26300) at 175 %: the notification area's window keeps the strip above the taskbar.</summary>
    private static readonly TaskbarGeometry Reported = new(0, 0, new RECT(0, 2076, 3840, 2160), new RECT(3231, 2034, 3840, 2160), 168,
        false, Monitor: new RECT(0, 0, 3840, 2160));

    [Fact]
    public void TheWidgetSpansTheVisibleTaskbar()
    {
        Assert.Equal(48, Reported.Thickness);
        Assert.Equal(new RECT(2898, 2076, 3224, 2160), TaskbarLocator.WidgetRect(Reported, 326, 0)!.Value);
        Assert.Equal(new RECT(2723, 2076, 3049, 2160), TaskbarLocator.WidgetRect(Reported, 326, 175)!.Value);
    }

    [Fact]
    public void WithoutANotificationAreaTheEstimateLeavesItsRoom()
    {
        var rect = TaskbarLocator.WidgetRect(Reported with { TrayRect = default }, 326, 0)!.Value;
        Assert.Equal(new RECT(3122, 2076, 3448, 2160), rect);
    }

    [Fact]
    public void ASlidOutTaskbarIsHiddenAlthoughItsStripIsOnTheScreen()
    {
        Assert.False(TaskbarLocator.IsAutoHidden(Reported));
        Assert.True(TaskbarLocator.IsAutoHidden(Reported with { TaskbarRect = new RECT(0, 2158, 3840, 2242) }));
        Assert.False(TaskbarLocator.IsAutoHidden(Reported with { TaskbarRect = new RECT(0, 2158, 3840, 2242), Monitor = default }));
    }

    [Fact]
    public void AVerticalTaskbarsThicknessIsItsWidth()
    {
        var left = new TaskbarGeometry(0, 0, new RECT(0, 0, 93, 2160), new RECT(0, 1800, 93, 2160), 144, true);
        Assert.Equal(62, left.Thickness);
        Assert.Equal(new RECT(0, 1694, 93, 1794), TaskbarLocator.WidgetRect(left, 100, 0)!.Value);
    }
}
