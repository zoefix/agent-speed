using System.Text.Json;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.MinimaxCode;

/// <summary>A step's four counts as token values (METRICS 3.2): <c>input_tokens</c>, <c>output_tokens</c>, <c>cache_read</c>, <c>cache_write</c>.</summary>
internal readonly record struct MinimaxCodeCounts(long Input, long Output, long CacheRead, long CacheWrite);

/// <summary>One element of a step's <c>tool_calls</c> that is an action (METRICS 4.24 <i>Actions</i>): never its input or result.</summary>
/// <param name="Status"><c>tool_call_status</c> when it is a number; null otherwise.</param>
internal readonly record struct MinimaxCodeToolCall(string Id, string Tool, ulong Digest, double? Status)
{
    /// <summary>Status 2 (finished) or 3 (failed): the step row is written after its tools ended.</summary>
    public bool Ended => Status is 2 or 3;

    public bool Failed => Status is 3;
}

/// <param name="RequestMs"><c>request_duration_ms</c> truncated when it is a finite number above 0 after truncation.</param>
/// <param name="DecodeMs"><c>decode_duration_ms</c> truncated when it is a finite number at least 0 after truncation.</param>
internal sealed record MinimaxCodeUsage(MinimaxCodeCounts Counts, long? RequestMs, long? DecodeMs);

internal enum MinimaxCodeRowKind : byte
{
    Other,
    User,
    Step,
    Pending,
    Review,
}

