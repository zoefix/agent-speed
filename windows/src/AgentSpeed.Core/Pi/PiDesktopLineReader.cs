using System.Runtime.InteropServices;
using System.Text.Json;
using AgentSpeed.Core.Harnesses;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.Pi;

/// <summary>
/// Pure, thread-safe extraction of <see cref="PiDesktopRow"/> (METRICS 4.13 <i>PI-Desktop</i>), its times included. A repeated member
/// takes its last value, as with Python's <c>json.loads</c>; a value of another type than expected counts as absent.
/// </summary>
internal static class PiDesktopLineReader
{
    private const string KeyPrefix = "pi-desktop:";
    private const double TwoTo63 = 9_223_372_036_854_775_808.0;

    private static readonly PiDesktopRow Ignored = new();

    /// <summary>The header when <paramref name="line"/> makes its file a PI-Desktop transcript, as the file's first line does; else null.</summary>
    public static PiDesktopRow? ReadHeader(ReadOnlySpan<byte> line) =>
        Read(line).Row is { Kind: PiDesktopRowKind.Header } header ? header : null;

    public static PiLine Read(ReadOnlySpan<byte> line)
    {
        if (JsonScan.IsBlank(line))
        {
            return new PiLine { Status = LineStatus.Blank };
        }

        // Like json.loads on the line's bytes: invalid UTF-8 anywhere makes it malformed; a leading BOM is accepted.
        if (!System.Text.Unicode.Utf8.IsValid(line))
        {
            return Malformed();
        }

        try
        {
            var reader = new Utf8JsonReader(line.StartsWith("\uFEFF"u8) ? line[3..] : line, JsonScan.Options);
            using var document = JsonDocument.ParseValue(ref reader);
            return reader.Read() || document.RootElement.ValueKind != JsonValueKind.Object
                ? Malformed()
                : new PiLine { Row = Row(document.RootElement) };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return Malformed();
        }
    }

    private static PiLine Malformed() => new() { Status = LineStatus.Malformed };

    private static PiDesktopRow Row(JsonElement root)
    {
        var type = HarnessJson.String(root, "type");
        var created = Timestamp(HarnessJson.Get(root, "createdAt"));
        if (type == "storage" || (type == "session" && AnyString(root, "sessionId") is not null))
        {
            return new PiDesktopRow { Kind = PiDesktopRowKind.Header, CreatedMs = type == "session" ? created : null };
        }

        if (type is not ("message" or "compaction") || AnyString(root, "id") is not { } id || created is not { } at)
        {
            return Ignored;
        }

        if (type == "compaction")
        {
            var summary = new PiDesktopCall(KeyPrefix + id, HarnessJson.String(root, "modelId"), CompactionTokens(HarnessJson.Get(root, "usage")));
            return new PiDesktopRow
            {
                Kind = PiDesktopRowKind.Compaction, Id = id, CreatedMs = at, EndMs = at, SideCalls = summary.HasUsage ? [summary] : [],
            };
        }

        var meta = HarnessJson.Get(root, "meta");
        var lane = HarnessJson.String(meta, "parentToolCallId") ?? PiDesktopLanes.Own;
        var nested = HarnessJson.String(meta, "nestedParentToolCallId") is not null;
        return HarnessJson.String(root, "role") switch
        {
            "assistant" => Assistant(id, at, lane, nested, meta),
            "tool" => Tool(root, id, at, lane, nested),
            var role => new PiDesktopRow
            {
                Kind = role == "user" ? PiDesktopRowKind.User : PiDesktopRowKind.Message, Id = id, CreatedMs = at, EndMs = at, Lane = lane, Nested = nested,
            },
        };
    }

