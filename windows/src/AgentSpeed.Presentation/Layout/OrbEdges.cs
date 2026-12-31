namespace AgentSpeed.Presentation.Layout;

/// <summary>The work-area edges in the settings file (DESIGN 2b <c>tuckEdge</c>) and in the order that breaks ties.</summary>
public static class OrbEdges
{
    /// <summary>Left and right come before top and bottom.</summary>
    public static IReadOnlyList<OrbEdge> All { get; } = [OrbEdge.Left, OrbEdge.Right, OrbEdge.Top, OrbEdge.Bottom];

    /// <summary>The left and the right edge run vertically.</summary>
    public static bool IsVertical(OrbEdge edge) => edge is OrbEdge.Left or OrbEdge.Right;

    public static string Key(OrbEdge edge) => edge switch
    {
        OrbEdge.Left => "left",
        OrbEdge.Right => "right",
        OrbEdge.Top => "top",
        _ => "bottom",
    };

    /// <summary>Null for any other text, for example one a newer version wrote.</summary>
    public static OrbEdge? Parse(string? key) => key switch
    {
        "left" => OrbEdge.Left,
        "right" => OrbEdge.Right,
        "top" => OrbEdge.Top,
        "bottom" => OrbEdge.Bottom,
        _ => null,
    };
}
