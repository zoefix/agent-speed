namespace AgentSpeed.Presentation.Layout;

/// <summary><c>settings.taskbar.size</c> (DESIGN 3, Size): how large the taskbar widget draws its content.</summary>
public enum TaskbarSize
{
    Compact,
    Standard,
    Large,
}

/// <summary>The stored values of <c>taskbar.size</c> and the factor each size scales the widget's content by.</summary>
public static class TaskbarSizes
{
    /// <summary>The least room (DIPs) the content keeps on both sides across the taskbar.</summary>
    public const double Margin = 3;

    /// <summary>A thin taskbar never lowers the factor below this.</summary>
    public const double MinFactor = 0.8;

    public static string Key(TaskbarSize size) => size switch
    {
        TaskbarSize.Compact => "compact",
        TaskbarSize.Large => "large",
        _ => "standard",
    };

    /// <summary>An unknown stored value reads as standard.</summary>
    public static TaskbarSize Parse(string? key) => key switch
    {
        "compact" => TaskbarSize.Compact,
        "large" => TaskbarSize.Large,
        _ => TaskbarSize.Standard,
    };

    /// <summary>The size's factor where the taskbar has room for it.</summary>
    public static double Factor(TaskbarSize size) => size switch
    {
        TaskbarSize.Compact => 0.88,
        TaskbarSize.Large => 1.2,
        _ => 1,
    };

    /// <summary>
    /// The factor on a taskbar <paramref name="thickness"/> DIPs thick, for content that takes <paramref name="extent"/> DIPs
    /// across it at the standard size: the size's own, lowered until the content keeps <see cref="Margin"/> on both sides.
    /// </summary>
    public static double Factor(TaskbarSize size, double thickness, double extent)
    {
        var factor = Factor(size);
        var limit = (thickness - 2 * Margin) / extent;
        return double.IsFinite(limit) ? Math.Max(MinFactor, Math.Min(factor, limit)) : factor;
    }
}
