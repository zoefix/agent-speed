namespace AgentSpeed.Core.OpenBitFun;

/// <summary>How a record is timed (METRICS 4.21 <i>Timing</i>).</summary>
internal enum OpenBitFunTimingKind : byte
{
    /// <summary>The accepted attempt of a round with timing: request to end of stream, <c>firstMs</c> at the first visible output.</summary>
    Exact,

    /// <summary>Ended when OpenBitFun stored its usage (<c>currentContextUsage.timestamp</c>); <c>firstMs</c> null.</summary>
    Usage,

    /// <summary>Emits nothing yet: its turn is still in progress (live reading only).</summary>
    Waiting,

    /// <summary>Counted in totals, never in speed: <c>startMs</c> null, <c>endMs</c> the attempt's start.</summary>
    Untimed,
}

internal readonly record struct OpenBitFunTiming(OpenBitFunTimingKind Kind, long? StartMs, long EndMs, long? FirstMs);

/// <summary>The timing rules of METRICS 4.21 <i>Timing</i>.</summary>
internal static class OpenBitFunTimings
{
    /// <summary>The window of waiting records, and of the startup read before the start of the day.</summary>
    public const long WindowMs = 15 * 60_000;

    /// <param name="session">The record's session folder; null when no home has one.</param>
    /// <param name="nowMs">The current time; null for the analysis, which has no waiting (METRICS 8).</param>
    public static OpenBitFunTiming Of(OpenBitFunRecord record, OpenBitFunSession? session, long? nowMs)
    {
        var start = record.StartMs;
        if (!record.HasContext)
        {
            return Untimed(start);
        }

        var turn = session?.Turn(record.TurnId);
        var round = record.RoundId is { } id ? turn?.Rounds.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal)) : null;
        if (round is not null && record.AttemptIndex is { } attempt && round.AttemptCount is { } count && string.Equals(attempt, count, StringComparison.Ordinal)
            && round.TtftMs is { } ttft && round.FirstVisibleOutputMs is { } visible && round.StreamDurationMs is { } stream
            && visible >= 0 && visible <= ttft && stream >= visible)
        {
            return new OpenBitFunTiming(OpenBitFunTimingKind.Exact, start,
                OpenBitFunJson.Saturate((Int128)start + ttft - visible + stream), OpenBitFunJson.Saturate((Int128)start + ttft));
        }

        var meta = session?.Metadata;
        if (record.Completed && meta?.Usage is { } usage && usage.Source == "model_request" && record.TurnId is { } turnId
            && usage.TurnId.IsText(turnId) && usage.InputTokens is { } input && input == record.RawInput
            && usage.OutputTokens is { } output && output == record.RawOutput && usage.Timestamp is { } at && at >= start)
        {
            return new OpenBitFunTiming(OpenBitFunTimingKind.Usage, start, at, null);
        }

        if (nowMs is { } now && record.Completed && meta?.LastTurn is { InProgress: true } last && record.TurnId is { } waiting
            && last.TurnId.IsText(waiting) && start >= now - WindowMs)
        {
            return new OpenBitFunTiming(OpenBitFunTimingKind.Waiting, null, start, null);
        }

        return Untimed(start);
    }

    private static OpenBitFunTiming Untimed(long start) => new(OpenBitFunTimingKind.Untimed, null, start, null);
}
