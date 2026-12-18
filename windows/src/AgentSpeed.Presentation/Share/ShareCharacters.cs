using AgentSpeed.Presentation.Characters;

namespace AgentSpeed.Presentation.Share;

/// <summary>Which character a card shows (SHARE 4).</summary>
public static class ShareCharacters
{
    /// <summary>
    /// The vendors to try, in order: by model cost then output, then the champion's source vendor; empty for an empty
    /// report. The app takes the first one with an installed (or downloadable, not set aside) character.
    /// </summary>
    public static IReadOnlyList<string> VendorOrder(ShareReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.IsEmpty)
        {
            return [];
        }

        var vendors = report.Vendors.Select(v => v.Vendor).ToList();
        if (report.Champion is { } champion && CharacterVendors.Fallback(champion) is { } fallback && !vendors.Contains(fallback))
        {
            vendors.Add(fallback);
        }

        return vendors;
    }
}
