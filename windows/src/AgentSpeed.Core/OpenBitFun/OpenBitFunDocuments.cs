using System.Text.Json;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary><c>metadata.json</c> <c>lastTurn</c> (METRICS 4.21 <i>Sessions</i>).</summary>
internal sealed record OpenBitFunLastTurn(JsonKey TurnId, string? Status, long? EndTime)
{
    public bool InProgress => string.Equals(Status, "inprogress", StringComparison.Ordinal);
}

/// <summary><c>metadata.json</c> <c>currentContextUsage</c>: the latest attempt's usage and when OpenBitFun stored it.</summary>
internal sealed record OpenBitFunUsage(JsonKey TurnId, string? InputTokens, string? OutputTokens, long? Timestamp, string? Source);

/// <summary>
/// The fields of a session's <c>metadata.json</c> that are read (METRICS 4.21 <i>Sessions</i>); the conversation text around them
/// is parsed and discarded.
/// </summary>
internal sealed record OpenBitFunMetadata(
    JsonKey SessionId,
    string? SessionKind,
    string? RelationshipKind,
    string? ParentSessionId,
    string? WorkspacePath,
    long? LastActiveAt,
    long? LastFinishedAt,
    OpenBitFunLastTurn? LastTurn,
    OpenBitFunUsage? Usage)
{
    public bool IsSubagent => SessionKind == "subagent" || RelationshipKind == "subagent";
}

/// <summary>One <c>modelRounds</c> element of a turn file (the members read, METRICS 4.21 <i>Timing</i>).</summary>
/// <param name="AttemptCount">Integer text.</param>
internal sealed record OpenBitFunRound(
    string? Id, string? Status, long? StartTime, long? EndTime, string? AttemptCount, long? TtftMs, long? FirstVisibleOutputMs, long? StreamDurationMs);

/// <summary>A turn file: its <c>turnId</c>, <c>startTime</c> and the object elements of <c>modelRounds</c>, in order.</summary>
internal sealed record OpenBitFunTurn(JsonKey TurnId, long? StartTime, IReadOnlyList<OpenBitFunRound> Rounds);

