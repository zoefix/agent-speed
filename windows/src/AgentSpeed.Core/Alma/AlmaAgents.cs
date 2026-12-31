using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

/// <summary>One Alma thread or run of a sub-agent as the engine sees it (METRICS 4.25 <i>Agents and phase</i>).</summary>
/// <param name="Project">The last part of the project folder's path; <see cref="AlmaCalls.NoProject"/> for a chat without a project.</param>
/// <param name="CwdPath">That folder (METRICS 10.6); null without a project.</param>
/// <param name="ParentId">
/// The agent it names as its parent, tracked or not: a sub-agent's thread, the thread a side chat is beside (METRICS 6.7).
/// </param>
internal sealed record AlmaAgent(
    string Id, string Project, string? CwdPath, string? Model, string? ParentId, bool IsSubagent, AgentPhase Phase, long? InFlightStartMs,
    long? LastLineMs, int MalformedRows);

/// <summary>The rows of one read, fetched in one snapshot before anything is applied.</summary>
/// <param name="Ops">Ops read for the first time and ops read again.</param>
/// <param name="Rows">The aux rows, then the usage rows.</param>
internal sealed record AlmaRead(
    IReadOnlyList<AlmaOp> Ops, IReadOnlyList<AlmaStep> Steps, IReadOnlyList<AlmaUsageRow> Rows, IReadOnlyDictionary<string, AlmaThread> Threads,
    AlmaProviders Providers);

/// <summary>
/// The agents of one database (METRICS 4.25 <i>Agents and phase</i>): its threads and the runs of sub-agents, their phases from ops, steps
/// and usage rows. A step is written after its tools ran, so running tools and the next request are not told apart: there is no tools
/// phase.
/// </summary>
internal sealed class AlmaAgents(string path)
{
    /// <summary>What happened at one time, in this order: op starts, steps, usage rows, op ends.</summary>
    private enum EventKind : byte
    {
        OpStart,
        Step,
        Reply,
        OpEnd,
    }

    private readonly record struct Event(long Ms, EventKind Kind, long RowId, string Agent, AgentPhase Phase, string? Op);

    private sealed class State(bool isSubagent)
    {
        public bool IsSubagent { get; } = isSubagent;

        public string? Folder { get; set; }

        /// <summary>The thread it names as its parent.</summary>
        public string? Parent { get; set; }

        public string? Model { get; set; }

        /// <summary>Start and <c>rowid</c> of the op the model is from.</summary>
        public (long Ms, long RowId) ModelAt { get; set; } = (long.MinValue, 0);

        public AgentPhase Phase { get; set; } = AgentPhase.Idle;

        /// <summary>The time of the event that last set the phase, and its op.</summary>
        public long? PhaseMs { get; set; }

        public string? PhaseOp { get; set; }

        public long? LastLineMs { get; set; }

        public int Malformed { get; set; }
    }

    private readonly Dictionary<string, State> _states = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ops = new(StringComparer.Ordinal);

    public IEnumerable<string> AgentIds => _states.Keys.Select(Id);

    public IEnumerable<AlmaAgent> Agents => _states.Keys.Select(Agent);

    public int MalformedRows => _states.Values.Sum(s => s.Malformed);

    /// <summary>The ops that set the phase of the agents that are not idle.</summary>
    public IEnumerable<string> BusyOps => _states.Values.Where(s => s.Phase != AgentPhase.Idle).Select(s => s.PhaseOp).OfType<string>();

    /// <summary>Today's sessions: threads with an op or a step today, sub-agents not counted (DESIGN 5).</summary>
    public int ActiveSessionCount(long todayStartMs) => _states.Values.Count(s => !s.IsSubagent && s.LastLineMs >= todayStartMs);

    public AlmaAgent Agent(string name)
    {
        var state = _states[name];
        var project = state.Folder is { } folder ? PathText.Basename(folder) : string.Empty;
        return new AlmaAgent(Id(name), project.Length > 0 ? project : AlmaCalls.NoProject, state.Folder, state.Model,
            state.Parent is { } parent && parent != name ? Id(parent) : null, state.IsSubagent, state.Phase,
            state.Phase == AgentPhase.Generating ? state.PhaseMs : null, state.LastLineMs, state.Malformed);
    }

