using System.Text.Json;
using System.Text.RegularExpressions;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary>
/// One usage record of the ledger (METRICS 4.21 <i>Ledger files</i>): the fields read, nothing else.
/// </summary>
/// <param name="AttemptIndex">The context's <c>attemptIndex</c> as integer text when it is an integer ≥ 1.</param>
/// <param name="RawInput">The record's <c>input_tokens</c> as integer text, compared with <c>currentContextUsage</c>.</param>
/// <param name="Empty">It emits nothing: <c>usageKnown == false</c>, or no input and no output.</param>
internal sealed record OpenBitFunRecord(
    string Key,
    string SessionId,
    bool HasContext,
    string? TurnId,
    string? RoundId,
    string? AttemptIndex,
    string? Outcome,
    long StartMs,
    string? RawInput,
    string? RawOutput,
    bool Empty,
    string? Model,
    TokenCounts Tokens)
{
    public bool Completed => string.Equals(Outcome, "completed", StringComparison.Ordinal);
}

/// <summary>One ledger file read whole: its records in array order, or unreadable (no object with a <c>records</c> array).</summary>
internal sealed record OpenBitFunLedgerRead(bool Readable, List<OpenBitFunRecord> Records, int Malformed, List<string> SessionIds)
{
    public static OpenBitFunLedgerRead Unreadable { get; } = new(false, [], 0, []);
}

/// <summary>A ledger file of a date: the record file (<c>model-attempts/D.json</c>) or the projection (<c>D.json</c>).</summary>
internal readonly record struct OpenBitFunLedgerFile(string Date, bool IsProjection, string Path, FileStamp Stamp);

/// <summary>
/// The ledger's files (METRICS 4.21 <i>Ledger files</i>): <c>&lt;ledger&gt;/model-attempts/D.json</c> and <c>&lt;ledger&gt;/D.json</c>, a
/// JSON object whose <c>records</c> is an array. Only names of exactly this form, regular, at most 64 MiB.
/// </summary>
internal static partial class OpenBitFunLedger
{
    private const string KeyPrefix = "openbitfun:";

