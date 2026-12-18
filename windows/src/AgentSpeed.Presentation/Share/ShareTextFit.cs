using System.Globalization;
using System.Text;

namespace AgentSpeed.Presentation.Share;

/// <summary>Line breaking and truncation for card text, the way the macOS card wraps and shortens it.</summary>
public static class ShareTextFit
{
    public const string Ellipsis = "…";

    private const string NoLineStart = "，。、！？：；）」』】〉》,.!?:;)]}…·ー々ゝゞー";
    private const string NoLineEnd = "（「『【〈《([{";

    /// <summary>
    /// Wraps <paramref name="text"/> into lines no wider than <paramref name="maxWidth"/>: between words, between CJK
    /// characters (never before closing punctuation), inside a word only when it alone is too wide. With
    /// <paramref name="maxLines"/> the last line keeps what fits and ends in an ellipsis.
    /// </summary>
    public static IReadOnlyList<string> Wrap(string text, double maxWidth, Func<string, double> width, int maxLines = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(width);
        var elements = Elements(text.Trim());
        var lines = new List<string>();
        var start = 0;
        while (start < elements.Count)
        {
            if (lines.Count == maxLines - 1)
            {
                lines.Add(Tail(Join(elements, start, elements.Count).Trim(), maxWidth, width));
                return lines;
            }

            var end = start + 1;
            var lastBreak = -1;
            while (end < elements.Count && width(Join(elements, start, end + 1).TrimEnd()) <= maxWidth)
            {
                end++;
                if (CanBreak(elements, end))
                {
                    lastBreak = end;
                }
            }

            if (end < elements.Count && !CanBreak(elements, end) && lastBreak > start)
            {
                end = lastBreak;
            }

            lines.Add(Join(elements, start, end).Trim());
            start = end;
            while (start < elements.Count && elements[start] == " ")
            {
                start++;
            }
        }

        return lines;
    }

    /// <summary>The text cut at the end with an ellipsis so it fits; unchanged when it already fits.</summary>
    public static string Tail(string text, double maxWidth, Func<string, double> width)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(width);
        if (width(text) <= maxWidth)
        {
            return text;
        }

        var elements = Elements(text);
        for (var keep = elements.Count - 1; keep > 0; keep--)
        {
            var candidate = Join(elements, 0, keep).TrimEnd() + Ellipsis;
            if (width(candidate) <= maxWidth)
            {
                return candidate;
            }
        }

        return Ellipsis;
    }

    /// <summary>The text with its middle replaced by an ellipsis so it fits (<c>gpt-6…-high</c>); unchanged when it fits.</summary>
    public static string Middle(string text, double maxWidth, Func<string, double> width)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(width);
        if (width(text) <= maxWidth)
        {
            return text;
        }

        var elements = Elements(text);
        for (var keep = elements.Count - 1; keep > 0; keep--)
        {
            var head = (keep + 1) / 2;
            var candidate = Join(elements, 0, head) + Ellipsis + Join(elements, elements.Count - (keep - head), elements.Count);
            if (width(candidate) <= maxWidth)
            {
                return candidate;
            }
        }

        return Ellipsis;
    }

    private static bool CanBreak(List<string> elements, int index)
    {
        if (index <= 0 || index >= elements.Count)
        {
            return true;
        }

        var before = elements[index - 1];
        var after = elements[index];
        if (NoLineStart.Contains(after, StringComparison.Ordinal) || NoLineEnd.Contains(before, StringComparison.Ordinal))
        {
            return false;
        }

        return before == " " || IsWide(before) || IsWide(after);
    }

    private static bool IsWide(string element)
    {
        var rune = Rune.GetRuneAt(element, 0).Value;
        return rune is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF
            or >= 0x20000 and <= 0x3FFFF;
    }

    private static List<string> Elements(string text)
    {
        var list = new List<string>(text.Length);
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            list.Add(enumerator.GetTextElement());
        }

        return list;
    }

    private static string Join(List<string> elements, int start, int end) =>
        start >= end ? string.Empty : string.Concat(elements.Skip(start).Take(end - start));
}