    /// <summary>
    /// <c>createdAt</c> is when the stream opened, after the provider's first response, so the durations beside it place the request:
    /// it ended after the shorter of the stream and the whole request, and began a whole request before that.
    /// </summary>
    private static PiDesktopRow Assistant(string id, long at, string lane, bool nested, JsonElement meta)
    {
        var status = HarnessJson.String(meta, "status");
        if (status == "streaming")
        {
            return new PiDesktopRow { Kind = PiDesktopRowKind.Streaming, Id = id, CreatedMs = at, EndMs = at, Lane = lane, Nested = nested };
        }

        var calls = CallsOf(HarnessJson.Get(meta, "usage"));
        var timing = calls.Count == 1 ? HarnessJson.Get(calls[0], "modelCall") : default;
        var measured = Duration(HarnessJson.Get(timing, "durationMs"));
        var whole = measured ?? Duration(HarnessJson.Get(meta, "responseDurationMs"));
        var stream = Duration(HarnessJson.Get(meta, "modelStreamDurationMs"));
        var end = Later(at, whole is { } request && stream is { } streamed ? Math.Min(request, streamed) : whole ?? stream ?? 0);
        long? start = whole is { } length ? Earlier(end, length) : null;
        var first = measured is { } limit && Duration(HarnessJson.Get(timing, "firstTokenMs")) is { } token && token <= limit ? start + token : null;

        // A rollup of several calls has one time for all of them, so it times none.
        var timed = calls.Count == 1 && StopReason(calls[0], status) is not ("error" or "aborted" or "deferred" or "pending");
        var model = HarnessJson.String(meta, "modelId");
        return new PiDesktopRow
        {
            Kind = PiDesktopRowKind.Assistant, Id = id, CreatedMs = at, EndMs = end, Lane = lane, Nested = nested,
            Calls = [.. calls.Select(call => new PiDesktopCall(
                KeyPrefix + (HarnessJson.String(call, "operationId") ?? id), HarnessJson.String(call, "modelId") ?? model, Tokens(call),
                timed ? start : null, timed ? first : null))],
            AsksForTools = StopReason(calls.Count > 0 ? calls[^1] : default, status) == "toolUse",
        };
    }

    private static PiDesktopRow Tool(JsonElement root, string id, long at, string lane, bool nested)
    {
        var block = ToolBlock(HarnessJson.Get(root, "blocks"));
        var completed = Timestamp(HarnessJson.Get(block, "completedAt"));
        var took = Duration(HarnessJson.Get(block, "durationMs"));
        var details = HarnessJson.Get(HarnessJson.Get(block, "result"), "details");
        var (callId, name) = (AnyString(block, "callId"), AnyString(block, "name"));
        var own = lane.Length == 0 && !nested;

        // A row with neither time is a note PI-Desktop adds about background work, not a call.
        var isCall = own && callId is not null && (completed is not null || took is not null);
        return new PiDesktopRow
        {
            Kind = PiDesktopRowKind.Tool, Id = id, CreatedMs = at, EndMs = completed ?? Later(at, took ?? 0), Lane = lane, Nested = nested,
            SideCalls = ImageCalls(HarnessJson.Get(details, "operations")),
            Task = own && name == "Task" && callId is { Length: > 0 } task && AnyString(details, "status") is { } status
                ? new PiDesktopTask(task, status == "running")
                : null,
            Action = isCall
                ? (new ToolCall(callId!, name, Digest(HarnessJson.Get(block, "args"))), new ToolOutcome(callId!, IsTrue(root, "isError")
                    || IsTrue(block, "isError") || HarnessJson.String(block, "status") is "error" or "denied"))
                : null,
        };
    }

    /// <summary>A rollup's operations that have an id, whose own numbers are then not used; else the usage itself.</summary>
    private static List<JsonElement> CallsOf(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var operations = HarnessJson.Get(usage, "operations");
        List<JsonElement> named = operations.ValueKind == JsonValueKind.Array
            ? [.. operations.EnumerateArray().Where(operation => HarnessJson.String(operation, "operationId") is not null)]
            : [];
        return named.Count > 0 ? named : [usage];
    }

