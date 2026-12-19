using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Work;

namespace AgentSpeed.Core.MinimaxCode;

/// <summary>One session as the engine sees it (METRICS 4.24 <i>Agents and phase</i>).</summary>
/// <param name="CwdPath"><c>workspace_dir</c> (METRICS 10.6); null when it has none.</param>
/// <param name="ParentId"><c>&lt;database path&gt;#&lt;parent_session_id&gt;</c> of a sub-agent; it links only while that session is tracked (6.7).</param>
/// <param name="Work">The session's latest actions, oldest first (METRICS 6.10).</param>
internal sealed record MinimaxCodeAgent(
    string Id, string SessionId, string Project, string? CwdPath, string? Model, string? ParentId, AgentPhase Phase,
    long? InFlightStartMs, long? LastLineMs, int MalformedRows, IReadOnlyList<WorkAction> Work)
{
    public bool IsSubagent => ParentId is not null;
}

/// <summary>Receives what applying rows produced, in the order it happened (METRICS 11.10 counts calls in this order).</summary>
internal interface IMinimaxCodeSink
{
    /// <param name="stepKey">For an advisor in a step, the step whose ownership the history checks across databases.</param>
    void OnResponse(ParsedResponse response, bool isCompletion, string? stepKey = null);

    void OnCallResult(string agentId, WorkAction action);
}

/// <summary>What one read of a database holds, as METRICS 4.24 <i>Reading</i> fetches it.</summary>
/// <param name="Messages">Message rows read for the first time, in <c>id</c> order.</param>
/// <param name="Again">The pending rows read again.</param>
/// <param name="Status">The ingress status of the pending rows' turns.</param>
internal sealed record MinimaxCodeBatch(
    List<MinimaxCodeMessage> Messages, List<MinimaxCodeMessage> Again, List<MinimaxCodeToken> Tokens, List<MinimaxCodeIngress> Ingress,
    Dictionary<string, string?> Status);

/// <summary>
/// The sessions of one runtime database and the rules that turn its rows into calls, actions and phases (METRICS 4.24):
/// rows applied in time order, steps matched to their token rows, pending snapshot rows kept until they finish. Shared by
/// the live reader and the history. Not thread-safe.
/// </summary>
/// <param name="database">The database's path, the prefix of its agent ids and the owner of its keys.</param>
/// <param name="deduper">Which database owns a key (3.4); a key another database owns adds nothing here.</param>
/// <param name="wholeFile">Keep every action (history) instead of each agent's latest ones.</param>
internal sealed class MinimaxCodeSessions(string database, IDeduper deduper, bool wholeFile = false)
{
    private const string KeyPrefix = "minimaxCode:";

    /// <summary>A running app keeps the token rows of the last day once there are many: a step matches its row within its turn.</summary>
    private const int TokenLimit = 8192;
    private const long TokenWindowMs = 24 * 3_600_000;

    private static readonly string[] Ended = ["completed", "failed", "aborted"];

    private readonly Dictionary<string, MinimaxCodeSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, State> _agents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
    private readonly List<MinimaxCodeToken> _tokens = [];
    private readonly HashSet<long> _paired = [];
    private readonly HashSet<(string Session, string? Turn, MinimaxCodeCounts Counts)> _applied = [];
    private readonly Dictionary<long, (string Session, string? Turn)> _pending = [];
    private IMinimaxCodeSink? _sink;

    public string Database { get; } = database;

    /// <summary>The sessions this database reads: listed in it and not read by an earlier database of the list.</summary>
    public IReadOnlyDictionary<string, MinimaxCodeSession> Sessions => _sessions;

    /// <summary>The ids of the snapshot rows of steps whose <c>run_code</c> still runs.</summary>
    public IReadOnlyCollection<long> PendingIds => _pending.Keys;

    /// <summary>The turns of the pending rows that have one.</summary>
    public IEnumerable<string> PendingTurns => _pending.Values.Select(p => p.Turn).OfType<string>();

    public IEnumerable<string> AgentSessions => _agents.Keys;

    public IEnumerable<MinimaxCodeAgent> Agents => _agents.Values.Select(state => state.Snapshot());

    public int MalformedRows => _agents.Values.Sum(state => state.Malformed);

    public string AgentId(string session) => Database + "#" + session;

    public bool HasAgent(string session) => _agents.ContainsKey(session);

    public bool IsBusy(string session) => _agents.TryGetValue(session, out var state) && state.Phase != AgentPhase.Idle;

    public MinimaxCodeAgent? Agent(string session) => _agents.TryGetValue(session, out var state) ? state.Snapshot() : null;