    /// <summary>Applies one read; returns its calls in time order and the agents whose state may have changed, by name.</summary>
    /// <param name="owns">This database may read the thread or run (METRICS 2.1 <i>Databases</i>).</param>
    public (List<ParsedResponse> Calls, HashSet<string> Touched) Apply(AlmaRead read, Func<string, bool> owns)
    {
        var calls = new List<ParsedResponse>();
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var events = new List<Event>();
        var ops = new Dictionary<string, AlmaOp>(StringComparer.Ordinal);
        foreach (var op in read.Ops.Where(op => !read.Providers.IsOtherAgent(op.ProviderId) && owns(op.Agent)))
        {
            ops[op.Id] = op;
            touched.Add(op.Agent);
            if (!_states.TryGetValue(op.Agent, out var state))
            {
                _states.Add(op.Agent, state = new State(op.IsSubagent));
            }

            Describe(state, op, read);
            if (_ops.Add(op.Id))
            {
                if (op.StartedMs is { } started)
                {
                    events.Add(new Event(started, EventKind.OpStart, op.RowId, op.Agent, AgentPhase.Generating, op.Id));
                }
                else
                {
                    state.Malformed++;
                }
            }

            if (!op.IsRunning && op.EndedMs is { } ended)
            {
                events.Add(new Event(ended, EventKind.OpEnd, op.RowId, op.Agent, AgentPhase.Idle, op.Id));
            }
        }

        foreach (var step in read.Steps)
        {
            if (!ops.TryGetValue(step.Op, out var op))
            {
                continue;
            }

            if (step.CreatedMs is not { } created)
            {
                _states[op.Agent].Malformed++;
                continue;
            }

            events.Add(new Event(created, EventKind.Step, step.RowId, op.Agent, step.CalledTool ? AgentPhase.Generating : AgentPhase.Idle, op.Id));
            Add(AlmaCalls.Response(step, op, path, read.Providers));
        }

        foreach (var row in read.Rows)
        {
            if (read.Providers.IsOtherAgent(AlmaCalls.Split(row.Model).ProviderId) || (row.Thread is { } named && !owns(named)))
            {
                continue;
            }

            Add(AlmaCalls.Response(row, path, read.Providers));

            // The end of a steered turn, whose op stays running. A row alone never makes an agent.
            if (row.Thread is { } thread && row.WrittenMs is { } written && _states.ContainsKey(thread))
            {
                touched.Add(thread);
                events.Add(new Event(written, EventKind.Reply, row.RowId, thread, AgentPhase.Idle, null));
            }
        }

        foreach (var item in events.OrderBy(e => e.Ms).ThenBy(e => e.Kind).ThenBy(e => e.RowId))
        {
            Apply(_states[item.Agent], item);
        }

        calls.Sort(AlmaCalls.InTimeOrder);
        return (calls, touched);

        void Add(ParsedResponse? call)
        {
            if (call is not null)
            {
                calls.Add(call);
            }
        }
    }

    private string Id(string name) => path + "#" + name;

    /// <summary>Its thread's project and side chat as they are now, and the model of its latest op that names one.</summary>
    private static void Describe(State state, AlmaOp op, AlmaRead read)
    {
        var thread = op.Thread is { } id ? read.Threads.GetValueOrDefault(id) : null;
        state.Folder = thread?.Folder;
        state.Parent = op.IsSubagent ? op.Thread : thread?.SideParent;
        if (AlmaCalls.ModelOf(op, read.Providers).Model is { } model && op.StartedMs is { } started && (started, op.RowId).CompareTo(state.ModelAt) >= 0)
        {
            (state.Model, state.ModelAt) = (model, (started, op.RowId));
        }
    }

    /// <summary>An event earlier than the one that last set the phase changes nothing but the time of the last line.</summary>
    private static void Apply(State state, in Event item)
    {
        state.LastLineMs = Math.Max(state.LastLineMs ?? item.Ms, item.Ms);
        if (state.PhaseMs is not { } since || item.Ms >= since)
        {
            (state.Phase, state.PhaseMs, state.PhaseOp) = (item.Phase, item.Ms, item.Op);
        }
    }
}
