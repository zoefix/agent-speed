using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary>One OpenBitFun session as the engine sees it (METRICS 4.21 <i>Sessions</i>).</summary>
/// <param name="Id">The session folder, or <c>&lt;ledger&gt;#&lt;session id&gt;</c> for a session no home has a folder for.</param>
/// <param name="CwdPath"><c>workspacePath</c> (METRICS 10.6); null when blank.</param>
/// <param name="ParentId">The agent of <c>relationship.parentSessionId</c> while that session is tracked (6.7).</param>
/// <param name="PhaseSinceMs">The time of the phase.</param>
internal sealed record OpenBitFunAgent(
    string Id, string SessionId, string Project, string? CwdPath, string? Model, string? ParentId, bool IsSubagent, AgentPhase Phase,
    long? PhaseSinceMs, long? InFlightStartMs, long? LastLineMs);

/// <summary>What one read changed.</summary>
internal sealed class OpenBitFunUpdate
{
    /// <summary>Upserts in order; a key again replaces the stored response (METRICS 4.4). Completion: the key's first emission.</summary>
    public List<(ParsedResponse Response, bool Completion)> Responses { get; } = [];

    /// <summary>Agent id → state, for agents whose state changed.</summary>
    public Dictionary<string, OpenBitFunAgent> Agents { get; } = new(StringComparer.Ordinal);

    public List<string> Removed { get; } = [];

    /// <summary>A startup read: it counts but raises no live event.</summary>
    public bool Seeded { get; set; }

    public bool Changed => Responses.Count > 0 || Agents.Count > 0 || Removed.Count > 0;
}

/// <summary>Which session folders a live read looks at for changes.</summary>
internal enum OpenBitFunScope : byte
{
    /// <summary>Every session folder of every home (rediscovery).</summary>
    All,

    /// <summary>The folders named by changed paths.</summary>
    Named,

    /// <summary>The tracked sessions that are active or changed recently (the 1-second fallback).</summary>
    Recent,
}

/// <summary>
/// OpenBitFun's ledgers and session folders over one location list (METRICS 4.21): records keyed and deduplicated across the
/// ledgers, timed from their session's turn files and metadata, emitted again when their timing becomes exact (<i>Updates</i>),
/// and one agent per tracked session. A settled record keeps only its key, so a live read works on the records that can still
/// change. <see cref="Complete"/> is the analysis, <see cref="Startup"/> the startup read and <see cref="Cycle"/> one live read.
/// Not thread-safe: owned by the monitor thread.
/// </summary>
internal sealed class OpenBitFunReader(IReadOnlyList<OpenBitFunRoot> roots, IDeduper? deduper = null)
{
    private const string ClaimOwner = "openbitfun";

    /// <summary>The 1-second fallback looks at sessions with activity this recent (the watcher and rediscovery cover the rest).</summary>
    private const long ActiveWindowMs = 15 * 60_000;

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _waiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentState> _agents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LedgerFileState> _files = new(StringComparer.Ordinal);
    private readonly List<string> _unreadable = [];
    private readonly HashSet<string> _unread = new(StringComparer.Ordinal);
    private readonly OpenBitFunIndex _index = new();
    private HashSet<string> _knownLedgers = new(StringComparer.Ordinal);
    private HashSet<string> _knownHomes = new(StringComparer.Ordinal);
    private long _sequence;

    public IReadOnlyList<OpenBitFunRoot> Roots { get; } = roots;

    public IReadOnlyList<string> Ledgers { get; private set; } = [];

    public IReadOnlyList<string> Homes { get; private set; } = [];

    /// <summary>Detected: a ledger or a home exists (METRICS 4.21).</summary>
    public bool Detected => Ledgers.Count > 0 || Homes.Count > 0;

    /// <summary>
    /// <c>todayStartMs − 15 min</c> of the day being read (METRICS 4.21 <i>Reading</i>, <i>Settled</i>): a skipped ledger file or a new
    /// root is read with it, and a record ending before it is settled. The startup read sets it; the source keeps it current.
    /// </summary>
    public long? WindowStartMs { get; set; }

    /// <summary>Ledger files listed by the startup read.</summary>
    public int FilesDiscovered { get; private set; }

    /// <summary>Ledger files read, and their bytes.</summary>
    public int FilesRead { get; private set; }

    public long BytesRead { get; private set; }