    /// <summary>The image requests a tool made itself: the operations whose <c>usage</c> has an id and tokens.</summary>
    private static PiDesktopCall[] ImageCalls(JsonElement operations)
    {
        if (operations.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var calls = new List<PiDesktopCall>();
        foreach (var operation in operations.EnumerateArray())
        {
            var usage = HarnessJson.Get(operation, "usage");
            if (HarnessJson.String(usage, "operationId") is { } id
                && new PiDesktopCall(KeyPrefix + id, HarnessJson.String(usage, "modelId"), Tokens(usage)) is { HasUsage: true } call)
            {
                calls.Add(call);
            }
        }

        return [.. calls];
    }

    private static JsonElement ToolBlock(JsonElement blocks)
    {
        if (blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in blocks.EnumerateArray())
            {
                if (HarnessJson.String(block, "type") == "tool_call")
                {
                    return block;
                }
            }
        }

        return default;
    }

    /// <summary>The call's own reason, else a failed row's status; null when unknown.</summary>
    private static string? StopReason(JsonElement call, string? status) =>
        AnyString(HarnessJson.Get(call, "modelCall"), "stopReason") ?? (status is "error" or "aborted" ? status : null);

    /// <summary><c>inputTokens</c> is uncached input only, <c>outputTokens</c> includes reasoning.</summary>
    private static TokenCounts Tokens(JsonElement usage) => Tokens(
        HarnessJson.Count(usage, "inputTokens"), HarnessJson.Count(usage, "cacheReadTokens"), HarnessJson.Count(usage, "cacheWriteTokens"),
        HarnessJson.Count(usage, "outputTokens"), HarnessJson.Count(usage, "reasoningTokens"), 0);

    /// <summary>A compaction's summary call has Pi's own field names.</summary>
    private static TokenCounts CompactionTokens(JsonElement usage) => Tokens(
        HarnessJson.Count(usage, "input"), HarnessJson.Count(usage, "cacheRead"), HarnessJson.Count(usage, "cacheWrite"),
        HarnessJson.Count(usage, "output"), HarnessJson.Count(usage, "reasoning"), HarnessJson.Count(usage, "cacheWrite1h"));

    private static TokenCounts Tokens(long fresh, long read, long write, long output, long reasoning, long write1h) => new(
        JsonScan.SaturatingAdd(JsonScan.SaturatingAdd(fresh, read), write), read, write, output, reasoning, Math.Min(write1h, write));

    /// <summary>The digest of the call's input exactly as the line stores it (METRICS 6.10).</summary>
    private static ulong Digest(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Undefined)
        {
            return ActionDigest.Empty;
        }

        var raw = JsonMarshal.GetRawUtf8Value(args);
        var reader = new Utf8JsonReader(raw, JsonScan.Options);
        reader.Read();
        return ActionDigest.ReadInput(ref reader, raw);
    }

    /// <summary>A string member, an empty one included.</summary>
    private static string? AnyString(JsonElement parent, string name) =>
        HarnessJson.Get(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool IsTrue(JsonElement parent, string name) => HarnessJson.Get(parent, name).ValueKind == JsonValueKind.True;

    private static long? Timestamp(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var reader = new Utf8JsonReader(JsonMarshal.GetRawUtf8Value(value));
        return reader.Read() && JsonScan.TryReadTimestamp(ref reader, out var ms) ? ms : null;
    }

    /// <summary>A finite number of at least 0 in whole milliseconds (METRICS 3.6).</summary>
    private static long? Duration(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        if (value.TryGetInt64(out var whole))
        {
            return whole >= 0 ? whole : null;
        }

        return value.TryGetDouble(out var real) && double.IsFinite(real) && real >= 0
            ? (real >= TwoTo63 ? long.MaxValue : (long)real)
            : null;
    }

    private static long Later(long at, long ms) => at > 0 && ms > long.MaxValue - at ? long.MaxValue : at + ms;

    private static long Earlier(long at, long ms) => at < 0 && ms > at - long.MinValue ? long.MinValue : at - ms;
}
