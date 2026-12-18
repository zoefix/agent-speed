namespace AgentSpeed.Presentation.Share;

/// <summary>The cards the share window makes (SHARE 1): one calendar period, or the whole career.</summary>
public enum ShareKind
{
    Day,
    Week,
    Month,
    Year,
    Career,
}

public static class ShareKinds
{
    public static IReadOnlyList<ShareKind> All { get; } = [ShareKind.Day, ShareKind.Week, ShareKind.Month, ShareKind.Year, ShareKind.Career];

    /// <summary><c>day</c>, <c>week</c>, <c>month</c>, <c>year</c>, <c>career</c>: the stored and the string-key form.</summary>
    public static string Key(ShareKind kind) => kind switch
    {
        ShareKind.Day => "day",
        ShareKind.Month => "month",
        ShareKind.Year => "year",
        ShareKind.Career => "career",
        _ => "week",
    };

    public static ShareKind? Parse(string? key) => key switch
    {
        "day" => ShareKind.Day,
        "week" => ShareKind.Week,
        "month" => ShareKind.Month,
        "year" => ShareKind.Year,
        "career" => ShareKind.Career,
        _ => null,
    };

    /// <summary><c>share.kind.week</c></summary>
    public static string TitleKey(ShareKind kind) => "share.kind." + Key(kind);
}