/// <summary>A message row's facts (METRICS 4.24), without text, thinking, tool inputs or result content.</summary>
/// <param name="HasToolCalls"><c>tool_calls</c> is a non-empty array.</param>
internal sealed record MinimaxCodeData(MinimaxCodeRowKind Kind, MinimaxCodeUsage? Usage, bool HasToolCalls,
    IReadOnlyList<MinimaxCodeToolCall> Actions, IReadOnlyList<MinimaxCodeAdvisor> Advisors)
{
    private const double TwoTo63 = 9_223_372_036_854_775_808d;

    private readonly record struct AdvisorResult(string Id, string Tool, Range Token);

    /// <summary>Null when the text is not exactly one JSON object (a malformed row; <c>NaN</c> included, METRICS 3.6).</summary>
    public static MinimaxCodeData? Parse(ReadOnlySpan<byte> json, string? role)
    {
        var reader = new Utf8JsonReader(json, JsonScan.Options);
        MinimaxCodeRowKind? kind = null;
        MinimaxCodeUsage? usage = null;
        var tools = false;
        List<MinimaxCodeToolCall>? actions = null;
        List<AdvisorResult>? results = null;
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            // A member named twice takes its last value, as a JSON object's last member wins.
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("kind"u8))
                {
                    reader.Read();
                    kind = reader.TokenType != JsonTokenType.String ? null
                        : role == "assistant" && reader.ValueTextEquals("advisor_review"u8) ? MinimaxCodeRowKind.Review
                        : MinimaxCodeRowKind.Other;
                    JsonScan.SkipValue(ref reader);
                }
                else if (role == "assistant" && reader.ValueTextEquals("usage"u8))
                {
                    reader.Read();
                    usage = ReadUsage(ref reader);
                }
                else if (role == "assistant" && reader.ValueTextEquals("tool_calls"u8))
                {
                    reader.Read();
                    (tools, actions, results) = ReadToolCalls(ref reader, json);
                }
                else
                {
                    reader.Read();
                    JsonScan.SkipValue(ref reader);
                }
            }

            if (reader.Read())
            {
                return null;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }

        kind ??= role switch
        {
            "user" => MinimaxCodeRowKind.User,
            "assistant" => usage is null ? MinimaxCodeRowKind.Pending : MinimaxCodeRowKind.Step,
            _ => MinimaxCodeRowKind.Other,
        };

        // Both tool_name and the row's kind or usage may come after the result. Decode only the matching strings.
        List<MinimaxCodeAdvisor>? advisors = null;
        if (results is not null && kind is MinimaxCodeRowKind.Step or MinimaxCodeRowKind.Review)
        {
            var expected = kind == MinimaxCodeRowKind.Step ? "advisor" : "advisor_review";
            foreach (var result in results)
            {
                if (result.Tool == expected && MinimaxCodeAdvisor.Parse(result.Id, json[result.Token]) is { } advisor)
                {
                    (advisors ??= []).Add(advisor);
                }
            }
        }

        return new MinimaxCodeData(kind.Value, usage, tools, kind == MinimaxCodeRowKind.Step && actions is not null ? actions : [],
            advisors is not null ? advisors : []);
    }

    private static MinimaxCodeUsage? ReadUsage(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        long input = 0, output = 0, read = 0, write = 0;
        long? request = null, decode = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("input_tokens"u8))
            {
                reader.Read();
                input = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("output_tokens"u8))
            {
                reader.Read();
                output = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cache_read"u8))
            {
                reader.Read();
                read = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cache_write"u8))
            {
                reader.Read();
                write = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("request_duration_ms"u8))
            {
                reader.Read();
                request = ReadDuration(ref reader);
            }
            else if (reader.ValueTextEquals("decode_duration_ms"u8))
            {
                reader.Read();
                decode = FiniteMs(ref reader) is { } d && d >= 0 ? d : null;
            }
            else
            {
                reader.Read();
                JsonScan.SkipValue(ref reader);
            }
        }

        return new MinimaxCodeUsage(new MinimaxCodeCounts(input, output, read, write), request, decode);
    }

    /// <summary>Only top-level tools are actions. An advisor result can also belong to a nested tool.</summary>
    private static (bool Any, List<MinimaxCodeToolCall>? Actions, List<AdvisorResult>? Results) ReadToolCalls(
        ref Utf8JsonReader reader, ReadOnlySpan<byte> json)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            JsonScan.SkipValue(ref reader);
            return (false, null, null);
        }

        var any = false;
        List<MinimaxCodeToolCall>? actions = null;
        List<AdvisorResult>? results = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            any = true;
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                JsonScan.SkipValue(ref reader);
                continue;
            }

            string? id = null, tool = null;
            Range? result = null;
            var digest = ActionDigest.Empty;
            double? status = null;
            var child = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("tool_call_id"u8))
                {
                    reader.Read();
                    id = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("tool_name"u8))
                {
                    reader.Read();
                    tool = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("tool_call_status"u8))
                {
                    reader.Read();
                    status = reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value) ? value : null;
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("tool_call_args"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        digest = ActionDigest.ReadInput(ref reader, json);
                    }
                    else
                    {
                        digest = ActionDigest.Empty;
                        JsonScan.SkipValue(ref reader);
                    }
                }
                else if (reader.ValueTextEquals("parent_tool_call_id"u8))
                {
                    reader.Read();
                    child = reader.TokenType != JsonTokenType.Null;
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("tool_call_result_data"u8))
                {
                    reader.Read();
                    result = reader.TokenType == JsonTokenType.String ? (int)reader.TokenStartIndex..(int)reader.BytesConsumed : null;
                    JsonScan.SkipValue(ref reader);
                }
                else
                {
                    reader.Read();
                    JsonScan.SkipValue(ref reader);
                }
            }

            if (id is null || tool is null)
            {
                continue;
            }

            if (!child && tool != "advisor_review")
            {
                (actions ??= []).Add(new MinimaxCodeToolCall(id, tool, digest, status));
            }

            if (tool is "advisor" or "advisor_review" && result is { } range)
            {
                (results ??= []).Add(new AdvisorResult(id, tool, range));
            }
        }

        return (any, actions, results);
    }

    internal static long? ReadDuration(ref Utf8JsonReader reader) => FiniteMs(ref reader) is { } ms && ms > 0 ? ms : null;

    /// <summary>A finite number truncated toward zero and saturated to 64 bits (METRICS 3.6); null for anything else.</summary>
    private static long? FiniteMs(ref Utf8JsonReader reader)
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
}