    /// <summary>Today's sessions: sessions that are not sub-agents with a row today (DESIGN 5).</summary>
    public int ActiveSessionCount(long todayStartMs) =>
        _agents.Values.Count(state => state.ParentSession is null && state.LastLineMs >= todayStartMs);

    /// <summary>Adds a session this database reads; one already known keeps what was read first.</summary>
    public void AddSession(MinimaxCodeSession session) => _sessions.TryAdd(session.Id, session);

    /// <summary>The session that owns a <c>msg_id</c> held by rows of several sessions: the session of its lowest <c>id</c>.</summary>
    public void SetOwner(string msgId, string session) => _owners[msgId] = session;

    public bool KnowsOwner(string msgId) => _owners.ContainsKey(msgId);

    /// <summary>Applies one read; returns the sessions whose agent may have changed.</summary>
    public HashSet<string> Apply(MinimaxCodeBatch batch, IMinimaxCodeSink sink, bool seeded)
    {
        _sink = sink;
        var touched = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var present = batch.Again.Select(row => row.Id).ToHashSet();
            foreach (var id in _pending.Keys.Where(id => !present.Contains(id)).ToList())
            {
                _pending.Remove(id);
            }

            var events = new List<Event>();
            foreach (var row in batch.Messages)
            {
                MessageEvent(row, first: true, null, events, touched);
            }

            foreach (var row in batch.Again)
            {
                MessageEvent(row, first: false, batch.Status, events, touched);
            }

            foreach (var token in batch.Tokens)
            {
                if (!_sessions.ContainsKey(token.SessionId))
                {
                    continue;
                }

                _tokens.Add(token);
                StateOf(token.SessionId);
                touched.Add(token.SessionId);
                events.Add(new Event(token.Ts, 1, token.Id, null, EventKind.Token, Token: token));
            }

            foreach (var ingress in batch.Ingress)
            {
                if (ingress.SessionId is { } session && _agents.ContainsKey(session) && Ended.Contains(ingress.Status)
                    && ingress.CompletedMs is { } done && ingress.TurnId is { } turn)
                {
                    events.Add(new Event(done, 2, 0, turn, EventKind.Ingress, Session: session));
                }
            }

            events.Sort(Event.Compare);
            foreach (var item in events)
            {
                switch (item.Kind)
                {
                    case EventKind.Token:
                        ApplyToken(item.Token!);
                        break;
                    case EventKind.Ingress:
                        var state = _agents[item.Session!];
                        if (state.SetPhase(AgentPhase.Idle, item.Time))
                        {
                            state.Note(item.Time);
                        }

                        break;
                    default:
                        ApplyRow(item, seeded);
                        break;
                }

                if (item.Session is { } changed)
                {
                    touched.Add(changed);
                }
            }
        }
        finally
        {
            _sink = null;
        }

        if (!wholeFile && _tokens.Count > TokenLimit)
        {
            Forget();
        }

