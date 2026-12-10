using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.CommandCode;

/// <summary>An entry by its <c>type</c> (METRICS 4.22 Record classification).</summary>
internal enum CommandCodeEntryKind : byte
{
    Other,

    /// <summary>The <c>session</c> header.</summary>
    Session,

    /// <summary><c>message</c> with an object <c>message</c>.</summary>
    Message,
    EffortChange,
    ModelChange,
}

internal enum CommandCodeRole : byte
{
    Other,
    User,
    Assistant,
}

/// <summary>What the parser needs of one transcript line. Conversation text is never kept.</summary>
internal struct CommandCodeLine
{
    public LineStatus Status;
    public CommandCodeEntryKind Kind;

    /// <summary>The entry <c>id</c> when it is a string, an empty one included.</summary>
    public string? Id;

    /// <summary>The entry's or the header's <c>timestamp</c> (METRICS 3.1); null when absent or not one.</summary>
    public long? TimestampMs;

    /// <summary>The header's <c>version</c> is the number 3, the only format these rules read.</summary>
    public bool Supported;

    /// <summary>The header's <c>cwd</c> when it is a string.</summary>
    public string? Cwd;

    public CommandCodeRole Role;

    /// <summary><c>message.meta.createdAt</c> truncated, when it is a finite number above 0.</summary>
    public long? CreatedMs;

    /// <summary><c>message.content</c> is an array with a block of type <c>tool_use</c>.</summary>
    public bool HasToolUse;

    /// <summary><c>message.content</c> is an array with a block of type <c>tool_result</c>.</summary>
    public bool HasToolResult;

    /// <summary>The <c>usage</c> object's tokens when one of its four counts is above 0; null otherwise.</summary>
    public TokenCounts? Tokens;

    /// <summary>The entry's <c>model</c> when it is a non-empty string.</summary>
    public string? Model;

    /// <summary>The entry's <c>effort</c> when it is a string.</summary>
    public string? Effort;

    /// <summary>An assistant message's <c>tool_use</c> calls or a user message's <c>tool_result</c> results (METRICS 6.10).</summary>
    public Work.LineTools Tools;
}
