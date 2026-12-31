using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.Pi;

/// <summary>What a line of a PI-Desktop transcript is (METRICS 4.13 <i>Lines</i>).</summary>
internal enum PiDesktopRowKind : byte
{
    /// <summary>Neither <c>message</c> nor <c>compaction</c>: ignored entirely.</summary>
    Ignored,

    /// <summary>The first line, which makes the file a PI-Desktop transcript; a later one is ignored.</summary>
    Header,

    /// <summary>A message of another role (<c>system</c>): only its time counts.</summary>
    Message,
    User,
    Assistant,

    /// <summary>An assistant row with <c>status</c> <c>streaming</c>: the unfinished part of a reply, no response.</summary>
    Streaming,
    Tool,
    Compaction,
}

/// <summary>One model call a row reports: its response key, model, normalized counts and, when the row times it, its interval.</summary>
internal readonly record struct PiDesktopCall(string Key, string? Model, TokenCounts Tokens, long? StartMs = null, long? FirstMs = null)
{
    /// <summary>One of its four token counts is above 0; a call without any gives no response.</summary>
    public bool HasUsage => Tokens.Input > 0 || Tokens.Output > 0;
}

/// <summary>What a <c>Task</c> row says of the sub-agent it started: it works on in the background, or it ended for good.</summary>
internal readonly record struct PiDesktopTask(string CallId, bool Running);

/// <summary>The facts of one PI-Desktop line that the state machine needs. Conversation text is never kept.</summary>
internal sealed class PiDesktopRow
{
    public PiDesktopRowKind Kind { get; init; }

    /// <summary>The row's <c>id</c> when it is a string.</summary>
    public string? Id { get; init; }

    /// <summary><c>createdAt</c>; null for a <c>storage</c> header.</summary>
    public long? CreatedMs { get; init; }

    /// <summary>The <c>Task</c> call whose sub-agent wrote the row; empty for the session itself.</summary>
    public string Lane { get; init; } = PiDesktopLanes.Own;

    /// <summary>A call made inside a code-mode tool that is still running: it changes no lane.</summary>
    public bool Nested { get; init; }

    /// <summary>When an assistant row's stream or a tool ended; <see cref="CreatedMs"/> for the other rows.</summary>
    public long EndMs { get; init; }

    /// <summary>An assistant row's calls: a rollup's identified operations, else its own usage; empty without usage.</summary>
    public PiDesktopCall[] Calls { get; init; } = [];

    /// <summary>The last call of an assistant row (else its status) stopped to use tools.</summary>
    public bool AsksForTools { get; init; }

    /// <summary>Side usage: a tool's image requests, a compaction's summary call. Never timed, never the agent's model.</summary>
    public PiDesktopCall[] SideCalls { get; init; } = [];

    public PiDesktopTask? Task { get; init; }

    /// <summary>The session's own tool call and its outcome (METRICS 6.10): the row is written after the tool ended.</summary>
    public (ToolCall Call, ToolOutcome Outcome)? Action { get; init; }
}
