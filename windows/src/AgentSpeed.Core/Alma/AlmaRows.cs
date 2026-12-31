using System.Globalization;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

/// <summary>A row's five counts as token values (METRICS 3.2, 4.25 <i>Values</i>).</summary>
internal readonly record struct AlmaCounts(long Input, long Output, long Cached, long CacheWrite, long Reasoning)
{
    /// <summary>The counts without the other's; null when one of them is below the other's.</summary>
    public AlmaCounts? Minus(AlmaCounts other) =>
        Input >= other.Input && Output >= other.Output && Cached >= other.Cached && CacheWrite >= other.CacheWrite && Reasoning >= other.Reasoning
            ? Rest(other)
            : null;

    /// <summary>Each count less the other's, at least 0.</summary>
    public AlmaCounts Rest(AlmaCounts other) => new(
        Math.Max(0, Input - other.Input), Math.Max(0, Output - other.Output), Math.Max(0, Cached - other.Cached),
        Math.Max(0, CacheWrite - other.CacheWrite), Math.Max(0, Reasoning - other.Reasoning));

    public AlmaCounts Plus(AlmaCounts other) => new(
        JsonScan.SaturatingAdd(Input, other.Input), JsonScan.SaturatingAdd(Output, other.Output), JsonScan.SaturatingAdd(Cached, other.Cached),
        JsonScan.SaturatingAdd(CacheWrite, other.CacheWrite), JsonScan.SaturatingAdd(Reasoning, other.Reasoning));
}

/// <summary>An op (<c>agent_op_traces</c>): a turn of a thread or a run of a sub-agent.</summary>
/// <param name="Thread"><c>thread_id</c>; null when blank. A sub-agent's is the thread that started it.</param>
/// <param name="Counts">Running totals of its steps, those Alma has deleted since included.</param>
/// <param name="EndedMs"><c>ended_at</c>, else <c>updated_at</c>.</param>
/// <param name="Date">The UTC date it started on; null without a valid time.</param>
internal sealed record AlmaOp(
    long RowId, string Id, string? Thread, bool IsSubagent, string? Model, string? ProviderId, bool IsRunning, long StepCount, AlmaCounts Counts,
    long? StartedMs, long? EndedMs, string? Date)
{
    /// <summary>The part of its agent's id after <c>&lt;database path&gt;#</c>.</summary>
    public string Agent => IsSubagent ? Id : Thread ?? Id;
}

/// <summary>A step (<c>agent_op_trace_steps</c>): one finished model request of an op.</summary>
/// <param name="DurationMs">The time since the op's previous step, with the run time of the tools a <c>call_tool</c> step called.</param>
internal sealed record AlmaStep(long RowId, string Id, string Op, string? Type, AlmaCounts Counts, long? DurationMs, long? CreatedMs)
{
    /// <summary>Its tools have run when Alma writes it, so the next request follows.</summary>
    public bool CalledTool => Type == "call_tool";
}

/// <summary>An aux row, or a usage row whose message has no op.</summary>
/// <param name="Thread"><c>thread_id</c>; null when blank.</param>
/// <param name="Counts">The part no step holds (METRICS 4.25 <i>Turn totals</i>); all 0 when nothing is left.</param>
/// <param name="WrittenMs">When a usage row was written, the end of its turn; null for an aux row.</param>
/// <param name="Date">The UTC date of its time; null without a valid one.</param>
internal sealed record AlmaUsageRow(
    long RowId, string Id, string? Thread, string? Model, AlmaCounts Counts, long? TimeMs, long? WrittenMs, string? Date);

/// <summary>What the agents of a thread take from its row and its workspace.</summary>
/// <param name="Folder">The folder of its project; null for a chat without one.</param>
/// <param name="SideParent">The thread a side chat is beside.</param>
internal sealed record AlmaThread(string? Folder, string? SideParent);

/// <summary>The newest row seen of a table, which tells whether <c>rowid</c>s still name the same rows.</summary>
internal readonly record struct AlmaPosition(long RowId, string? Id);

/// <summary>Which rows of a table a read takes: those above a <c>rowid</c>, those from a UTC date on (compared as text), or all.</summary>
internal readonly record struct AlmaSelection(long? After = null, string? From = null);

/// <summary>The row counts of one UTC date (METRICS 4.25 <i>History</i>).</summary>
internal readonly record struct AlmaDateStats(long Ops, long StepCount, long Steps, long Aux, long Usage)
{
    /// <summary>A date that has fewer rows than when it was analysed lost them to Alma's clean-up.</summary>
    public long Rows => Steps + Aux + Usage;

    /// <summary>All counts in one number.</summary>
    public long Identity =>
        unchecked((long)KeyHash.Fnv1a(string.Create(CultureInfo.InvariantCulture, $"{Ops}|{StepCount}|{Steps}|{Aux}|{Usage}")));
}
