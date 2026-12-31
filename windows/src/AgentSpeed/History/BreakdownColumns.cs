using System.Windows;

namespace AgentSpeed.History;

/// <summary>
/// Column widths shared by the breakdown's caption row and its bars, so the numbers line up under their captions. The total
/// has a column before the output only while the bars measure it; only sources do, and their names need less room than models'.
/// </summary>
internal sealed record BreakdownColumns(GridLength Name, GridLength Total)
{
    public static BreakdownColumns Standard { get; } = new(new GridLength(168), new GridLength(0));

    public static BreakdownColumns WithTotal { get; } = new(new GridLength(140), new GridLength(64));

    public static GridLength Output { get; } = new(76);

    /// <summary>Wide enough for <c>≥NT$12,345</c> beside the output.</summary>
    public static GridLength Cost { get; } = new(88);

    public static GridLength Share { get; } = new(56);

    public static double SpeedWidth => 104;

    public bool ShowsTotal => Total.Value > 0;
}