        return touched;
    }

    private void Forget()
    {
        var cut = _tokens.Max(t => t.Ts) - TokenWindowMs;
        _tokens.RemoveAll(t => t.Ts < cut);
        var kept = _tokens.Select(t => t.Id).ToHashSet();
        _paired.RemoveWhere(id => !kept.Contains(id));
        if (_applied.Count > TokenLimit)
        {
            _applied.Clear();
        }
    }

    private void MessageEvent(in MinimaxCodeMessage row, bool first, Dictionary<string, string?>? status, List<Event> events, HashSet<string> touched)
    {
        if (row.SessionId is not { } session || !_sessions.ContainsKey(session))
        {
            return;
        }

        var state = StateOf(session);
        touched.Add(session);
        if (row.TimeMs is not { } time || row.Data is not { } data)
        {
            if (first)
            {
                state.Malformed++;
                state.Note(row.TimeMs);
            }

            return;
        }

        state.Note(time);
        if (_owners.TryGetValue(row.MsgId, out var owner) && !string.Equals(owner, session, StringComparison.Ordinal))
        {
            // A fork's copy: only lastLineMs.
            _pending.Remove(row.Id);
            return;
        }

        if (data.Kind == MinimaxCodeRowKind.Pending)
        {
            var turnStatus = row.TurnId is { } turn && status is not null ? status.GetValueOrDefault(turn) : null;
            if (first || turnStatus is null or "accepted")
            {
                _pending[row.Id] = (session, row.TurnId);
            }
            else
            {
                _pending.Remove(row.Id);
            }

            return;
        }

        _pending.Remove(row.Id);
        if (data.Kind is MinimaxCodeRowKind.User or MinimaxCodeRowKind.Step or MinimaxCodeRowKind.Review)
        {
            events.Add(new Event(time, 0, row.Id, null, EventKind.Message, session, Row: row));
        }
    }

    private void ApplyToken(MinimaxCodeToken token)
    {
        var state = _agents[token.SessionId];
        if (token.TurnId is { } turn && _applied.Contains((token.SessionId, turn, token.Counts)))
        {
            return;
        }

        // A step that ended and whose tools run: its row comes after them, so it shows tools from its start.
        if (state.SetPhase(AgentPhase.Tools, token.Ts))
        {
            state.Note(token.Ts);
        }
    }

    private void ApplyRow(in Event item, bool seeded)
    {
        var state = _agents[item.Session!];
        var data = item.Row.Data!;
        if (data.Kind == MinimaxCodeRowKind.User)
        {
            state.SetPhase(AgentPhase.Generating, item.Time);
            return;
        }

        var key = KeyPrefix + item.Row.MsgId;
        if (data.Kind == MinimaxCodeRowKind.Step)
        {
            if (deduper.TryGetOwner(key, out var owner) && !string.Equals(owner, Database, StringComparison.Ordinal))
            {
                return;
            }

            ApplyStep(state, key, data, item.Row.TurnId, item.Time, seeded);
        }

        // Consultations have their own usage even on a zero-token step. Only the step emits actions and sets the phase.
        foreach (var advisor in data.Advisors)
        {
            var advisorKey = key + "#" + advisor.Id;
            var first = deduper.TryClaim(advisorKey, Database, out var owner);
            if (!first && !string.Equals(owner, Database, StringComparison.Ordinal))
            {
                continue;
            }

            // An advisor call keeps its own model for its cost; the agent shows the main model's (METRICS 4.24).
            long? start = advisor.DurationMs is { } duration ? Saturate((Int128)item.Time - duration) : null;
            _sink?.OnResponse(new ParsedResponse(advisorKey, SourceKind.MinimaxCode, state.Id, advisor.Model, start,
                item.Time, advisor.Tokens, Final: true, Provider: advisor.Provider), first, data.Kind == MinimaxCodeRowKind.Step ? key : null);
        }
    }

    private void ApplyStep(State state, string key, MinimaxCodeData data, string? turn, long time, bool seeded)
    {
        var usage = data.Usage!;
        var counts = usage.Counts;
        _applied.Add((state.SessionId, turn, counts));
        var match = Match(state.SessionId, turn, counts);
        var input = JsonScan.SaturatingAdd(JsonScan.SaturatingAdd(counts.Input, counts.CacheRead), counts.CacheWrite);
        if (input > 0 || counts.Output > 0)
        {
            var first = deduper.TryClaim(key, Database, out _);
            Call(state, key, data, usage, input, match, turn, time, first, seeded);
        }

        state.SetPhase(data.HasToolCalls ? AgentPhase.Generating : AgentPhase.Idle, time);
    }

    /// <summary>The first token row by <c>id</c> of the session and turn with the same four counts that no earlier step matched.</summary>
    private MinimaxCodeToken? Match(string session, string? turn, MinimaxCodeCounts counts)
    {
        if (turn is null)
        {
            return null;
        }

        foreach (var token in _tokens)
        {
            if (!_paired.Contains(token.Id) && token.SessionId == session && token.TurnId == turn && token.Counts == counts)
            {
                _paired.Add(token.Id);
                return token;
            }
        }

        return null;
    }

    private string? TurnModel(string session, string? turn) =>
        turn is null ? null : _tokens.FirstOrDefault(t => t.SessionId == session && t.TurnId == turn)?.Model;

    private void Call(State state, string key, MinimaxCodeData data, MinimaxCodeUsage usage, long input, MinimaxCodeToken? match,
        string? turn, long time, bool first, bool seeded)
    {
        long? start;
        long end;
        var ts = match?.Ts;
        if (!data.HasToolCalls)
        {
            end = time;
            start = usage.RequestMs is { } r ? Saturate((Int128)time - r) : ts is { } t && t <= time ? t : null;
        }
        else if (match is not null && usage.RequestMs is { } request)
        {
            start = ts;
            end = Saturate((Int128)ts!.Value + request);
        }
        else if (usage.RequestMs is { } late)
        {
            start = Saturate((Int128)time - late);
            end = time;
        }
        else
        {
            start = null;
            end = time;
        }

        long? firstMs = start is { } s && usage.DecodeMs is { } d && d <= (Int128)end - s ? end - d : null;
        var raw = match?.Model;
        if (MinimaxCodePaths.Trimmed(raw) is null)
        {
            raw = TurnModel(state.SessionId, turn);
        }

        if (MinimaxCodePaths.Trimmed(raw) is null)
        {
            raw = state.SessionModel;
        }

        var (model, provider) = MinimaxCodeModels.Split(raw);
        var counts = usage.Counts;
        var tokens = new TokenCounts(input, counts.CacheRead, counts.CacheWrite, counts.Output);
        var response = new ParsedResponse(key, SourceKind.MinimaxCode, state.Id, model, start, end, tokens, Final: true, Provider: provider)
        {
            FirstMs = firstMs,
        };
        state.Called(model);
        _sink?.OnResponse(response, first);

        foreach (var call in data.Actions)
        {
            if (state.Work.Call(new ToolCall(call.Id, call.Tool, call.Digest), end, model, seeded) && call.Ended)
            {
                state.Work.Outcome(new ToolOutcome(call.Id, call.Failed), time);
            }
        }
    }

    private State StateOf(string session)
    {
        if (!_agents.TryGetValue(session, out var state))
        {
            state = new State(this, _sessions[session]);
            _agents[session] = state;
        }

        return state;
    }

    private static long Saturate(Int128 value) => value > long.MaxValue ? long.MaxValue : value < long.MinValue ? long.MinValue : (long)value;

    private enum EventKind : byte
    {
        Message,
        Token,
        Ingress,
    }

    /// <summary>A row in the order of METRICS 4.24 <i>Phase</i>: by time, then message, token and ingress rows, each by id (turn id).</summary>
    private readonly record struct Event(
        long Time, int Class, long Id, string? Turn, EventKind Kind, string? Session = null, MinimaxCodeMessage Row = default,
        MinimaxCodeToken? Token = null)
    {
        public static int Compare(Event a, Event b)
        {
            var order = a.Time.CompareTo(b.Time);
            if (order == 0)
            {
                order = a.Class.CompareTo(b.Class);
            }

            if (order == 0)
            {
                order = a.Class == 2 ? string.CompareOrdinal(a.Turn, b.Turn) : a.Id.CompareTo(b.Id);
            }

            return order;
        }
    }

    private sealed class State
    {
        private readonly MinimaxCodeSessions _owner;
        private string? _callModel;

        public State(MinimaxCodeSessions owner, MinimaxCodeSession session)
        {
            _owner = owner;
            SessionId = session.Id;
            Id = owner.AgentId(session.Id);
            CwdPath = session.Workspace;
            var name = session.Workspace is { } workspace ? PathText.Basename(workspace) : string.Empty;
            Project = name.Length > 0 ? name : session.Id;
            ParentSession = session.ParentId;
            SessionModel = session.Model;
            Work = new WorkLog(owner.WholeFile ? null : WorkLog.MaxActions) { Completed = action => _owner._sink?.OnCallResult(Id, action) };
        }

        public string Id { get; }

        public string SessionId { get; }

        public string Project { get; }

        public string? CwdPath { get; }

        public string? ParentSession { get; }

        public string? SessionModel { get; }

        public WorkLog Work { get; }

        public AgentPhase Phase { get; private set; } = AgentPhase.Idle;

        public long? PhaseSinceMs { get; private set; }

        public long? InFlightStartMs { get; private set; }

        public long? LastLineMs { get; private set; }

        public int Malformed { get; set; }

        /// <summary>A change earlier than the one that last set the phase changes nothing.</summary>
        public bool SetPhase(AgentPhase phase, long time)
        {
            if (PhaseSinceMs is { } since && time < since)
            {
                return false;
            }

            Phase = phase;
            PhaseSinceMs = time;
            InFlightStartMs = phase == AgentPhase.Generating ? time : null;
            return true;
        }

        public void Note(long? ms)
        {
            if (ms is { } time && (LastLineMs is not { } last || time > last))
            {
                LastLineMs = time;
            }
        }

        /// <summary>The latest call's model when it has one.</summary>
        public void Called(string? model) => _callModel = model ?? _callModel;

        public MinimaxCodeAgent Snapshot() => new(Id, SessionId, Project, CwdPath, _callModel ?? MinimaxCodeModels.Split(SessionModel).Model,
            ParentSession is { } parent ? _owner.AgentId(parent) : null, Phase, InFlightStartMs, LastLineMs, Malformed, Work.Actions);
    }

    private bool WholeFile => wholeFile;
}

/// <summary>Model keys (METRICS 4.24 <i>Model</i>).</summary>
internal static class MinimaxCodeModels
{
    /// <summary>
    /// <c>&lt;provider&gt;/&lt;model&gt;</c> when the value, trimmed, has a <c>/</c> that is neither its first nor its last character;
    /// any other value is the model without a provider; blank is none.
    /// </summary>
    public static (string? Model, string? Provider) Split(string? raw)
    {
        if (MinimaxCodePaths.Trimmed(raw) is not { } value)
        {
            return (null, null);
        }

        var slash = value.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < value.Length - 1 ? (value[(slash + 1)..], value[..slash]) : (value, null);
    }
}
