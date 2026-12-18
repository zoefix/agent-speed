namespace AgentSpeed.Core.Perf;

/// <summary>What each source records for the performance score (METRICS 6.9 <i>Absent components</i>).</summary>
public static class PerfSources
{
    /// <summary>
    /// Claude (both) and Codex log when a response's first content was written, Devin, WorkBuddy, CodeBuddy Code and OpenBitFun
    /// when its first token arrived (METRICS 3.3 <c>firstMs</c>; WorkBuddy and CodeBuddy Code from measured attempts, 4.9,
    /// OpenBitFun from round timing, 4.21). Qianwen Go records first-content latency (4.23), MiniMax Code its decode time (4.24).
    /// </summary>
    public static bool RecordsLatency(SourceKind source) =>
        source is SourceKind.Codex or SourceKind.ClaudeCode or SourceKind.ClaudeDesktop or SourceKind.Devin
            or SourceKind.WorkBuddy or SourceKind.WorkBuddyAi or SourceKind.CodeBuddyCode or SourceKind.OpenBitFun
            or SourceKind.QianwenGo or SourceKind.MinimaxCode;

    /// <summary>The sources whose tool calls are actions (METRICS 6.10).</summary>
    public static bool RecordsActions(SourceKind source) =>
        source is SourceKind.Codex or SourceKind.ClaudeCode or SourceKind.ClaudeDesktop or SourceKind.Omp or SourceKind.Pi
            or SourceKind.OpenClaw or SourceKind.Droid or SourceKind.CommandCode or SourceKind.QianwenGo or SourceKind.MinimaxCode;

    /// <summary>
    /// Sources with a reasoning breakdown, including the local allocation for Qianwen Go (METRICS 4.23); DeepSeek Harness, Command
    /// Code and MiniMax Code count reasoning inside output (4.3, 4.22, 4.24).
    /// </summary>
    public static bool RecordsReasoning(SourceKind source) =>
        source is not (SourceKind.DeepSeek or SourceKind.CommandCode or SourceKind.MinimaxCode);

    /// <summary>Hermes Agent states a cache read only when the provider reported one (METRICS 4.15).</summary>
    public static bool RecordsCache(SourceKind source) => source != SourceKind.Hermes;

    /// <summary>Whether the source never records what <paramref name="id"/> measures.</summary>
    public static bool NotRecorded(PerfComponentId id, SourceKind source) => id switch
    {
        PerfComponentId.L => !RecordsLatency(source),
        PerfComponentId.N or PerfComponentId.U or PerfComponentId.S => !RecordsActions(source),
        PerfComponentId.R => !RecordsReasoning(source),
        PerfComponentId.H => !RecordsCache(source),
        _ => false,
    };
}
