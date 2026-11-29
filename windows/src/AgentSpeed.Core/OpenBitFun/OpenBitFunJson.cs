using System.Text;
using System.Text.Json;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary>
/// A JSON value compared the way the reference compares parsed values: an absent member and <c>null</c> are one value,
/// strings by their text, numbers and literals by their text.
/// </summary>
internal readonly record struct JsonKey(JsonTokenType Kind, string Text)
{
    public bool IsString => Kind == JsonTokenType.String;

    public bool IsText(string? text) => IsString && text is not null && string.Equals(Text, text, StringComparison.Ordinal);

    public static JsonKey Of(string text) => new(JsonTokenType.String, text);
}

/// <summary>
/// Reads the values of OpenBitFun's JSON documents (METRICS 4.21) from a <see cref="Utf8JsonReader"/> positioned on the value:
/// strict documents only (3.6), a later duplicate member replacing an earlier one.
/// </summary>
internal static class OpenBitFunJson
{
    private const double TwoTo63 = 9_223_372_036_854_775_808d;

    public delegate void MemberReader(ref Utf8JsonReader reader);

    /// <summary>
    /// Feeds every member of the root object to <paramref name="member"/> (the reader on the member's value); false when the
    /// bytes are not valid UTF-8 holding exactly one JSON object.
    /// </summary>
    public static bool Document(ReadOnlySpan<byte> json, MemberReader member)
    {
        if (!System.Text.Unicode.Utf8.IsValid(json))
        {
            return false;
        }

        var reader = new Utf8JsonReader(json, JsonScan.Options);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            Members(ref reader, member);
            return reader.TokenType == JsonTokenType.EndObject && !reader.Read();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Feeds every member of the object the reader is on (at its <c>{</c>) to <paramref name="member"/>; ends on its <c>}</c>.</summary>
    public static void Members(ref Utf8JsonReader reader, MemberReader member)
    {
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var depth = reader.CurrentDepth;
            member(ref reader);
            if (reader.CurrentDepth > depth || reader.TokenType == JsonTokenType.PropertyName)
            {
                // The member reader did not consume its value.
                throw new InvalidOperationException("member value not consumed");
            }
        }
    }

    /// <summary>Moves from a property name onto its value.</summary>
    public static void Value(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            throw new JsonException();
        }
    }

    /// <summary>Skips the value of the current property name.</summary>
    public static void Skip(ref Utf8JsonReader reader)
    {
        Value(ref reader);
        JsonScan.SkipValue(ref reader);
    }

    /// <summary>A string as written (an empty one included); null for any other value.</summary>
    public static string? Text(ref Utf8JsonReader reader) => JsonScan.ReadToken(ref reader);

    /// <summary>The value as a <see cref="JsonKey"/>; objects and arrays compare by kind only.</summary>
    public static JsonKey Key(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return JsonKey.Of(reader.GetString()!);
            case JsonTokenType.Null:
                return default;
            case JsonTokenType.StartObject or JsonTokenType.StartArray:
                var kind = reader.TokenType;
                reader.Skip();
                return new JsonKey(kind, string.Empty);
            default:
                return new JsonKey(reader.TokenType, Encoding.UTF8.GetString(reader.ValueSpan));
        }
    }

    /// <summary>
    /// An integer literal (no fraction, no exponent) as its text, so equality is exact at any size; <c>-0</c> is <c>0</c>.
    /// Null for any other value.
    /// </summary>
    public static string? Integer(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        var span = reader.ValueSpan;
        if (span.IndexOfAny(".eE"u8) >= 0)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(span);
        return text == "-0" ? "0" : text;
    }

    /// <summary>A positive integer literal (≥ 1).</summary>
    public static bool IsPositive(string? integer) => integer is { Length: > 0 } && integer[0] != '-' && integer != "0";

    /// <summary>A token counter (METRICS 3.2): anything but a number is 0.</summary>
    public static long Count(ref Utf8JsonReader reader) => JsonScan.ReadCount(ref reader);

    /// <summary>A finite number truncated toward zero and saturated to 64 bits (METRICS 3.6); null for anything else.</summary>
    public static long? FiniteMs(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        if (reader.TryGetInt64(out var exact))
        {
            return exact;
        }

        if (!reader.TryGetDouble(out var value) || !double.IsFinite(value))
        {
            return null;
        }

        return value >= TwoTo63 ? long.MaxValue : value <= -TwoTo63 ? long.MinValue : (long)Math.Truncate(value);
    }

    /// <summary><c>version == 1</c>: a number equal to one (<c>1.0</c> included); <c>true</c> is no number.</summary>
    public static bool IsOne(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            JsonScan.SkipValue(ref reader);
            return false;
        }

        return reader.TryGetDouble(out var value) && value == 1d;
    }

    /// <summary>A timestamp string of METRICS 3.1 as Unix ms.</summary>
    public static long? Timestamp(string? text)
    {
        if (text is null || text.Length > Rfc3339.MaxLength)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[Rfc3339.MaxLength * 4];
        var written = Encoding.UTF8.GetBytes(text, bytes);
        return Rfc3339.TryParseUnixMs(bytes[..written], out var ms) ? ms : null;
    }

    /// <summary>Not a string, or empty or white space only, white space as Python's <c>str.isspace()</c> (METRICS 4.9 <i>Blank</i>).</summary>
    public static bool IsBlank(string? value) => value is null || value.AsSpan().IndexOfAnyExcept(WhiteSpace) < 0;

    /// <summary>A string trimmed of Python's white space; null when blank.</summary>
    public static string? Trimmed(string? value)
    {
        var span = value.AsSpan();
        var start = span.IndexOfAnyExcept(WhiteSpace);
        return value is null || start < 0 ? null : span[start..(span.LastIndexOfAnyExcept(WhiteSpace) + 1)].ToString();
    }

    private static readonly System.Buffers.SearchValues<char> WhiteSpace = System.Buffers.SearchValues.Create(
        [.. Enumerable.Range(0, char.MaxValue + 1).Select(c => (char)c).Where(WorkBuddy.WorkBuddyLineReader.IsWhiteSpace)]);

    /// <summary><paramref name="value"/> clamped to 64 bits.</summary>
    public static long Saturate(Int128 value) =>
        value > long.MaxValue ? long.MaxValue : value < long.MinValue ? long.MinValue : (long)value;
}
