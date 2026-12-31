using System.Buffers;
using System.Text.Json;
using AgentSpeed.Core.History;

namespace AgentSpeed.Core.Quota.Estimate;

/// <summary>
/// One analysed file's share of the spend ledger (QUOTAS 10.3): its responses within 8 days summed per minute (Codex's
/// whole) and its Codex token count lines with a window (10.4). Kept in the history store beside the file's days; numbers,
/// model ids, plan names and an account key only.
/// </summary>
public sealed record EstimateFileShare(IReadOnlyList<EstimateResponse> Responses, IReadOnlyList<CodexTokenLine> Lines)
{
    /// <summary>
    /// Bumped when the share's contents change: stored shares of another version are made again while their file is recent.
    /// 2: token counts (QUOTAS 10.3); version 1 rows decode as unmeasured. 3: a Codex rollout's creator (10.1).
    /// </summary>
    public const int Version = 3;

    public static EstimateFileShare Empty { get; } = new([], []);

    /// <summary>The account that created the rollout the lines are from; null when it names none.</summary>
    public CodexCreator? Creator { get; init; }

    public bool IsEmpty => Responses.Count == 0 && Lines.Count == 0;

    /// <summary>The share of <paramref name="file"/>: responses that ended within 8 days of <paramref name="nowMs"/>, summed per minute, and its lines.</summary>
    internal static EstimateFileShare Of(string file, IEnumerable<EstimateResponse> responses, IEnumerable<CodexTokenLine> lines, long nowMs,
        CodexCreator? creator = null)
    {
        var keep = nowMs - EstimateLimits.KeepMs;
        var spend = EstimateSpend.PerMinute(responses.Where(r => r.EndMs >= keep).Select(r => r.Source == SourceKind.Codex ? r with { File = file } : r));
        var kept = Compact(lines.Where(l => l.Ts >= keep && l.Windows.Count > 0).Select(l => l with { File = file }));
        return Of([.. spend], kept, creator);
    }

    private static EstimateFileShare Of(EstimateResponse[] responses, CodexTokenLine[] lines, CodexCreator? creator) =>
        responses.Length == 0 && lines.Length == 0 ? Empty
        : new EstimateFileShare(responses, lines) { Creator = lines.Length > 0 ? creator : null };

    /// <summary>What still counts at <paramref name="keep"/>, for an app that runs for weeks and a store that holds months.</summary>
    internal EstimateFileShare Since(long keep)
    {
        if (Responses.All(r => r.EndMs >= keep) && Lines.All(l => l.Ts >= keep))
        {
            return this;
        }

        EstimateResponse[] responses = [.. Responses.Where(r => r.EndMs >= keep)];
        CodexTokenLine[] lines = [.. Lines.Where(l => l.Ts >= keep)];
        return Of(responses, lines, Creator);
    }

    /// <summary>One list for the windows that neighbouring lines repeat: Codex logs them with every token count.</summary>
    private static CodexTokenLine[] Compact(IEnumerable<CodexTokenLine> lines)
    {
        IReadOnlyList<QuotaWindow> last = [];
        var kept = new List<CodexTokenLine>();
        foreach (var line in lines)
        {
            if (!line.Windows.SequenceEqual(last))
            {
                last = line.Windows;
            }

            kept.Add(line with { Windows = last });
        }

        return [.. kept];
    }

    /// <summary>
    /// The share as stored: compact JSON, the file implied by its row. Responses are <c>[source, model, start, end, cost, tokens,
    /// requests, provider, cloudRoute, counts, public]</c> with counts <c>[input, output, cachedInput, cacheWriteInput,
    /// reasoning]</c> or null; version 1 rows end after <c>cloudRoute</c>. A rollout's creator is <c>[account key, firstMs]</c>.
    /// </summary>
    public byte[] Encode()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("r");
            foreach (var r in Responses)
            {
                w.WriteStartArray();
                w.WriteStringValue(SourceNames.Of(r.Source));
                w.WriteStringValue(r.Model);
                Number(w, r.StartMs);
                w.WriteNumberValue(r.EndMs);
                Number(w, r.CostMicroUsd);
                w.WriteNumberValue(r.Tokens);
                w.WriteNumberValue(r.Requests);
                Text(w, r.Provider);
                w.WriteBooleanValue(r.CloudRoute);
                if (r.Counts is { } counts)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(counts.Input);
                    w.WriteNumberValue(counts.Output);
                    Number(w, counts.CachedInput);
                    Number(w, counts.CacheWriteInput);
                    Number(w, counts.Reasoning);
                    w.WriteEndArray();
                }
                else
                {
                    w.WriteNullValue();
                }

