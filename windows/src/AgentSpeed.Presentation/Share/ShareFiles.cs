using System.Globalization;
using System.Text;
using AgentSpeed.Core;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Share;

/// <summary>The suggested name of an exported card (SHARE 7).</summary>
public static class ShareFiles
{
    public const int MaxNameLength = 120;
    public const string FallbackName = "Agent Speed";

    /// <summary>
    /// A name every file system takes: path separators, reserved punctuation, control and format characters and line
    /// breaks become <c>-</c>; spaces and dots are trimmed from both ends; at most 120 characters.
    /// </summary>
    public static string SafeFileName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
        {
            if (IsBanned(rune))
            {
                builder.Append('-');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        var cleaned = Trim(builder.ToString());
        if (cleaned.Length == 0)
        {
            cleaned = FallbackName;
        }

        return Prefix(cleaned, MaxNameLength);
    }

    /// <summary>
    /// <c>Agent Speed 週報 2026-12-13.png</c>: the kind (or a per-agent career card's agent), then the period's first day
    /// (a career's last day).
    /// </summary>
    public static string FileName(ShareReport report, ShareKind kind, SourceKind? careerSource, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(loc);
        var range = report.Period.Range;
        var stamp = HistoryRanges.FormatDay(kind == ShareKind.Career ? range.End : range.Start);
        var label = kind == ShareKind.Career && careerSource is { } source ? loc[DisplayText.SourceKey(source)] : ShareCardText.KindText(report, loc);
        return SafeFileName(loc.Format("share.file", label, stamp)) + ".png";
    }

    private static bool IsBanned(Rune rune)
    {
        if (rune.Value is '/' or '\\' or ':' or '?' or '%' or '*' or '|' or '"' or '<' or '>' or 0x85 or 0x2028 or 0x2029)
        {
            return true;
        }

        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format;
    }

    private static string Trim(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsTrimmed(text[start]))
        {
            start++;
        }

        while (end > start && IsTrimmed(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    private static bool IsTrimmed(char c) => c is '.' or '\t' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary>The first <paramref name="count"/> user-perceived characters, never splitting one.</summary>
    private static string Prefix(string text, int count)
    {
        var length = 0;
        for (var i = 0; i < count && length < text.Length; i++)
        {
            length += StringInfo.GetNextTextElementLength(text.AsSpan(length));
        }

        return text[..length];
    }
}