    /// <summary>The ledger files whose last read did not parse, in reading order.</summary>
    public IReadOnlyList<string> Unreadable => _unreadable;

    public int UnreadableCount => _unreadable.Count;

    /// <summary>Malformed records of every ledger file as last read.</summary>
    public long MalformedRows => _files.Values.Sum(f => (long)f.Malformed);

    /// <summary>Records that can still change: waiting, or emitted untimed or with their usage time while their turn runs.</summary>
    public int OpenRecords => _open.Values.Sum(list => list.Count);

    /// <summary>Malformed records per ledger that had a file read.</summary>
    public Dictionary<string, int> MalformedByLedger()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in _files.Values.Where(f => f.Read))
        {
            counts[file.Ledger] = counts.GetValueOrDefault(file.Ledger) + file.Malformed;
        }

        return counts;
    }

    /// <summary>The keys waiting for their turn to end, in reading order.</summary>
    public IEnumerable<string> WaitingKeys => _waiting.Values.OrderBy(e => e.Sequence).Select(e => e.Key);

    public IEnumerable<OpenBitFunAgent> Agents => _agents.Values.Select(a => a.Snapshot());

    public IEnumerable<string> AgentIds => _agents.Keys;

    /// <summary>Sessions with a response today, sub-agents not counted (METRICS 4.21 <i>Detected</i>).</summary>
    public int ActiveSessionCount(long todayStartMs) =>
        _agents.Values.Count(a => !a.IsSubagent && a.LatestEndMs is { } end && end >= todayStartMs);

    private void Discover() => (Ledgers, Homes) = OpenBitFunPaths.Resolve(Roots);

    private void RememberRoots() =>
        (_knownLedgers, _knownHomes) = (Ledgers.ToHashSet(StringComparer.Ordinal), Homes.ToHashSet(StringComparer.Ordinal));

    /// <summary>The analysis (METRICS 8): every ledger file of every ledger, without waiting.</summary>
    public OpenBitFunUpdate Complete()
    {
        Discover();
        _index.Refresh(Homes);
        var update = new OpenBitFunUpdate { Seeded = true };
        var fresh = new List<Entry>();
        foreach (var ledger in Ledgers)
        {
            foreach (var file in OpenBitFunLedger.Files(ledger))
            {
                fresh.AddRange(ReadFile(ledger, file, lookUp: false));
            }
        }

        foreach (var entry in fresh)
        {
            Evaluate(entry, null, null, update);
        }

        Finish(update, _agents.Values);
        return update;
    }

    /// <summary>
    /// The startup read (METRICS 4.21 <i>Reading</i>): the ledger files modified since <paramref name="sinceMs"/> (todayStartMs − 15 min),
    /// then the session folders tracked by then; records ending before the window emit nothing.
    /// </summary>
    public OpenBitFunUpdate Startup(long sinceMs, long nowMs)
    {
        Discover();
        _index.Refresh(Homes);
        RememberRoots();
        WindowStartMs = sinceMs;
        var update = new OpenBitFunUpdate { Seeded = true };
        var fresh = new List<Entry>();
        foreach (var ledger in Ledgers)
        {
            foreach (var file in OpenBitFunLedger.Files(ledger))
            {
                FilesDiscovered++;
                if (file.Stamp.ModifiedMs >= sinceMs)
                {
                    fresh.AddRange(ReadFile(ledger, file, lookUp: false));
                }
                else
                {
                    Skip(ledger, file);
                }
            }
        }

        foreach (var session in _index.Sessions.Values)
        {
            if (session.MetadataStamp is { } stamp && stamp.ModifiedMs >= sinceMs)
            {
                Track(session);
            }
        }

        foreach (var entry in fresh)
        {
            Evaluate(entry, nowMs, sinceMs, update);
        }

        Finish(update, _agents.Values);
        return update;
    }

    /// <summary>
    /// One live read (METRICS 4.21 <i>Reading</i>, <i>Updates</i>): ledger files that changed are read again and their new records
    /// processed (a file the startup read skipped with <see cref="WindowStartMs"/>); a ledger or home that appeared is read as at
    /// startup; a session folder whose metadata changed is tracked, a tracked one whose files changed is read again; the records
    /// not yet settled of a changed session, and every waiting one, are tried again.
    /// </summary>
    /// <param name="named">For <see cref="OpenBitFunScope.Named"/>: the session folders named by changed paths.</param>
    /// <param name="ledgers">Whether ledger files are looked at (a rediscovery and the fallback always look).</param>
    public OpenBitFunUpdate Cycle(long nowMs, OpenBitFunScope scope, IEnumerable<string>? named = null, bool ledgers = true)
    {
        HashSet<string> newLedgers = [], newHomes = [];
        if (scope == OpenBitFunScope.All)
        {
            Discover();
            newLedgers = Ledgers.Where(l => !_knownLedgers.Contains(l)).ToHashSet(StringComparer.Ordinal);
            newHomes = Homes.Where(h => !_knownHomes.Contains(h)).ToHashSet(StringComparer.Ordinal);
        }

        // The session folders first, so records read now find a session that appeared with them.
        var changed = ChangedSessions(nowMs, scope, named, newHomes);
        var update = new OpenBitFunUpdate();
        var candidates = new HashSet<Entry>();
        var windowed = new HashSet<Entry>();
        if (ledgers || scope != OpenBitFunScope.Named)
        {
            foreach (var ledger in Ledgers)
            {
                var appeared = newLedgers.Contains(ledger);
                foreach (var file in OpenBitFunLedger.Files(ledger))
                {
                    var known = _files.TryGetValue(file.Path, out var state);
                    if (appeared && !known && file.Stamp.ModifiedMs < WindowStartMs)
                    {
                        Skip(ledger, file);
                    }
                    else if (!known || state!.Stamp != file.Stamp)
                    {
                        var keys = ReadFile(ledger, file, lookUp: true);
                        candidates.UnionWith(keys);
                        if (appeared || _unread.Contains(file.Path) || (known && !state!.Read))
                        {
                            windowed.UnionWith(keys);
                        }
                    }
                }
            }
        }

        foreach (var session in changed)
        {
            Track(session);
        }

        if (scope == OpenBitFunScope.All)
        {
            RememberRoots();
        }

        var touched = new HashSet<AgentState>();
        foreach (var session in changed)
        {
            if (_agents.TryGetValue(session.Folder, out var agent))
            {
                touched.Add(agent);
            }

            if (_open.TryGetValue(session.SessionId, out var open) && _index.Find(session.SessionId) == session)
            {
                candidates.UnionWith(open);
            }
        }

        candidates.UnionWith(_waiting.Values);
        foreach (var entry in candidates.OrderBy(e => e.Sequence))
        {
            if (Evaluate(entry, nowMs, windowed.Contains(entry) ? WindowStartMs : null, update) is { } agent)
            {
                touched.Add(agent);
            }
        }

        if (scope == OpenBitFunScope.All)
        {
            SettleBeforeWindow(touched);
        }

        Finish(update, touched);
        return update;
    }

    /// <summary>The agent of a record: its session folder (looked up when a live read finds a new id), else <c>&lt;ledger&gt;#&lt;id&gt;</c>.</summary>
    private AgentState AgentOf(string ledger, string sessionId, bool lookUp)
    {
        var session = lookUp ? _index.Lookup(sessionId, Homes) : _index.Find(sessionId);
        var id = session?.Folder ?? ledger + "#" + sessionId;
        if (!_agents.TryGetValue(id, out var agent))
        {
            agent = new AgentState(id, sessionId, session);
            agent.NoteTurns();
            _agents[id] = agent;
        }

        return agent;
    }

    private void Track(OpenBitFunSession session)
    {
        if (!_agents.TryGetValue(session.Folder, out var agent))
        {
            _agents[session.Folder] = agent = new AgentState(session.Folder, session.SessionId, session);
        }

        agent.Session = session;
        agent.NoteTurns();
    }

    /// <summary>
    /// The session folders whose metadata changed (new ones included) or, tracked ones, whose turn files changed. A session of a home
    /// that appeared is tracked by the startup rule.
    /// </summary>
    private List<OpenBitFunSession> ChangedSessions(long nowMs, OpenBitFunScope scope, IEnumerable<string>? named, HashSet<string> newHomes)
    {
        var changed = new List<OpenBitFunSession>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (scope == OpenBitFunScope.All)
        {
            foreach (var session in _index.Refresh(Homes))
            {
                seen.Add(session.Folder);
                if (newHomes.Count > 0 && newHomes.Any(home => IsBelow(session.Folder, home)) && !_agents.ContainsKey(session.Folder)
                    && !(session.MetadataStamp is { } stamp && stamp.ModifiedMs >= WindowStartMs))
                {
                    continue;
                }

                changed.Add(session);
            }

            foreach (var agent in _agents.Values.Where(a => a.Session is not null))
            {
                Check(agent.Session!, metadata: false);
            }

            return changed;
        }

        if (scope == OpenBitFunScope.Named)
        {
            foreach (var folder in named ?? [])
            {
                if (_index.Notice(folder, Homes) is not { } notice)
                {
                    continue;
                }

                var (session, added) = notice;
                if (added && seen.Add(session.Folder))
                {
                    changed.Add(session);
                }
                else
                {
                    Check(session, metadata: true);
                }
            }
        }
        else
        {
            foreach (var agent in _agents.Values.Where(a => a.Session is not null && (a.Waiting > 0 || a.ActiveMs >= nowMs - ActiveWindowMs)).ToList())
            {
                Check(agent.Session!, metadata: true);
            }
        }

        return changed;

        void Check(OpenBitFunSession session, bool metadata)
        {
            if (seen.Contains(session.Folder))
            {
                return;
            }

            var before = session.MetadataStamp;
            var metadataChanged = metadata && session.RefreshMetadata() && before != session.MetadataStamp;
            var turnsChanged = _agents.TryGetValue(session.Folder, out var agent) && agent.TurnsIdentity != session.TurnsState().Identity;
            if (metadataChanged || turnsChanged)
            {
                seen.Add(session.Folder);
                changed.Add(session);
            }
        }
    }

    private static bool IsBelow(string path, string folder) =>
        path.Length > folder.Length + 1 && path.StartsWith(folder, StringComparison.Ordinal) && path[folder.Length] is '/' or '\\';

    /// <summary>A ledger file the startup window leaves for later: its stamp is remembered, it is read when it changes.</summary>
    private void Skip(string ledger, OpenBitFunLedgerFile file)
    {
        _files[file.Path] = new LedgerFileState(ledger, file.Stamp, 0, false);
        _unread.Add(file.Path);
    }

    /// <summary>Reads one ledger file whole; returns its records not seen before, in array order.</summary>
    private List<Entry> ReadFile(string ledger, OpenBitFunLedgerFile file, bool lookUp)
    {
        var (read, stamp) = OpenBitFunLedger.Read(file.Path, _entries.ContainsKey);
        _files[file.Path] = new LedgerFileState(ledger, file.Stamp, read.Malformed, true);
        _unread.Remove(file.Path);
        FilesRead++;
        BytesRead += stamp?.Length ?? 0;
        _unreadable.Remove(file.Path);
        if (!read.Readable)
        {
            _unreadable.Add(file.Path);
            return [];
        }

        var fresh = new List<Entry>();
        foreach (var record in read.Records)
        {
            if (_entries.ContainsKey(record.Key))
            {
                continue;
            }

            var entry = new Entry(record.Key, ledger, record.SessionId, ++_sequence) { Record = record };
            _entries[record.Key] = entry;
            (_open.TryGetValue(record.SessionId, out var open) ? open : _open[record.SessionId] = []).Add(entry);
            AgentOf(ledger, record.SessionId, lookUp);
            fresh.Add(entry);
        }

        return fresh;
    }

    /// <summary>
    /// Applies one record's timing (METRICS 4.21 <i>Timing</i>, <i>Updates</i>, <i>Settled</i>): emits it when it is new or gets exact
    /// timing; returns its agent when it emitted.
    /// </summary>
    /// <param name="sinceMs">The window of a startup-like read: a new record ending before it emits nothing.</param>
    private AgentState? Evaluate(Entry entry, long? nowMs, long? sinceMs, OpenBitFunUpdate update)
    {
        if (entry.Record is not { } record)
        {
            return null;
        }

        var agent = AgentOf(entry.Ledger, record.SessionId, lookUp: false);
        if (record.Empty)
        {
            SetState(entry, RecordState.None, agent);
            return null;
        }

        var before = entry.State;
        var timing = OpenBitFunTimings.Of(record, agent.Session, nowMs);
        var first = before is null or RecordState.Waiting;
        if (timing.Kind == OpenBitFunTimingKind.Waiting)
        {
            SetState(entry, before ?? RecordState.Waiting, agent);
            return null;
        }

        if (!first && timing.Kind != OpenBitFunTimingKind.Exact)
        {
            if (!CanImprove(record, agent.Session))
            {
                SetState(entry, RecordState.Settled, agent);
            }

            return null;
        }

        if (first && ((sinceMs is { } since && timing.EndMs < since)
            || (deduper is not null && !deduper.TryClaim(entry.Key, ClaimOwner, out var owner) && owner != ClaimOwner)))
        {
            SetState(entry, RecordState.None, agent);
            return null;
        }

        var response = new ParsedResponse(entry.Key, SourceKind.OpenBitFun, agent.Id, record.Model, timing.StartMs, timing.EndMs, record.Tokens)
        {
            FirstMs = timing.FirstMs,
        };
        entry.EndMs = timing.EndMs;
        SetState(entry, timing.Kind == OpenBitFunTimingKind.Exact ? RecordState.Exact
            : !CanImprove(record, agent.Session) ? RecordState.Settled
            : timing.Kind == OpenBitFunTimingKind.Usage ? RecordState.Usage : RecordState.Untimed, agent);
        agent.Model = record.Model ?? agent.Model;
        update.Responses.Add((response, first));
        return agent;
    }

    /// <summary>
    /// Whether an untimed or usage-timed record may still be timed exactly (METRICS 4.21 <i>Settled</i>): it has a context and a
    /// session folder, and its turn (the session's <c>lastTurn</c>) is still in progress.
    /// </summary>
    private static bool CanImprove(OpenBitFunRecord record, OpenBitFunSession? session) =>
        record.HasContext && session?.Metadata?.LastTurn is { InProgress: true } last
        && last.TurnId == (record.TurnId is { } turn ? JsonKey.Of(turn) : default);

    /// <summary>Records emitted untimed or with their usage time that end before the window of the current day are settled.</summary>
    private void SettleBeforeWindow(HashSet<AgentState> touched)
    {
        if (WindowStartMs is not { } window)
        {
            return;
        }

        foreach (var entry in _open.Values.SelectMany(list => list).Where(e => e.State is RecordState.Untimed or RecordState.Usage && e.EndMs < window).ToList())
        {
            var agent = AgentOf(entry.Ledger, entry.SessionId, lookUp: false);
            SetState(entry, RecordState.Settled, agent);
            touched.Add(agent);
        }
    }

    /// <summary>A record's new state; a settled one keeps only its key, its response's end goes to its agent.</summary>
    private void SetState(Entry entry, RecordState state, AgentState agent)
    {
        if (entry.State == RecordState.Waiting && state != RecordState.Waiting)
        {
            agent.Waiting--;
            _waiting.Remove(entry.Key);
        }
        else if (state == RecordState.Waiting && entry.State != RecordState.Waiting)
        {
            agent.Waiting++;
            _waiting[entry.Key] = entry;
        }

        entry.State = state;
        if (entry.EndMs is { } end && state is RecordState.Exact or RecordState.Usage or RecordState.Untimed or RecordState.Settled)
        {
            agent.NoteEnd(entry.Key, end, settled: state is RecordState.Exact or RecordState.Settled);
        }

        if (state is RecordState.Exact or RecordState.Settled or RecordState.None)
        {
            entry.Record = null;
            if (_open.TryGetValue(entry.SessionId, out var open))
            {
                open.Remove(entry);
                if (open.Count == 0)
                {
                    _open.Remove(entry.SessionId);
                }
            }
        }
    }

    /// <summary>Parents (METRICS 6.7) of every agent, and the phase of <paramref name="refresh"/>; changed snapshots go to the update.</summary>
    private void Finish(OpenBitFunUpdate update, IEnumerable<AgentState> refresh)
    {
        var bySession = new Dictionary<string, AgentState>(StringComparer.Ordinal);
        foreach (var agent in _agents.Values.Where(a => a.Session is not null))
        {
            bySession[agent.SessionId] = agent;
        }

        var parents = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var agent in _agents.Values)
        {
            var parent = agent.IsSubagent ? agent.Session?.Metadata?.ParentSessionId : null;
            parents[agent.Id] = !OpenBitFunJson.IsBlank(parent) && bySession.TryGetValue(parent!, out var found) ? found.Id : null;
        }

        foreach (var agent in _agents.Values)
        {
            // Self references and cycles resolve to null.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = agent.Id;
            while (current is not null && seen.Add(current))
            {
                current = parents.GetValueOrDefault(current);
            }

            agent.ParentId = current is null ? parents[agent.Id] : null;
        }

        foreach (var agent in refresh.ToList())
        {
            agent.Refresh();
        }

        foreach (var agent in _agents.Values)
        {
            var snapshot = agent.Snapshot();
            if (snapshot != agent.Pushed)
            {
                agent.Pushed = snapshot;
                update.Agents[agent.Id] = snapshot;
            }
        }
    }

    private enum RecordState : byte
    {
        Waiting,
        Untimed,
        Usage,
        Exact,
        Settled,
        None,
    }

    /// <summary>
    /// A record read: the ledger whose copy was read first (it owns the key), its reading order, and the record until it is settled.
    /// </summary>
    private sealed class Entry(string key, string ledger, string sessionId, long sequence)
    {
        public string Key { get; } = key;

        public string Ledger { get; } = ledger;

        public string SessionId { get; } = sessionId;

        public long Sequence { get; } = sequence;

        public OpenBitFunRecord? Record { get; set; }

        public RecordState? State { get; set; }

        /// <summary>The end of its emitted response.</summary>
        public long? EndMs { get; set; }
    }

    private sealed record LedgerFileState(string Ledger, FileStamp Stamp, int Malformed, bool Read);

    private sealed class AgentState(string id, string sessionId, OpenBitFunSession? session)
    {
        private readonly Dictionary<string, long> _openEnds = new(StringComparer.Ordinal);
        private long? _settledEndMs;

        public string Id { get; } = id;

        public string SessionId { get; } = sessionId;

        public OpenBitFunSession? Session { get; set; } = session;

        public string? TurnsIdentity { get; private set; }

        /// <summary>The latest modification of the session's metadata or turn files seen.</summary>
        public long ActiveMs { get; private set; } = long.MinValue;

        public string? Model { get; set; }

        public string? ParentId { get; set; }

        public AgentPhase Phase { get; private set; } = AgentPhase.Idle;

        public long? PhaseSinceMs { get; private set; }

        public long? LastLineMs { get; private set; }

        public int Waiting { get; set; }

        public OpenBitFunAgent? Pushed { get; set; }

        public bool IsSubagent => Session?.Metadata is { IsSubagent: true };

        public string? CwdPath => Session?.Metadata?.WorkspacePath is { } path && !OpenBitFunJson.IsBlank(path) ? path : null;

        public string Project => CwdPath is { } path && PathText.Basename(path) is { Length: > 0 } name ? name : SessionId;

        /// <summary>The latest end of its responses, as they are now.</summary>
        public long? LatestEndMs => _openEnds.Count == 0 ? _settledEndMs : Math.Max(_openEnds.Values.Max(), _settledEndMs ?? long.MinValue);

        /// <summary>A response's end: one that can still change is kept by key, a settled one only in the latest end.</summary>
        public void NoteEnd(string key, long endMs, bool settled)
        {
            if (settled)
            {
                _openEnds.Remove(key);
                _settledEndMs = _settledEndMs is { } known ? Math.Max(known, endMs) : endMs;
            }
            else
            {
                _openEnds[key] = endMs;
            }
        }

        /// <summary>The turn files as seen now, and the session's latest activity.</summary>
        public void NoteTurns()
        {
            if (Session is not { } session)
            {
                return;
            }

            var (identity, latest) = session.TurnsState();
            TurnsIdentity = identity;
            ActiveMs = Math.Max(session.MetadataStamp?.ModifiedMs ?? long.MinValue, latest ?? long.MinValue);
        }

        /// <summary>The phase from the session folder; <c>lastLineMs</c> the latest of its time, <c>lastActiveAt</c> and the responses' ends.</summary>
        public void Refresh()
        {
            if (Session is { } session)
            {
                (Phase, PhaseSinceMs) = session.Phase();
            }

            long? last = PhaseSinceMs;
            foreach (var time in new[] { LatestEndMs, Session?.Metadata?.LastActiveAt })
            {
                if (time is { } value)
                {
                    last = last is { } known ? Math.Max(known, value) : value;
                }
            }

            LastLineMs = last;
        }

        public OpenBitFunAgent Snapshot() => new(Id, SessionId, Project, CwdPath, Model, ParentId, IsSubagent, Phase, PhaseSinceMs,
            Phase == AgentPhase.Generating ? PhaseSinceMs : null, LastLineMs);
    }
}
