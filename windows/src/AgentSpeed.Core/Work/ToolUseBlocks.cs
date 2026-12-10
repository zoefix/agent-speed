using System.Text.Json;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Work;

/// <summary>
/// Anthropic-style message content as Factory Droid and Command Code write it (METRICS 6.10): <c>tool_use</c> blocks (<c>id</c>,
/// <c>name</c>, <c>input</c>) and <c>tool_result</c> blocks (<c>tool_use_id</c>, <c>is_error</c>).
/// </summary>
internal static class ToolUseBlocks
{
    /// <summary>
    /// Reads a content array (the reader is on it; it ends on its EndArray): whether it holds a <c>tool_use</c> or a
    /// <c>tool_result</c> block, and its calls (<c>input</c> only as its digest) and results. A result failed when <c>is_error</c>
    /// is <c>true</c>; without <paramref name="errorFlag"/> the format writes no such flag and every outcome is unknown.
    /// </summary>
    public static (bool ToolUse, bool ToolResult, LineTools Tools) Read(ref Utf8JsonReader reader, ReadOnlySpan<byte> line, bool errorFlag)
    {
        bool anyToolUse = false, anyToolResult = false;
        List<ToolCall>? calls = null;
        List<ToolOutcome>? outcomes = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                JsonScan.SkipValue(ref reader);
                continue;
            }

            bool toolUse = false, toolResult = false, isError = false;
            string? id = null, name = null, toolUseId = null;
            var input = ActionDigest.Empty;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("type"u8))
                {
                    reader.Read();
                    toolUse = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("tool_use"u8);
                    toolResult = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("tool_result"u8);
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("id"u8))
                {
                    reader.Read();
                    id = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("name"u8))
                {
                    reader.Read();
                    name = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("input"u8))
                {
                    reader.Read();
                    input = ActionDigest.ReadInput(ref reader, line);
                }
                else if (reader.ValueTextEquals("tool_use_id"u8))
                {
                    reader.Read();
                    toolUseId = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("is_error"u8))
                {
                    reader.Read();
                    isError = reader.TokenType == JsonTokenType.True;
                    JsonScan.SkipValue(ref reader);
                }
                else
                {
                    reader.Read();
                    JsonScan.SkipValue(ref reader);
                }
            }

            anyToolUse |= toolUse;
            anyToolResult |= toolResult;
            if (toolUse && id is not null)
            {
                (calls ??= []).Add(new ToolCall(id, name, input));
            }
            else if (toolResult && toolUseId is not null)
            {
                (outcomes ??= []).Add(new ToolOutcome(toolUseId, errorFlag ? isError : null));
            }
        }

        return (anyToolUse, anyToolResult, LineTools.Of(calls, outcomes));
    }
}
