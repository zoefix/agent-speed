using System.Text.Json;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.CommandCode;

/// <summary>
/// Pure, thread-safe extraction of <see cref="CommandCodeLine"/> (METRICS 4.22). Duplicate keys resolve like Python's
/// <c>json.loads</c>: the last occurrence wins.
/// </summary>
internal static class CommandCodeLineReader
{
    private const double TwoTo63 = 9_223_372_036_854_775_808.0;

    public static CommandCodeLine Read(ReadOnlySpan<byte> line)
    {
        if (JsonScan.IsBlank(line))
        {
            return new CommandCodeLine { Status = LineStatus.Blank };
        }

        // Like json.loads on the line's bytes: invalid UTF-8 anywhere makes it malformed; a leading BOM is accepted.
        if (!System.Text.Unicode.Utf8.IsValid(line))
        {
            return Malformed();
        }

        if (line.StartsWith("﻿"u8))
        {
            line = line[3..];
        }

        var result = default(CommandCodeLine);
        var type = CommandCodeEntryKind.Other;
        Message? message = null;
        try
        {
            var reader = new Utf8JsonReader(line, JsonScan.Options);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return Malformed();
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("type"u8))
                {
                    reader.Read();
                    type = reader.TokenType != JsonTokenType.String ? CommandCodeEntryKind.Other
                        : reader.ValueTextEquals("session"u8) ? CommandCodeEntryKind.Session
                        : reader.ValueTextEquals("message"u8) ? CommandCodeEntryKind.Message
                        : reader.ValueTextEquals("effort_change"u8) ? CommandCodeEntryKind.EffortChange
                        : reader.ValueTextEquals("model_change"u8) ? CommandCodeEntryKind.ModelChange
                        : CommandCodeEntryKind.Other;
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("id"u8))
                {
                    reader.Read();
                    result.Id = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("timestamp"u8))
                {
                    reader.Read();
                    result.TimestampMs = JsonScan.TryReadTimestamp(ref reader, out var ms) ? ms : null;
                }
                else if (reader.ValueTextEquals("version"u8))
                {
                    reader.Read();
                    result.Supported = reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var version) && version == 3;
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("cwd"u8))
                {
                    reader.Read();
                    result.Cwd = JsonScan.ReadToken(ref reader);
                }
                else if (reader.ValueTextEquals("message"u8))
                {
                    reader.Read();
                    message = reader.TokenType == JsonTokenType.StartObject ? ReadMessage(ref reader, line) : null;
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("usage"u8))
                {
                    reader.Read();
                    result.Tokens = reader.TokenType == JsonTokenType.StartObject ? ReadUsage(ref reader) : null;
                    JsonScan.SkipValue(ref reader);
                }
                else if (reader.ValueTextEquals("model"u8))
                {
                    reader.Read();
                    result.Model = JsonScan.ReadString(ref reader);
                }
                else if (reader.ValueTextEquals("effort"u8))
                {
                    reader.Read();
                    result.Effort = JsonScan.ReadToken(ref reader);
                }
                else
                {
                    reader.Read();
                    JsonScan.SkipValue(ref reader);
                }
            }

            if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                return Malformed();
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return Malformed();
        }

        result.Kind = type == CommandCodeEntryKind.Message && message is null ? CommandCodeEntryKind.Other : type;
        if (result.Kind == CommandCodeEntryKind.Message && message is { } m)
        {
            result.Role = m.Role;
            result.CreatedMs = m.CreatedMs;
            result.HasToolUse = m.HasToolUse;
            result.HasToolResult = m.HasToolResult;

            // Calls are the assistant's, results the user's (METRICS 6.10).
            result.Tools = m.Role switch
            {
                CommandCodeRole.Assistant => new LineTools(m.Tools.Calls),
                CommandCodeRole.User => new LineTools(Outcomes: m.Tools.Outcomes),
                _ => default,
            };
        }

        return result;
    }

    private static CommandCodeLine Malformed() => new() { Status = LineStatus.Malformed };

    // The reader is on the message object; it ends on its EndObject.
    private static Message ReadMessage(ref Utf8JsonReader reader, ReadOnlySpan<byte> line)
    {
        var message = default(Message);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("role"u8))
            {
                reader.Read();
                message.Role = reader.TokenType != JsonTokenType.String ? CommandCodeRole.Other
                    : reader.ValueTextEquals("assistant"u8) ? CommandCodeRole.Assistant
                    : reader.ValueTextEquals("user"u8) ? CommandCodeRole.User
                    : CommandCodeRole.Other;
                JsonScan.SkipValue(ref reader);
            }
            else if (reader.ValueTextEquals("content"u8))
            {
                reader.Read();
                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    (message.HasToolUse, message.HasToolResult, message.Tools) = ToolUseBlocks.Read(ref reader, line, errorFlag: false);
                }
                else
                {
                    (message.HasToolUse, message.HasToolResult, message.Tools) = (false, false, default);
                    JsonScan.SkipValue(ref reader);
                }
            }
            else if (reader.ValueTextEquals("meta"u8))
            {
                reader.Read();
                message.CreatedMs = reader.TokenType == JsonTokenType.StartObject ? ReadCreatedAt(ref reader) : null;
                JsonScan.SkipValue(ref reader);
            }
            else
            {
                reader.Read();
                JsonScan.SkipValue(ref reader);
            }
        }

        return message;
    }

    // The reader is on the meta object; it ends on its EndObject. createdAt is truncated toward zero, saturated to the long range.
    private static long? ReadCreatedAt(ref Utf8JsonReader reader)
    {
        long? created = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isCreatedAt = reader.ValueTextEquals("createdAt"u8);
            reader.Read();
            if (isCreatedAt)
            {
                created = reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value) && double.IsFinite(value) && value > 0
                    ? value >= TwoTo63 ? long.MaxValue : (long)value
                    : null;
            }

            JsonScan.SkipValue(ref reader);
        }

        return created;
    }

    // The reader is on the usage object; it ends on its EndObject.
    private static TokenCounts? ReadUsage(ref Utf8JsonReader reader)
    {
        long input = 0, output = 0, cacheRead = 0, cacheWrite = 0, cacheWrite1h = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("inputTokens"u8))
            {
                reader.Read();
                input = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("outputTokens"u8))
            {
                reader.Read();
                output = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cacheReadTokens"u8))
            {
                reader.Read();
                cacheRead = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cacheWriteTokens"u8))
            {
                reader.Read();
                cacheWrite = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cacheWriteTokens1h"u8))
            {
                reader.Read();
                cacheWrite1h = JsonScan.ReadCount(ref reader);
            }
            else
            {
                reader.Read();
                JsonScan.SkipValue(ref reader);
            }
        }

        // inputTokens includes the cache reads and writes; the max keeps a provider that reports less above them (METRICS 4.22).
        return input > 0 || output > 0 || cacheRead > 0 || cacheWrite > 0
            ? new TokenCounts(Math.Max(input, JsonScan.SaturatingAdd(cacheRead, cacheWrite)), cacheRead, cacheWrite, output,
                CacheWrite1hInput: Math.Min(cacheWrite1h, cacheWrite))
            : null;
    }

    private struct Message
    {
        public CommandCodeRole Role;
        public long? CreatedMs;
        public bool HasToolUse;
        public bool HasToolResult;
        public LineTools Tools;
    }
}