/// <summary>Parses OpenBitFun's session documents keeping only the fields METRICS 4.21 reads.</summary>
internal static class OpenBitFunDocuments
{
    /// <summary>A <c>metadata.json</c>; null when it does not parse.</summary>
    public static OpenBitFunMetadata? Metadata(ReadOnlySpan<byte> json)
    {
        JsonKey sessionId = default;
        string? kind = null, relationshipKind = null, parent = null, workspace = null;
        long? lastActive = null, lastFinished = null;
        OpenBitFunLastTurn? lastTurn = null;
        OpenBitFunUsage? usage = null;
        var parsed = OpenBitFunJson.Document(json, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("sessionId"u8))
            {
                OpenBitFunJson.Value(ref r);
                sessionId = OpenBitFunJson.Key(ref r);
            }
            else if (r.ValueTextEquals("sessionKind"u8))
            {
                OpenBitFunJson.Value(ref r);
                kind = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("relationship"u8))
            {
                OpenBitFunJson.Value(ref r);
                (relationshipKind, parent) = (null, null);
                if (r.TokenType == JsonTokenType.StartObject)
                {
                    string? k = null, p = null;
                    OpenBitFunJson.Members(ref r, (ref Utf8JsonReader m) =>
                    {
                        if (m.ValueTextEquals("kind"u8))
                        {
                            OpenBitFunJson.Value(ref m);
                            k = OpenBitFunJson.Text(ref m);
                        }
                        else if (m.ValueTextEquals("parentSessionId"u8))
                        {
                            OpenBitFunJson.Value(ref m);
                            p = OpenBitFunJson.Text(ref m);
                        }
                        else
                        {
                            OpenBitFunJson.Skip(ref m);
                        }
                    });
                    (relationshipKind, parent) = (k, p);
                }
                else
                {
                    JsonScan.SkipValue(ref r);
                }
            }
            else if (r.ValueTextEquals("workspacePath"u8))
            {
                OpenBitFunJson.Value(ref r);
                workspace = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("lastActiveAt"u8))
            {
                OpenBitFunJson.Value(ref r);
                lastActive = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("lastFinishedAt"u8))
            {
                OpenBitFunJson.Value(ref r);
                lastFinished = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("lastTurn"u8))
            {
                OpenBitFunJson.Value(ref r);
                lastTurn = LastTurn(ref r);
            }
            else if (r.ValueTextEquals("currentContextUsage"u8))
            {
                OpenBitFunJson.Value(ref r);
                usage = Usage(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return parsed
            ? new OpenBitFunMetadata(sessionId, kind, relationshipKind, parent, workspace, lastActive, lastFinished, lastTurn, usage)
            : null;
    }

    /// <summary>A turn file; null when it does not parse.</summary>
    public static OpenBitFunTurn? Turn(ReadOnlySpan<byte> json)
    {
        JsonKey turnId = default;
        long? start = null;
        List<OpenBitFunRound> rounds = [];
        var parsed = OpenBitFunJson.Document(json, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("turnId"u8))
            {
                OpenBitFunJson.Value(ref r);
                turnId = OpenBitFunJson.Key(ref r);
            }
            else if (r.ValueTextEquals("startTime"u8))
            {
                OpenBitFunJson.Value(ref r);
                start = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("modelRounds"u8))
            {
                OpenBitFunJson.Value(ref r);
                rounds = [];
                if (r.TokenType != JsonTokenType.StartArray)
                {
                    JsonScan.SkipValue(ref r);
                    return;
                }

                while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                {
                    if (r.TokenType == JsonTokenType.StartObject)
                    {
                        rounds.Add(Round(ref r));
                    }
                    else
                    {
                        JsonScan.SkipValue(ref r);
                    }
                }
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return parsed ? new OpenBitFunTurn(turnId, start, rounds) : null;
    }

    private static OpenBitFunLastTurn? LastTurn(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        JsonKey turnId = default;
        string? status = null;
        long? end = null;
        OpenBitFunJson.Members(ref reader, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("turnId"u8))
            {
                OpenBitFunJson.Value(ref r);
                turnId = OpenBitFunJson.Key(ref r);
            }
            else if (r.ValueTextEquals("status"u8))
            {
                OpenBitFunJson.Value(ref r);
                status = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("endTime"u8))
            {
                OpenBitFunJson.Value(ref r);
                end = OpenBitFunJson.FiniteMs(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return new OpenBitFunLastTurn(turnId, status, end);
    }

    private static OpenBitFunUsage? Usage(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            JsonScan.SkipValue(ref reader);
            return null;
        }

        JsonKey turnId = default;
        string? input = null, output = null, source = null;
        long? timestamp = null;
        OpenBitFunJson.Members(ref reader, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("turnId"u8))
            {
                OpenBitFunJson.Value(ref r);
                turnId = OpenBitFunJson.Key(ref r);
            }
            else if (r.ValueTextEquals("inputTokens"u8))
            {
                OpenBitFunJson.Value(ref r);
                input = OpenBitFunJson.Integer(ref r);
            }
            else if (r.ValueTextEquals("outputTokens"u8))
            {
                OpenBitFunJson.Value(ref r);
                output = OpenBitFunJson.Integer(ref r);
            }
            else if (r.ValueTextEquals("timestamp"u8))
            {
                OpenBitFunJson.Value(ref r);
                timestamp = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("source"u8))
            {
                OpenBitFunJson.Value(ref r);
                source = OpenBitFunJson.Text(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return new OpenBitFunUsage(turnId, input, output, timestamp, source);
    }

    private static OpenBitFunRound Round(ref Utf8JsonReader reader)
    {
        string? id = null, status = null, attempts = null;
        long? start = null, end = null, ttft = null, visible = null, stream = null;
        OpenBitFunJson.Members(ref reader, (ref Utf8JsonReader r) =>
        {
            if (r.ValueTextEquals("id"u8))
            {
                OpenBitFunJson.Value(ref r);
                id = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("status"u8))
            {
                OpenBitFunJson.Value(ref r);
                status = OpenBitFunJson.Text(ref r);
            }
            else if (r.ValueTextEquals("startTime"u8))
            {
                OpenBitFunJson.Value(ref r);
                start = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("endTime"u8))
            {
                OpenBitFunJson.Value(ref r);
                end = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("attemptCount"u8))
            {
                OpenBitFunJson.Value(ref r);
                attempts = OpenBitFunJson.Integer(ref r);
            }
            else if (r.ValueTextEquals("ttftMs"u8))
            {
                OpenBitFunJson.Value(ref r);
                ttft = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("firstVisibleOutputMs"u8))
            {
                OpenBitFunJson.Value(ref r);
                visible = OpenBitFunJson.FiniteMs(ref r);
            }
            else if (r.ValueTextEquals("streamDurationMs"u8))
            {
                OpenBitFunJson.Value(ref r);
                stream = OpenBitFunJson.FiniteMs(ref r);
            }
            else
            {
                OpenBitFunJson.Skip(ref r);
            }
        });
        return new OpenBitFunRound(id, status, start, end, attempts, ttft, visible, stream);
    }
}
