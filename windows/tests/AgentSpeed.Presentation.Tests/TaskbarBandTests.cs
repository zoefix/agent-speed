using AgentSpeed.Presentation.Layout;

namespace AgentSpeed.Presentation.Tests;

/// <summary>
/// DESIGN 3, Position on the taskbar, <i>Visible taskbar</i>: the part of the shell's taskbar window the widget spans, from
/// rectangles measured on real computers and the arrangements that follow from them.
/// </summary>
public class TaskbarBandTests
{
    /// <summary>Issue #135: Windows 11 26H2 (build 26300) at 175 %, a 42 px transparent strip above an 84 px taskbar.</summary>
    private static readonly TaskbarParts WithStrip = new(new RectD(0, 2034, 3840, 126), Vertical: false, Scale: 1.75)
    {
        Buttons = new RectD(1416, 2076, 700, 84),
        Tray = new RectD(3231, 2034, 609, 126),
        Monitor = new RectD(0, 0, 3840, 2160),
        Work = new RectD(0, 0, 3840, 2076),
    };

    private static readonly RectD Visible = new(0, 2076, 3840, 84);

    /// <summary>Windows 11 build 28000 at 200 %: no strip.</summary>
    private static readonly TaskbarParts Windows11 = new(new RectD(0, 2064, 3840, 96), Vertical: false, Scale: 2)
    {
        Buttons = new RectD(1700, 2064, 352, 96),
        Tray = new RectD(2944, 2064, 896, 96),
        Monitor = new RectD(0, 0, 3840, 2160),
        Work = new RectD(0, 0, 3840, 2064),
    };

    private static readonly TaskbarParts Windows10 = new(new RectD(0, 1040, 1920, 40), Vertical: false, Scale: 1)
    {
        Buttons = new RectD(156, 1040, 1400, 40),
        Tray = new RectD(1640, 1040, 280, 40),
        Monitor = new RectD(0, 0, 1920, 1080),
        Work = new RectD(0, 0, 1920, 1040),
    };

    private static bool StaysVisible() => false;

    private static bool Hides() => true;

    private static bool NeverAsked() => throw new InvalidOperationException("The shell must not be asked here.");

    private static RectD Moved(RectD rect, double x, double y) => rect with { X = rect.X + x, Y = rect.Y + y };

    /// <summary>The whole taskbar slid by an auto-hide: its windows move together, the monitor stays.</summary>
    private static TaskbarParts Slid(TaskbarParts parts, double x, double y) => parts with
    {
        Window = Moved(parts.Window, x, y),
        Buttons = Moved(parts.Buttons, x, y),
        Tray = Moved(parts.Tray, x, y),
        Work = parts.Monitor,
    };

    private static RectD? Widget(TaskbarParts parts, RectD visible, double length) =>
        PlacementMath.TaskbarWidget(visible, parts.Tray, length, Math.Round(TaskbarPosition.Gap * parts.Scale), parts.Vertical);

    [Fact]
    public void TheReportersWidgetSitsInTheVisibleTaskbar()
    {
        var visible = TaskbarBand.Visible(WithStrip, NeverAsked);
        Assert.Equal(Visible, visible);

        // The reporter's widget was (2898, 2034)-(3224, 2160), centred on 2097; the taskbar's centre is 2118.
        var widget = Widget(WithStrip, visible, 326)!.Value;
        Assert.Equal(new RectD(2898, 2076, 326, 84), widget);
        Assert.Equal(2118, widget.Center.Y);
    }

