namespace AgentSpeed.Core.Parsing;

/// <summary>One response upsert produced by a parser (METRICS 4 and 4.3).</summary>
/// <param name="Final">False while only a streaming usage snapshot was seen (METRICS 3.3); Codex is always final.</param>
/// <param name="Provider">The API provider the agent says it used, only for pricing (METRICS 3.2, 9.2).</param>
/// <param name="Fast">The request ran in a provider's fast mode (METRICS 3.2).</param>
/// <param name="CostMicroUsd">Integer micro-USD (METRICS 9.3), set by pricing; null while unpriced or when the price is unknown.</param>
internal sealed record ParsedResponse(
    string Key,
    SourceKind Source,
    string AgentId,
    string? Model,
    long? StartMs,
    long EndMs,
    TokenCounts Tokens,
    bool Final = true,
    string? Provider = null,
    bool Fast = false,
    long? CostMicroUsd = null,
    long RequestCount = 1)
{
    public ExecutionModes Modes { get; init; } = ExecutionModes.Empty;

    /// <summary>
    /// When the response's first content was written or its first token arrived (METRICS 3.3).
    /// Available for sources listed in <see cref="Perf.PerfSources.RecordsLatency"/> when timing is known.
    /// </summary>
    public long? FirstMs { get; init; }

    /// <summary>The reasoning share was inferred from output parts, with the provider's total unchanged.</summary>
    public bool EstimatedReasoning { get; init; }

    /// <summary><c>local</c>, or the id of the remote host the response was read on (REMOTE 2.2).</summary>
    public string Host { get; init; } = Remote.RemoteHost.LocalId;

    public long Requests => Math.Clamp(RequestCount, 0, TokenCounts.MaxValue);
}

internal interface IResponseSink
{
    /// <param name="isCompletion">True for the first emission of a key, false for later updates.</param>
    void OnResponse(ParsedResponse response, bool isCompletion);
}

internal enum LineStatus : byte
{
    Valid,
    Malformed,
    Blank,
}
