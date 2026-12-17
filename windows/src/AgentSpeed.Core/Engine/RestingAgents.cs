namespace AgentSpeed.Core.Engine;

/// <summary>
/// What the boards' resting rows are chosen from (DESIGN 2c, <i>Resting rows</i>): per (host, source) cell, its
/// <see cref="PerCell"/> latest root agents of today — not sub-agents, without a parent link to a tracked agent,
/// <c>lastLineMs ≥ todayStartMs</c> — by <c>lastLineMs</c> descending, then id (ordinal). A board shows resting rows only
/// while none of its cells has an agent in the agents list (METRICS 6.7), so only such quiet cells are given. A cell is
/// chosen again only after something of it changed or a response left one of its agents' samples; a busy cell is left
/// alone until it goes quiet.
/// </summary>
internal sealed class RestingAgents
{
    public const int PerCell = 5;

    private readonly Dictionary<HostSource, Cell> _cells = [];
    private readonly HashSet<HostSource> _changed = [];
    private readonly HashSet<HostSource> _listed = [];
    private readonly HashSet<string> _cameOrWent = new(StringComparer.Ordinal);
    private bool _stale = true;
    private IReadOnlyList<AgentFrame> _frames = [];

    /// <summary>An agent of the cell, or a response of one, changed.</summary>
    public void Changed(in AgentInfo agent) => _changed.Add(CellOf(agent));

    /// <summary>An agent came or went: agents whose parent link names it may become, or stop being, roots.</summary>
    public void CameOrWent(in AgentInfo agent)
    {
        _changed.Add(CellOf(agent));
        _cameOrWent.Add(agent.Id);
    }

    /// <summary>Anything of every cell may have changed (the day, the baselines, a removed host).</summary>
    public void Reset() => _stale = true;

    /// <summary>
    /// The candidates of the cells without a listed agent, latest first; the same list while nothing changed.
    /// </summary>
    /// <param name="listed">The agents list of this instant (METRICS 6.7).</param>
    /// <param name="describe">An agent's idle frame and when its score next changes (a response leaves its sample).</param>
    public IReadOnlyList<AgentFrame> Update(
        IReadOnlyDictionary<string, AgentInfo> agents,
        IReadOnlyList<AgentFrame> listed,
        long todayStartMs,
        long nowMs,
        Func<AgentInfo, (AgentFrame Frame, long ChangesAtMs)> describe)
    {
        _listed.Clear();
        foreach (var frame in listed)
        {
            _listed.Add(CellOf(frame.Info));
        }

        MarkChildren(agents);
        var changed = Choose(agents, todayStartMs, nowMs, describe);
        foreach (var (cell, entry) in _cells)
        {
            var shown = !_listed.Contains(cell);
            changed |= entry.Shown != shown;
            entry.Shown = shown;
        }

        if (changed)
        {
            var frames = new List<AgentFrame>();
            foreach (var entry in _cells.Values)
            {
                if (entry.Shown)
                {
                    frames.AddRange(entry.Frames);
                }
            }

            frames.Sort(static (a, b) => Latest(a.Info, b.Info));
            _frames = frames;
        }

        return _frames;
    }

    /// <summary>A root of today (DESIGN 2c, <i>Resting rows</i>: Who).</summary>
    public static bool IsCandidate(in AgentInfo agent, IReadOnlyDictionary<string, AgentInfo> agents, long todayStartMs) =>
        !agent.IsSubagent
        && agent.LastLineMs >= todayStartMs
        && (agent.ParentId is not { } parent || string.Equals(parent, agent.Id, StringComparison.Ordinal) || !agents.ContainsKey(parent));

    private static HostSource CellOf(in AgentInfo agent) => new(agent.Host, agent.Source);

    /// <summary>Latest line first, then id (ordinal).</summary>
    private static int Latest(in AgentInfo a, in AgentInfo b)
    {
        var byLine = (b.LastLineMs ?? long.MinValue).CompareTo(a.LastLineMs ?? long.MinValue);
        return byLine != 0 ? byLine : string.CompareOrdinal(a.Id, b.Id);
    }

    private void MarkChildren(IReadOnlyDictionary<string, AgentInfo> agents)
    {
        if (_cameOrWent.Count == 0)
        {
            return;
        }

        if (!_stale)
        {
            foreach (var agent in agents.Values)
            {
                if (agent.ParentId is { } parent && _cameOrWent.Contains(parent))
                {
                    _changed.Add(CellOf(agent));
                }
            }
        }

        _cameOrWent.Clear();
    }

    /// <summary>Chooses the quiet cells that need it again in one pass over the agents; true when any was chosen.</summary>
    private bool Choose(IReadOnlyDictionary<string, AgentInfo> agents, long todayStartMs, long nowMs,
        Func<AgentInfo, (AgentFrame Frame, long ChangesAtMs)> describe)
    {
        var all = _stale;
        HashSet<HostSource>? due = null;
        if (all)
        {
            _stale = false;
            _cells.Clear();
            _changed.Clear();
            _changed.UnionWith(_listed);
        }
        else
        {
            foreach (var cell in _changed)
            {
                if (!_listed.Contains(cell))
                {
                    (due ??= []).Add(cell);
                }
            }

            foreach (var (cell, entry) in _cells)
            {
                if (!_listed.Contains(cell) && nowMs >= entry.ChangesAtMs)
                {
                    (due ??= []).Add(cell);
                }
            }

            if (due is null)
            {
                return false;
            }

            foreach (var cell in due)
            {
                _cells.Remove(cell);
                _changed.Remove(cell);
            }
        }

        var picks = new Dictionary<HostSource, List<AgentInfo>>();
        foreach (var agent in agents.Values)
        {
            var cell = CellOf(agent);
            if (_listed.Contains(cell) || (!all && !due!.Contains(cell)) || !IsCandidate(agent, agents, todayStartMs))
            {
                continue;
            }

            if (!picks.TryGetValue(cell, out var best))
            {
                picks[cell] = best = new List<AgentInfo>(PerCell + 1);
            }

            Keep(best, agent);
        }

        foreach (var (cell, best) in picks)
        {
            var frames = new AgentFrame[best.Count];
            var changesAtMs = long.MaxValue;
            for (var i = 0; i < best.Count; i++)
            {
                (frames[i], var at) = describe(best[i]);
                changesAtMs = Math.Min(changesAtMs, at);
            }

            _cells[cell] = new Cell(frames, changesAtMs);
        }

        return true;
    }

    /// <summary>Inserts <paramref name="agent"/> in order and keeps the first <see cref="PerCell"/>.</summary>
    private static void Keep(List<AgentInfo> best, in AgentInfo agent)
    {
        var at = best.Count;
        while (at > 0 && Latest(agent, best[at - 1]) < 0)
        {
            at--;
        }

        if (at >= PerCell)
        {
            return;
        }

        best.Insert(at, agent);
        if (best.Count > PerCell)
        {
            best.RemoveAt(PerCell);
        }
    }

    private sealed class Cell(AgentFrame[] frames, long changesAtMs)
    {
        public AgentFrame[] Frames { get; } = frames;

        public long ChangesAtMs { get; } = changesAtMs;

        public bool Shown { get; set; }
    }
}