    [Fact]
    public void Windows11WithoutTheStripKeepsTheWholeWindow()
    {
        var visible = TaskbarBand.Visible(Windows11, NeverAsked);
        Assert.Equal(Windows11.Window, visible);
        Assert.Equal(new RectD(2610, 2064, 326, 96), Widget(Windows11, visible, 326));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(40)]
    [InlineData(80)]
    [InlineData(120)]
    public void Windows10KeepsTheWholeWindowInEveryHeight(double height)
    {
        var top = 1080 - height;
        var parts = Windows10 with
        {
            Window = new RectD(0, top, 1920, height),
            Buttons = new RectD(156, top, 1400, height),
            Tray = new RectD(1640, top, 280, height),
            Work = new RectD(0, 0, 1920, top),
        };
        Assert.Equal(parts.Window, TaskbarBand.Visible(parts, NeverAsked));
        Assert.Equal(parts.Window, TaskbarBand.Visible(parts with { Buttons = default }, NeverAsked));
        Assert.Equal(parts.Window, TaskbarBand.Visible(Slid(parts, 0, height - 2), NeverAsked) with { Y = top });
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    [InlineData(2.25)]
    [InlineData(3.0)]
    public void TheStripIsLeftOutAtEveryScale(double scale)
    {
        var (window, taskbar, bottom) = (72 * scale, 48 * scale, 2160);
        var parts = new TaskbarParts(new RectD(0, bottom - window, 3840, window), Vertical: false, scale)
        {
            Buttons = new RectD(1400, bottom - taskbar, 700, taskbar),
            Tray = new RectD(3200, bottom - window, 640, window),
            Monitor = new RectD(0, 0, 3840, bottom),
            Work = new RectD(0, 0, 3840, bottom - taskbar),
        };
        var expected = new RectD(0, bottom - taskbar, 3840, taskbar);
        Assert.Equal(expected, TaskbarBand.Visible(parts, NeverAsked));
        Assert.Equal(expected, TaskbarBand.Visible(parts with { Buttons = default }, StaysVisible));
    }

    [Fact]
    public void WithUnreadableButtonsTheReservedStripDecides()
    {
        var parts = WithStrip with { Buttons = default };
        Assert.Equal(Visible, TaskbarBand.Visible(parts, StaysVisible));
        Assert.Equal(parts.Window, TaskbarBand.Visible(parts with { Monitor = default, Work = default }, NeverAsked));
        Assert.Equal(parts.Window, TaskbarBand.Visible(parts with { Work = parts.Monitor }, NeverAsked));
    }

    /// <summary>Slid in, on the way and slid out, the widget keeps its place inside the taskbar window.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(40, false)]
    [InlineData(69, false)]
    [InlineData(71, true)]
    [InlineData(82, true)]
    [InlineData(84, true)]
    public void AnAutoHidingTaskbarKeepsItsVisiblePartWhileItSlides(double down, bool slidOut)
    {
        var parts = Slid(WithStrip, 0, down);
        var visible = TaskbarBand.Visible(parts, NeverAsked);
        Assert.Equal(Moved(Visible, 0, down), visible);
        Assert.Equal(slidOut, TaskbarBand.IsSlidOut(visible, parts.Monitor, vertical: false, parts.Scale));
    }

    [Fact]
    public void TheTransparentStripNeverCountsAsShown()
    {
        // Slid out, 2 px of the taskbar stay on the screen, but 44 px of its window do.
        var parts = Slid(WithStrip, 0, 82);
        Assert.False(TaskbarBand.IsSlidOut(parts.Window, parts.Monitor, vertical: false, parts.Scale));
        Assert.True(TaskbarBand.IsSlidOut(TaskbarBand.Visible(parts, NeverAsked), parts.Monitor, vertical: false, parts.Scale));
    }

    [Fact]
    public void SlidOutFollowsTheEdgeAndNeedsAMonitor()
    {
        var monitor = new RectD(0, 0, 1920, 1080);
        Assert.False(TaskbarBand.IsSlidOut(new RectD(0, 1032, 1920, 48), monitor, vertical: false, 1));
        Assert.True(TaskbarBand.IsSlidOut(new RectD(0, 1078, 1920, 48), monitor, vertical: false, 1));
        Assert.True(TaskbarBand.IsSlidOut(new RectD(0, -46, 1920, 48), monitor, vertical: false, 1));
        Assert.True(TaskbarBand.IsSlidOut(new RectD(-60, 0, 62, 1080), monitor, vertical: true, 1));
        Assert.True(TaskbarBand.IsSlidOut(new RectD(1918, 0, 62, 1080), monitor, vertical: true, 1));
        Assert.False(TaskbarBand.IsSlidOut(new RectD(1858, 0, 62, 1080), monitor, vertical: true, 1));
        Assert.False(TaskbarBand.IsSlidOut(new RectD(0, 1078, 1920, 48), default, vertical: false, 1));
    }

    /// <summary>An auto-hiding taskbar reserves nothing: a strip at its edge belongs to another docked bar.</summary>
    [Fact]
    public void AnAutoHidingTaskbarNeverTakesAnotherBarsStrip()
    {
        var parts = Windows10 with { Window = new RectD(0, 1032, 1920, 48), Buttons = default, Tray = default, Work = new RectD(0, 0, 1920, 1050) };
        Assert.Equal(parts.Window, TaskbarBand.Visible(parts, Hides));
        Assert.Equal(new RectD(0, 1050, 1920, 30), TaskbarBand.Visible(parts, StaysVisible));

        var slidOut = parts with { Window = new RectD(0, 1078, 1920, 48) };
        Assert.Equal(slidOut.Window, TaskbarBand.Visible(slidOut, NeverAsked));
    }

    /// <summary>Another bar docked above the taskbar makes the reserved strip thicker than the taskbar.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(42)]
    [InlineData(70)]
    [InlineData(200)]
    public void AnotherDockedBarNeverMovesTheWidget(double thickness)
    {
        var parts = WithStrip with { Work = new RectD(0, 0, 3840, 2076 - thickness) };
        Assert.Equal(Visible, TaskbarBand.Visible(parts, NeverAsked));

        var usual = Windows11 with { Work = new RectD(0, 0, 3840, 2064 - thickness) };
        Assert.Equal(usual.Window, TaskbarBand.Visible(usual, NeverAsked));
        Assert.Equal(usual.Window, TaskbarBand.Visible(usual with { Buttons = default }, NeverAsked));
    }

    [Fact]
    public void AReservedStripThickerThanTheWindowIsNotTheTaskbar()
    {
        var parts = WithStrip with { Buttons = default, Work = new RectD(0, 0, 3840, 2016) };
        Assert.Equal(parts.Window, TaskbarBand.Visible(parts, NeverAsked));
    }

    public static TheoryData<string, RectD, bool, RectD, RectD, RectD> OtherEdges => new()
    {
        { "top", new RectD(0, 0, 3840, 126), false, new RectD(1416, 0, 700, 84), new RectD(0, 84, 3840, 2076), new RectD(0, 0, 3840, 84) },
        { "left", new RectD(0, 0, 126, 2160), true, new RectD(0, 700, 84, 700), new RectD(84, 0, 3756, 2160), new RectD(0, 0, 84, 2160) },
        { "right", new RectD(3714, 0, 126, 2160), true, new RectD(3756, 700, 84, 700), new RectD(0, 0, 3756, 2160), new RectD(3756, 0, 84, 2160) },
    };

    [Theory]
    [MemberData(nameof(OtherEdges))]
    public void EveryDockedEdgeLeavesItsStripOut(string edge, RectD window, bool vertical, RectD buttons, RectD work, RectD expected)
    {
        var parts = new TaskbarParts(window, vertical, 1.75) { Buttons = buttons, Monitor = new RectD(0, 0, 3840, 2160), Work = work };
        Assert.True(expected == TaskbarBand.Visible(parts, NeverAsked), edge);
        Assert.True(expected == TaskbarBand.Visible(parts with { Buttons = default }, StaysVisible), edge);
        Assert.True(window == TaskbarBand.Visible(parts with { Buttons = default }, Hides), edge);

        var (x, y) = edge switch { "top" => (0, -82), "left" => (-82, 0), _ => (82, 0) };
        var slidOut = Slid(parts, x, y);
        var visible = TaskbarBand.Visible(slidOut, NeverAsked);
        Assert.True(Moved(expected, x, y) == visible, edge);
        Assert.True(TaskbarBand.IsSlidOut(visible, parts.Monitor, vertical, parts.Scale), edge);
    }

    [Fact]
    public void AVerticalWidgetSpansTheVisibleWidth()
    {
        var parts = new TaskbarParts(new RectD(3714, 0, 126, 2160), Vertical: true, Scale: 1.75)
        {
            Buttons = new RectD(3756, 700, 84, 700),
            Tray = new RectD(3714, 1800, 126, 360),
            Monitor = new RectD(0, 0, 3840, 2160),
            Work = new RectD(0, 0, 3756, 2160),
        };
        Assert.Equal(new RectD(3756, 1693, 84, 100), Widget(parts, TaskbarBand.Visible(parts, NeverAsked), 100));
    }

    [Fact]
    public void AMonitorAwayFromTheOriginKeepsItsEdges()
    {
        var parts = WithStrip with
        {
            Window = Moved(WithStrip.Window, -3840, -500),
            Buttons = Moved(WithStrip.Buttons, -3840, -500),
            Tray = Moved(WithStrip.Tray, -3840, -500),
            Monitor = Moved(WithStrip.Monitor, -3840, -500),
            Work = Moved(WithStrip.Work, -3840, -500),
        };
        Assert.Equal(Moved(Visible, -3840, -500), TaskbarBand.Visible(parts, NeverAsked));
        Assert.Equal(Moved(Visible, -3840, -500), TaskbarBand.Visible(parts with { Buttons = default }, StaysVisible));
    }

    public static TheoryData<string, RectD> NotTheTaskbar => new()
    {
        { "above the edge", new RectD(1416, 2050, 700, 84) },
        { "on the inner side", new RectD(1416, 2034, 700, 84) },
        { "too thin", new RectD(1416, 2120, 700, 40) },
        { "outside the window", new RectD(1416, 1990, 700, 170) },
        { "beside the window", new RectD(3500, 2076, 700, 84) },
        { "one pixel thinner", new RectD(1416, 2035, 700, 125) },
        { "empty", new RectD(1416, 2076, 700, 0) },
    };

    [Theory]
    [MemberData(nameof(NotTheTaskbar))]
    public void ButtonsThatCannotBeTheTaskbarAreSkipped(string reason, RectD buttons)
    {
        Assert.True(Visible == TaskbarBand.Visible(WithStrip with { Buttons = buttons }, StaysVisible), reason);
        Assert.True(WithStrip.Window == TaskbarBand.Visible(WithStrip with { Buttons = buttons }, Hides), reason);
    }

    [Fact]
    public void OnePixelOfRoundingAtTheEdgeIsNoGap()
    {
        Assert.Equal(Visible, TaskbarBand.Visible(WithStrip with { Buttons = new RectD(1416, 2076, 700, 83) }, NeverAsked));
        Assert.Equal(Visible, TaskbarBand.Visible(WithStrip with { Buttons = new RectD(1416, 2076, 700, 85) }, NeverAsked));
    }

    [Fact]
    public void AShorterNotificationAreaStillGivesTheHeight()
    {
        var parts = new TaskbarParts(new RectD(0, 0, 1920, 48), Vertical: false, Scale: 1) { Tray = new RectD(1700, 4, 220, 40) };
        var visible = TaskbarBand.Visible(parts, NeverAsked);
        Assert.Equal(new RectD(0, 4, 1920, 40), visible);
        Assert.Equal(new RectD(1606, 4, 90, 40), Widget(parts, visible, 90));

        // Only when nothing better is known, and never on a vertical taskbar.
        Assert.Equal(Visible, TaskbarBand.Visible(WithStrip with { Tray = new RectD(3231, 2090, 609, 70) }, NeverAsked));
        var vertical = new TaskbarParts(new RectD(0, 0, 64, 1080), Vertical: true, Scale: 1) { Tray = new RectD(4, 900, 56, 180) };
        Assert.Equal(vertical.Window, TaskbarBand.Visible(vertical, NeverAsked));
    }

    [Fact]
    public void WithoutAnyReadingTheWholeWindowRemains()
    {
        var bare = new TaskbarParts(new RectD(0, 1032, 1920, 48), Vertical: false, Scale: 1);
        Assert.Equal(bare.Window, TaskbarBand.Visible(bare, NeverAsked));
        Assert.Throws<ArgumentNullException>(() => TaskbarBand.Visible(bare, null!));
    }

    [Fact]
    public void AWindowInTheTransparentStripIsNoNeighbour()
    {
        var gap = Math.Round(TaskbarPosition.Gap * WithStrip.Scale);
        var above = new RectD(3000, 2036, 220, 36);
        var crossing = new RectD(3000, 2036, 220, 60);
        Assert.Equal(new RectD(2898, 2076, 326, 84),
            PlacementMath.TaskbarWidget(Visible, WithStrip.Tray, 326, gap, vertical: false, 0, [above]));
        Assert.Equal(new RectD(2667, 2076, 326, 84),
            PlacementMath.TaskbarWidget(Visible, WithStrip.Tray, 326, gap, vertical: false, 0, [crossing]));
    }
}
