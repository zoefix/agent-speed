using System.Buffers;
using System.Text.Json;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.MinimaxCode;

/// <summary>One settled consultation (METRICS 4.24). Only the usage, duration and model survive the read.</summary>
internal sealed record MinimaxCodeAdvisor(string Id, string? Model, string? Provider, TokenCounts Tokens, long? DurationMs)
{
    private const int MaxResultBytes = 1 << 20;

    /// <summary>The quoted result string. A bad or oversized result loses only this consultation.</summary>
    public static MinimaxCodeAdvisor? Parse(string id, ReadOnlySpan<byte> result)
    {
        // Each UTF-8 byte can occupy up to six bytes as a JSON escape, plus the two enclosing quotes.
        if (result.Length > 6 * MaxResultBytes + 2)
        {
            return null;
        }

        var size = Math.Min(result.Length, MaxResultBytes + 1);
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            var reader = new Utf8JsonReader(result, JsonScan.Options);
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return null;
            }

            var length = reader.CopyString(buffer.AsSpan(0, size));
            return length <= MaxResultBytes ? ReadResult(id, buffer.AsSpan(0, length)) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static MinimaxCodeAdvisor? ReadResult(string id, ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, JsonScan.Options);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }

        MinimaxCodeAdvisor? call = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var details = reader.ValueTextEquals("details"u8);
            reader.Read();
            if (details)
            {
                call = reader.TokenType == JsonTokenType.StartObject ? ReadDetails(id, ref reader) : null;
            }

            JsonScan.SkipValue(ref reader);
        }

        return reader.Read() ? null : call;
    }

    private static MinimaxCodeAdvisor? ReadDetails(string id, ref Utf8JsonReader reader)
    {
        string? model = null, provider = null;
        long? duration = null;
        long input = 0, read = 0, write = 0, output = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("modelId"u8))
            {
                reader.Read();
                model = MinimaxCodePaths.Trimmed(JsonScan.ReadString(ref reader));
            }
            else if (reader.ValueTextEquals("providerId"u8))
            {
                reader.Read();
                provider = MinimaxCodePaths.Trimmed(JsonScan.ReadString(ref reader));
            }
            else if (reader.ValueTextEquals("durationMs"u8))
            {
                reader.Read();
                duration = MinimaxCodeData.ReadDuration(ref reader);
            }
            else if (reader.ValueTextEquals("inputTokens"u8))
            {
                reader.Read();
                input = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cacheReadTokens"u8))
            {
                reader.Read();
                read = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("cacheWriteTokens"u8))
            {
                reader.Read();
                write = JsonScan.ReadCount(ref reader);
            }
            else if (reader.ValueTextEquals("outputTokens"u8))
            {
                reader.Read();
                output = JsonScan.ReadCount(ref reader);
            }
            else
            {
                reader.Read();
                JsonScan.SkipValue(ref reader);
            }
        }

        if (input == 0 && output == 0)
        {
            return null;
        }

        // Unlike a step, inputTokens already includes both caches.
        read = Math.Min(input, read);
        var tokens = new TokenCounts(input, read, Math.Min(input - read, write), output);
        return new MinimaxCodeAdvisor(id, model, model is null ? null : provider, tokens, duration);
    }
}
