namespace AgentSpeed.Presentation.Share;

/// <summary>The type styles of a share card (SHARE 6).</summary>
public enum ShareTextStyle
{
    Pill,
    Range,
    Eyebrow,
    Number,
    Unit,
    Exact,
    Cost,
    ChampionName,
    Title,
    Motto,
    RowName,
    RowValue,
    Amount,
    StatValue,
    StatLabel,
    Caption,
    Footer,
    Address,
    Empty,
}

public enum ShareFontWeight
{
    Regular,
    Medium,
    SemiBold,
    Bold,
    Heavy,
}

/// <param name="LineHeight">The line box the macOS reference gives the style (whole points, as SwiftUI rounds them).</param>
/// <param name="Baseline">The baseline's distance from the top of that line box.</param>
/// <param name="Display">Set in the display optical size (20 pt and above).</param>
public readonly record struct ShareTextSpec(double Size, ShareFontWeight Weight, double Tracking, double LineHeight, double Baseline,
    bool Monospaced = false, bool Display = false);

public static class ShareTextStyles
{
    public static ShareTextSpec Spec(ShareTextStyle style) => style switch
    {
        ShareTextStyle.Pill => new(12, ShareFontWeight.Bold, 0, 15, 12),
        ShareTextStyle.Range => new(12, ShareFontWeight.Medium, 0, 15, 12),
        ShareTextStyle.Eyebrow => new(10.5, ShareFontWeight.SemiBold, 1.4, 13, 10),
        ShareTextStyle.Number => new(78, ShareFontWeight.Bold, -2.6, 91, 75, Display: true),
        ShareTextStyle.Unit => new(28, ShareFontWeight.SemiBold, 0, 33, 27, Display: true),
        ShareTextStyle.Exact => new(11.5, ShareFontWeight.Medium, 0, 14, 11),
        ShareTextStyle.Cost => new(14.5, ShareFontWeight.SemiBold, 0, 18, 14),
        ShareTextStyle.ChampionName => new(14.5, ShareFontWeight.SemiBold, 0, 18, 14),
        ShareTextStyle.Title => new(24, ShareFontWeight.Heavy, 0.2, 28, 23, Display: true),
        ShareTextStyle.Motto => new(12.5, ShareFontWeight.Regular, 0, 15, 12),
        ShareTextStyle.RowName => new(12.5, ShareFontWeight.Medium, 0, 15, 12),
        ShareTextStyle.RowValue => new(12.5, ShareFontWeight.SemiBold, 0, 15, 12),
        ShareTextStyle.Amount => new(10, ShareFontWeight.Medium, 0, 13, 10),
        ShareTextStyle.StatValue => new(15.5, ShareFontWeight.SemiBold, 0, 19, 15),
        ShareTextStyle.StatLabel => new(10, ShareFontWeight.Medium, 0, 13, 10),
        ShareTextStyle.Caption => new(8.5, ShareFontWeight.Medium, 0, 10, 8),
        ShareTextStyle.Footer => new(10.5, ShareFontWeight.Medium, 0, 13, 10),
        ShareTextStyle.Address => new(10.5, ShareFontWeight.Medium, 0, 13, 10, Monospaced: true),
        _ => new(26, ShareFontWeight.SemiBold, 0, 30, 25, Display: true),
    };
}

/// <summary>Measures card text in the fonts the renderer draws with.</summary>
public interface IShareTextMeasure
{
    /// <summary>The advance width of <paramref name="text"/> at the style's size times <paramref name="scale"/>, tracking included.</summary>
    double Width(ShareTextStyle style, string text, double scale = 1);
}