                w.WriteBooleanValue(r.PublicModel);
                w.WriteEndArray();
            }

            w.WriteEndArray();
            w.WriteStartArray("l");
            foreach (var l in Lines)
            {
                w.WriteStartArray();
                w.WriteNumberValue(l.Ts);
                Text(w, l.PlanType);
                w.WriteStartArray();
                foreach (var q in l.Windows)
                {
                    w.WriteStartArray();
                    w.WriteStringValue(EstimateNames.Kind(q.Kind));
                    Text(w, q.Name);
                    Number(w, q.Minutes);
                    w.WriteNumberValue(q.UsedPercent);
                    Number(w, q.ResetsAtMs);
                    w.WriteEndArray();
                }

                w.WriteEndArray();
                w.WriteEndArray();
            }

            w.WriteEndArray();
            if (Creator is { } creator)
            {
                w.WriteStartArray("c");
                w.WriteStringValue(creator.Key);
                w.WriteNumberValue(creator.FirstMs);
                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// A stored share of <paramref name="file"/>; null when it does not parse or a count is negative. <paramref name="texts"/>
    /// shares equal model, provider and plan names between rows and files.
    /// </summary>
    public static EstimateFileShare? Decode(ReadOnlySpan<byte> data, string file, HashSet<string>? texts = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (data.IsEmpty)
        {
            return Empty;
        }

        var pool = texts ?? [];
        string? Shared(string? text)
        {
            if (text is null || pool.Add(text))
            {
                return text;
            }

            pool.TryGetValue(text, out var known);
            return known;
        }

        try
        {
            using var document = JsonDocument.Parse(data.ToArray());
            var root = document.RootElement;
            var responses = new List<EstimateResponse>();
            foreach (var r in root.GetProperty("r").EnumerateArray())
            {
                var length = r.GetArrayLength();
                var source = SourceNames.Parse(r[0].GetString()) ?? throw new FormatException();
                var (counts, isPublic) = length switch
                {
                    9 => (null, true),
                    11 => (Counts(r[9]), r[10].GetBoolean()),
                    _ => throw new FormatException(),
                };
                responses.Add(new EstimateResponse(source, source == SourceKind.Codex ? file : null, Long(r[2]), r[3].GetInt64(), Shared(r[1].GetString())!,
                    Long(r[4]), r[5].GetInt64(), Shared(r[7].GetString()), r[8].GetBoolean(), null, r[6].GetInt64(), counts, isPublic));
            }

            var lines = new List<CodexTokenLine>();
            foreach (var l in root.GetProperty("l").EnumerateArray())
            {
                var windows = new List<QuotaWindow>();
                foreach (var q in l[2].EnumerateArray())
                {
                    var kind = EstimateNames.ParseKind(q[0].GetString()) ?? throw new FormatException();
                    windows.Add(new QuotaWindow(kind, Shared(q[1].GetString()), q[2].ValueKind == JsonValueKind.Null ? null : q[2].GetInt32(), q[3].GetDouble(),
                        Long(q[4])));
                }

                lines.Add(new CodexTokenLine(file, l[0].GetInt64(), windows.ToArray(), Shared(l[1].GetString())));
            }

            return new EstimateFileShare(responses.ToArray(), Compact(lines))
            {
                Creator = root.TryGetProperty("c", out var creator) ? CreatorOf(creator) : null,
            };
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static CodexCreator CreatorOf(JsonElement e) =>
        e[0].GetString() is { } key && AccountKeys.IsKey(key) ? new CodexCreator(key, e[1].GetInt64()) : throw new FormatException();

    private static long? Long(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetInt64();

    /// <summary>A row's stored counts: null (unmeasured) or five integers, none negative.</summary>
    private static QuotaTokenCounts? Counts(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (e.GetArrayLength() != 5)
        {
            throw new FormatException();
        }

        var counts = new QuotaTokenCounts(e[0].GetInt64(), e[1].GetInt64(), Long(e[2]), Long(e[3]), Long(e[4]));
        return counts.IsValid ? counts : throw new FormatException();
    }

    private static void Number(Utf8JsonWriter w, long? value)
    {
        if (value is { } v)
        {
            w.WriteNumberValue(v);
        }
        else
        {
            w.WriteNullValue();
        }
    }

    private static void Number(Utf8JsonWriter w, int? value) => Number(w, (long?)value);

    private static void Text(Utf8JsonWriter w, string? value)
    {
        if (value is null)
        {
            w.WriteNullValue();
        }
        else
        {
            w.WriteStringValue(value);
        }
    }
}

/// <summary>
/// The history's share of the ledger after a complete analysis (QUOTAS 10.3): every file's, and the minute before which
/// it holds the spend; the live engine's responses hold what ended later.
/// </summary>
public sealed record EstimateHistory(IReadOnlyDictionary<string, EstimateFileShare> Files, long CutMs)
{
    /// <summary>Two minutes before the analysis started, on a minute boundary.</summary>
    public static long Cut(long analysisStartMs) => SpendLedger.MinuteOf(analysisStartMs - EstimateLimits.LagMs);
}
