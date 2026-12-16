using System.Runtime.InteropServices;
using System.Text.Json;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.QianwenGo;

internal enum EventKind : byte { Ignore, Session, Start, Reasoning, Message, Usage, Tool, Result, End, Malformed }

/// <summary>
/// One event in the v2 thread log. Only the outer payload.item is a new event. History replacement
/// snapshots can contain an entire conversation. Do not descend into them or keep any message content.
/// </summary>
internal readonly record struct QianwenGoLine(
    EventKind Kind, long Time = 0, string? Turn = null, string? Model = null, string? Cwd = null,
    string? Effort = null, string? ResponseId = null, TokenCounts Tokens = default, long? Latency = null,
    bool HasTools = false, ToolCall? Call = null, ToolOutcome? Result = null,
    string? ItemId = null, int Weight = 0, long? ReasoningTokens = null)
{
    public static QianwenGoLine Read(ReadOnlySpan<byte> line)
    {
        if (JsonScan.IsBlank(line))
        {
            return default;
        }

        if (!System.Text.Unicode.Utf8.IsValid(line))
        {
            return new(EventKind.Malformed);
        }

        try
        {
            var reader = new Utf8JsonReader(line.StartsWith("\uFEFF"u8) ? line[3..] : line, JsonScan.Options);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (reader.Read() || root.ValueKind != JsonValueKind.Object)
            {
                return new(EventKind.Malformed);
            }

            if (Ordinal(root, "schemaVersion") != 2 || Timestamp(root, "timestamp") is not { } time
                || !Child(root, "payload", out var payload))
            {
                return default;
            }

            var turn = Text(root, "turnId");
            switch (Text(root, "type"))
            {
                case "session_meta" when Child(payload, "session", out var session):
                    return new(EventKind.Session, time, Model: Text(session, "model"), Cwd: Text(session, "cwd"),
                        Effort: Text(session, "effort"));
                case "turn_started":
                    return new(EventKind.Start, Timestamp(payload, "createdAt") ?? time, turn, Text(payload, "model"));
                case "turn_completed":
                    return new(EventKind.End, Timestamp(payload, "finishedAt") ?? time, turn);
                case "canonical_item" when Child(payload, "item", out var item):
                    return ReadItem(item, turn ?? Text(item, "turnId"), time);
                default:
                    return default;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return new(EventKind.Malformed);
        }
    }

    private static QianwenGoLine ReadItem(JsonElement item, string? turn, long time)
    {
        var end = Timestamp(item, "finishedAt") ?? time;
        var kind = Text(item, "kind");
        switch (kind)
        {
            case "reasoning":
            case "message" when Text(item, "role") == "assistant":
                return new(kind == "reasoning" ? EventKind.Reasoning : EventKind.Message, end, turn,
                    ResponseId: CallIdOf(item), ItemId: Text(item, "id"), Weight: QianwenGoReasoning.TextWeight(item, "text"));
            case "usage" when Text(item, "usageSource") == "provider" && Child(item, "usage", out var usage):
                // item.id and turnSeq both restart at zero on a new prompt. llmId identifies a single model call.
                var id = CallIdOf(item);
                var read = Count(usage, "cache_read_input_tokens");
                var write = Count(usage, "cache_creation_input_tokens");
                var input = JsonScan.SaturatingAdd(Count(usage, "input_tokens"), JsonScan.SaturatingAdd(read, write));
                var tokens = new TokenCounts(input, read, write, Count(usage, "output_tokens"));
                return new(EventKind.Usage, end, turn, Text(item, "model"), ResponseId: id, Tokens: tokens,
                    Latency: Ordinal(item, "first_content_ms"), HasTools: Text(item, "stopReason") == "tool_use",
                    ReasoningTokens: ReasoningCount(usage));
            case "tool-call" when Text(item, "callId") is { } callId && Ordinal(item, "revision") is null or 0:
                var digest = ActionDigest.Empty;
                var weight = QianwenGoReasoning.TextWeight(item, "toolName");
                if (item.TryGetProperty("input", out var inputValue))
                {
                    var raw = JsonMarshal.GetRawUtf8Value(inputValue);
                    var reader = new Utf8JsonReader(raw, JsonScan.Options);
                    reader.Read();
                    digest = ActionDigest.ReadInput(ref reader, raw);
                    weight += QianwenGoReasoning.Weight(raw);
                }

                return new(EventKind.Tool, Timestamp(item, "createdAt") ?? time, turn,
                    Call: new ToolCall(callId, Text(item, "toolName"), digest),
                    ResponseId: CallIdOf(item), ItemId: callId, Weight: weight);
            case "tool-output" when Text(item, "callId") is { } resultId:
                bool? failed = item.TryGetProperty("isError", out var error) && error.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? error.GetBoolean() : null;
                return new(EventKind.Result, end, turn, Result: new ToolOutcome(resultId, failed));
            default:
                return default;
        }
    }

    private static string? CallIdOf(JsonElement item) => Text(item, "llmId") ?? Text(item, "reqId");

    // An explicit zero is authoritative. Only a missing breakdown permits allocation by length.
    private static long? ReasoningCount(JsonElement usage)
    {
        static long? Breakdown(JsonElement obj) => Ordinal(obj, "reasoning_tokens") ?? Ordinal(obj, "thinking_tokens");

        return Breakdown(usage)
            ?? (Child(usage, "output_tokens_details", out var output) ? Breakdown(output) : null)
            ?? (Child(usage, "completion_tokens_details", out var completion) ? Breakdown(completion) : null);
    }

    private static bool Child(JsonElement parent, string name, out JsonElement value) =>
        parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text ? text : null;

    private static long? Ordinal(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var n) && n >= 0 ? n : null;

    private static long? Timestamp(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var reader = new Utf8JsonReader(JsonMarshal.GetRawUtf8Value(value));
        return reader.Read() && JsonScan.TryReadTimestamp(ref reader, out var time) ? time : null;
    }

    private static long Count(JsonElement usage, string name)
    {
        if (!usage.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return 0;
        }

        var reader = new Utf8JsonReader(JsonMarshal.GetRawUtf8Value(value));
        reader.Read();
        return JsonScan.ReadCount(ref reader);
    }
}
