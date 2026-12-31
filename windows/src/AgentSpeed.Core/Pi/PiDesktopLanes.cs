namespace AgentSpeed.Core.Pi;

/// <summary>
/// The work state of a PI-Desktop session (METRICS 4.13 <i>Work state</i>): its own lane and one per sub-agent, named by the
/// <c>Task</c> call that started it, each generating or running tools since a time while it works.
/// </summary>
internal sealed class PiDesktopLanes
{
    /// <summary>The session's own lane.</summary>
    public const string Own = "";

    private readonly Dictionary<string, (AgentPhase Phase, long SinceMs)> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    private long? _endedMs;

    /// <summary>
    /// The agent's phase: generating while a lane is, else running tools while a lane is, since the latest of their starts; else
    /// idle since the latest end.
    /// </summary>
    public (AgentPhase Phase, long? SinceMs) State =>
        Latest(AgentPhase.Generating) is { } generating ? (AgentPhase.Generating, generating)
        : Latest(AgentPhase.Tools) is { } tools ? (AgentPhase.Tools, tools)
        : (AgentPhase.Idle, _endedMs);

    public void Set(string lane, AgentPhase phase, long sinceMs)
    {
        if (!_settled.Contains(lane))
        {
            _open[lane] = (phase, sinceMs);
        }
    }

    public void End(string lane, long atMs)
    {
        if (_settled.Contains(lane))
        {
            return;
        }

        _open.Remove(lane);
        _endedMs = _endedMs is { } ended ? Math.Max(ended, atMs) : atMs;
    }

    /// <summary>The sub-agent ended for good: later rows of it (a rewritten <c>Task</c> row stands before them) change nothing.</summary>
    public void Settle(string lane, long atMs)
    {
        End(lane, atMs);
        _settled.Add(lane);
    }

    /// <summary>The user wrote to the session: no sub-agent works any more.</summary>
    public void EndSubagents()
    {
        foreach (var lane in _open.Keys.Where(lane => lane.Length > 0).ToList())
        {
            _open.Remove(lane);
        }
    }

    private long? Latest(AgentPhase phase)
    {
        long? latest = null;
        foreach (var (lanePhase, sinceMs) in _open.Values)
        {
            if (lanePhase == phase && (latest is not { } known || sinceMs > known))
            {
                latest = sinceMs;
            }
        }

        return latest;
    }
}
