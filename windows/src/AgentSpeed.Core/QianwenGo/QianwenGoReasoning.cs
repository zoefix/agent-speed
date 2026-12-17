using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AgentSpeed.Core.QianwenGo;

/// <summary>
/// Allocation for a single model call when the desktop client saves only total output (METRICS 4.23).
/// The provider's output is the entire budget. Only weights and item ids survive line extraction.
/// </summary>
internal sealed class QianwenGoReasoning
{
    private readonly HashSet<(EventKind Kind, string Id)> _items = [];
    private long _reasoning;
    private long _other;

    public void Add(in QianwenGoLine line)
    {
        if (line.ItemId is { } id && !_items.Add((line.Kind, id)))
        {
            return;
        }

        if (line.Kind == EventKind.Reasoning)
        {
            _reasoning += line.Weight;
        }
        else
        {
            _other += line.Weight;
        }
    }

    public long Estimate(long output) => _reasoning == 0 ? 0
        : (long)Math.Round((decimal)output * _reasoning / (_reasoning + _other), MidpointRounding.AwayFromZero);

    public static int TextWeight(JsonElement item, string name) =>
        item.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String
            ? Weight(JsonMarshal.GetRawUtf8Value(text), quoted: true) : 0;

    /// <summary>
    /// Use the desktop client's relative text weights in quarter tokens (six per Han character, one per
    /// other UTF-16 unit). Unescape text so writing a character as a JSON escape makes no difference.
    /// Tool arguments are weighed as serialized JSON, alongside the tool name.
    /// </summary>
    public static int Weight(ReadOnlySpan<byte> raw, bool quoted = false)
    {
        byte[]? buffer = null;
        try
        {
            if (quoted)
            {
                var reader = new Utf8JsonReader(raw);
                reader.Read();
                if (reader.ValueIsEscaped)
                {
                    buffer = ArrayPool<byte>.Shared.Rent(raw.Length);
                    raw = buffer.AsSpan(0, reader.CopyString(buffer));
                }
                else
                {
                    raw = reader.ValueSpan;
                }
            }

            var weight = 0;
            while (!raw.IsEmpty)
            {
                Rune.DecodeFromUtf8(raw, out var rune, out var bytes);
                raw = raw[bytes..];
                weight += rune.Value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF
                    ? 6 : rune.Utf16SequenceLength;
            }

            return weight;
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }
}
