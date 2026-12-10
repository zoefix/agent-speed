using System.Globalization;

namespace AgentSpeed.Core.Tests;

/// <summary>Builders for synthetic Command Code transcript lines (METRICS 4.22), in the order Command Code 1.96 writes their keys.</summary>
internal static class CommandCodeLines
{
    public const string Cwd = "/Users/me/projects/atlas";

    public static string Header(long ms, string version = "3", string cwd = Cwd) =>
        $$"""{"type":"session","version":{{version}},"id":"0a4b6c8d-1e2f-4a5b-8c7d-9e0f1a2b3c4d","timestamp":"{{Ts.Iso(ms)}}","cwd":"{{cwd}}"}""";

    /// <summary>A prompt, steering or follow-up message; without <paramref name="createdMs"/> a run's error note.</summary>
    public static string User(long ms, string id, long? createdMs, string source = "user") =>
        Message(ms, id, "user", """[{"type":"text","text":"(prompt)"}]""", Meta(source, createdMs));

    public static string Response(long ms, string id, long createdMs, string? usage, string? model = "claude-sonnet-5-5",
        string? effort = null, params string[] toolCalls) =>
        Message(ms, id, "assistant", "[" + string.Join(',', toolCalls.Select(ToolUse).Prepend("""{"type":"text","text":"(answer)"}""")) + "]",
            Meta("model", createdMs))[..^1]
        + (usage is null ? string.Empty : ",\"usage\":" + usage)
        + (model is null ? string.Empty : ",\"model\":\"" + model + "\"")
        + (effort is null ? string.Empty : ",\"effort\":\"" + effort + "\"")
        + "}";

    public static string ToolResults(long ms, string id, params string[] callIds) =>
        Message(ms, id, "user", "[" + string.Join(',', callIds.Select(ToolResult)) + "]", Meta("tool", null));

    public static string Entry(long ms, string id, string type, string fields = "") =>
        $$"""{"type":"{{type}}","id":"{{id}}","parentId":null,"timestamp":"{{Ts.Iso(ms)}}""" + "\"" + fields + "}";

    public static string Usage(long input, long output, long cacheRead = 0, long cacheWrite = 0, long? cacheWrite1h = null) =>
        $$"""{"inputTokens":{{N(input)}},"outputTokens":{{N(output)}},"cacheReadTokens":{{N(cacheRead)}},"cacheWriteTokens":{{N(cacheWrite)}}"""
        + (cacheWrite1h is { } h ? ",\"cacheWriteTokens1h\":" + N(h) : string.Empty) + "}";

    private static string Message(long ms, string id, string role, string content, string meta) =>
        $$"""{"type":"message","id":"{{id}}","parentId":null,"timestamp":"{{Ts.Iso(ms)}}","message":{"role":"{{role}}","content":{{content}},"meta":{{meta}}""" + "}}";

    private static string Meta(string source, long? createdMs) =>
        "{\"source\":\"" + source + "\"" + (createdMs is { } created ? ",\"createdAt\":" + N(created) : string.Empty) + "}";

    private static string ToolUse(string callId) =>
        $$"""{"type":"tool_use","id":"{{callId}}","name":"shell_command","input":{"command":"ls"}""" + "}";

    private static string ToolResult(string callId) =>
        $$"""{"type":"tool_result","tool_use_id":"{{callId}}","is_error":true,"content":[{"type":"text","text":"(output)"}]}""";

    private static string N(long value) => value.ToString(CultureInfo.InvariantCulture);
}