    /// <summary>The files of a ledger in reading order: by date, the record file before the projection.</summary>
    public static List<OpenBitFunLedgerFile> Files(string ledger)
    {
        var found = new List<OpenBitFunLedgerFile>();
        foreach (var (folder, projection) in new[] { (Path.Combine(ledger, OpenBitFunPaths.RecordFolder), false), (ledger, true) })
        {
            try
            {
                // The ledger itself may be a link; its model-attempts folder is never followed as one.
                var directory = new DirectoryInfo(folder);
                if (!directory.Exists || (!projection && !OpenBitFunFiles.IsPlainDirectory(directory)))
                {
                    continue;
                }

                foreach (var file in directory.EnumerateFiles("*.json", new EnumerationOptions { MatchType = MatchType.Simple, IgnoreInaccessible = true }))
                {
                    if (DateFile().Match(file.Name) is { Success: true } match && OpenBitFunFiles.IsRegular(file.Attributes))
                    {
                        found.Add(new OpenBitFunLedgerFile(match.Groups[1].Value, projection, file.FullName,
                            new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks)));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            {
            }
        }

        found.Sort(static (a, b) =>
        {
            var byDate = string.CompareOrdinal(a.Date, b.Date);
            return byDate != 0 ? byDate : a.IsProjection != b.IsProjection ? (a.IsProjection ? 1 : -1) : string.CompareOrdinal(a.Path, b.Path);
        });
        return found;
    }

    /// <summary>Reads one ledger file whole; unreadable when it is missing, too large or not an object with a <c>records</c> array.</summary>
    /// <param name="known">Keys read before: their records are not built again.</param>
    public static (OpenBitFunLedgerRead Read, FileStamp? Stamp) Read(string path, Func<string, bool>? known = null)
    {
        if (OpenBitFunFiles.Read(path, OpenBitFunFiles.MaxLedgerFile) is not { } file)
        {
            return (OpenBitFunLedgerRead.Unreadable, null);
        }

        return (file.Bytes is { } bytes ? Parse(bytes, known) : OpenBitFunLedgerRead.Unreadable, file.Stamp);
    }

    /// <summary>The records of a ledger document; a later duplicate <c>records</c> member replaces an earlier one.</summary>
    /// <param name="known">Keys read before: their records are left out (a malformed element still counts).</param>
    public static OpenBitFunLedgerRead Parse(ReadOnlySpan<byte> json, Func<string, bool>? known = null)
    {
        (List<OpenBitFunRecord> Records, int Malformed, List<string> Sessions)? records = null;
        var parsed = OpenBitFunJson.Document(json, (ref Utf8JsonReader reader) =>
        {
            if (!reader.ValueTextEquals("records"u8))
            {
                OpenBitFunJson.Skip(ref reader);
                return;
            }

            OpenBitFunJson.Value(ref reader);
            records = null;
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                JsonScan.SkipValue(ref reader);
                return;
            }

            var list = new List<OpenBitFunRecord>();
            var sessions = new List<string>();
            var malformed = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    JsonScan.SkipValue(ref reader);
                    malformed++;
                    continue;
                }

                var element = Element(ref reader);
                if (!OpenBitFunJson.IsBlank(element.SessionId))
                {
                    sessions.Add(element.SessionId!);
                }

                if (element.Key() is not { } key)
                {
                    malformed++;
                }
                else if (known?.Invoke(key) != true)
                {
                    list.Add(element.Record(key));
                }
            }

            records = (list, malformed, sessions);
        });
        return parsed && records is { } found ? new OpenBitFunLedgerRead(true, found.Records, found.Malformed, found.Sessions) : OpenBitFunLedgerRead.Unreadable;
    }

    private static RecordElement Element(ref Utf8JsonReader reader)
    {
        var element = new RecordElement();
        OpenBitFunJson.Members(ref reader, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("session_id"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.SessionId = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("timestamp"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.Timestamp = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("turn_id"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.TurnId = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("input_tokens"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.RawInput = OpenBitFunJson.Integer(ref r);
                element.Input = OpenBitFunJson.Count(ref r);
            }
            else if (r.ValueTextEquals("output_tokens"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.RawOutput = OpenBitFunJson.Integer(ref r);
                element.Output = OpenBitFunJson.Count(ref r);
            }
            else if (r.ValueTextEquals("cached_tokens"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.Cached = OpenBitFunJson.Count(ref r);
            }
            else if (r.ValueTextEquals("cache_write_tokens"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.CacheWrite = OpenBitFunJson.Count(ref r);
            }
            else if (r.ValueTextEquals("effective_model_name"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.EffectiveModel = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("token_details"u8))
            {
                OpenBitFunJson.Value(ref r);
                element.Details = Details(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return element;
    }

    /// <summary><c>token_details</c>: its reasoning count and its request context; null when it is no object.</summary>
    private static DetailsElement? Details(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        var details = new DetailsElement();
        OpenBitFunJson.Members(ref reader, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("reasoningTokenCount"u8))
            {
                OpenBitFunJson.Value(ref r);
                details.Reasoning = OpenBitFunJson.Count(ref r);
            }
            else if (r.ValueTextEquals("openbitfunModelRequest"u8))
            {
                OpenBitFunJson.Value(ref r);
                details.Context = Context(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return details;
    }

    private static ContextElement? Context(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        var context = new ContextElement();
        OpenBitFunJson.Members(ref reader, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("version"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.VersionOne = OpenBitFunJson.IsOne(ref r);
            }
            else if (r.ValueTextEquals("attemptId"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.AttemptId = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("roundId"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.RoundId = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("attemptIndex"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.AttemptIndex = OpenBitFunJson.Integer(ref r);
            }
            else if (r.ValueTextEquals("responseModel"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.ResponseModel = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("requestedModel"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.RequestedModel = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("startedAt"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.StartedAt = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("outcome"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.Outcome = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("usageKnown"u8))
            {
                OpenBitFunJson.Value(ref r);
                context.UsageUnknown = r.TokenType == JsonTokenType.False;
                JsonScan.SkipValue(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return context;
    }

    [GeneratedRegex(@"^([0-9]{4}-[0-9]{2}-[0-9]{2})\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex DateFile();

    private sealed class RecordElement
    {
        public string? SessionId { get; set; }

        public string? Timestamp { get; set; }

        public string? TurnId { get; set; }

        public string? RawInput { get; set; }

        public string? RawOutput { get; set; }

        public long Input { get; set; }

        public long Output { get; set; }

        public long Cached { get; set; }

        public long CacheWrite { get; set; }

        public string? EffectiveModel { get; set; }

        public DetailsElement? Details { get; set; }

        private ContextElement? Context => Details?.Context is { VersionOne: true } found && !OpenBitFunJson.IsBlank(found.AttemptId) ? found : null;

        private long? StartMs => (Context is { } context ? OpenBitFunJson.Timestamp(context.StartedAt) : null) ?? OpenBitFunJson.Timestamp(Timestamp);

        /// <summary>The record's key (METRICS 4.21 <i>Ledger files</i>); null when it is malformed.</summary>
        public string? Key()
        {
            if (OpenBitFunJson.IsBlank(SessionId) || (Context is null && Timestamp is null) || StartMs is null)
            {
                return null;
            }

            return KeyPrefix + (Context is { } context ? context.AttemptId : SessionId + "@" + Timestamp);
        }

        /// <summary>The record of an element that is not malformed.</summary>
        public OpenBitFunRecord Record(string key)
        {
            var context = Context;
            var start = StartMs!.Value;
            var cached = Math.Min(Cached, Input);
            var model = OpenBitFunJson.Trimmed(context?.ResponseModel) ?? OpenBitFunJson.Trimmed(context?.RequestedModel)
                ?? OpenBitFunJson.Trimmed(EffectiveModel);
            var tokens = new TokenCounts(Input, cached, Math.Min(CacheWrite, Input - cached), Output, Math.Min(Details?.Reasoning ?? 0, Output));
            return new OpenBitFunRecord(
                key,
                SessionId!,
                context is not null,
                TurnId,
                context?.RoundId,
                OpenBitFunJson.IsPositive(context?.AttemptIndex) ? context!.AttemptIndex : null,
                context?.Outcome,
                start,
                RawInput,
                RawOutput,
                context is { UsageUnknown: true } || (Input == 0 && Output == 0),
                model,
                tokens);
        }
    }

    private sealed class DetailsElement
    {
        public long Reasoning { get; set; }

        public ContextElement? Context { get; set; }
    }

    private sealed class ContextElement
    {
        public bool VersionOne { get; set; }

        public string? AttemptId { get; set; }

        public string? RoundId { get; set; }

        public string? AttemptIndex { get; set; }

        public string? ResponseModel { get; set; }

        public string? RequestedModel { get; set; }

        public string? StartedAt { get; set; }

        public string? Outcome { get; set; }

        public bool UsageUnknown { get; set; }
    }
}
