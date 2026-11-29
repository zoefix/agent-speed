using System.Text;
using System.Text.RegularExpressions;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary>
/// One session folder <c>&lt;home&gt;/projects/&lt;key&gt;/sessions/&lt;session id&gt;/</c> (METRICS 4.21 <i>Sessions</i>): its
/// <c>metadata.json</c> and its turn files, each parsed again only when its size or modification time changed; a document that
/// does not parse is absent until it changes. Not thread-safe.
/// </summary>
internal sealed partial class OpenBitFunSession(string folder, string sessionId)
{
    private readonly Dictionary<string, (FileStamp Stamp, OpenBitFunTurn? Turn)> _turns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Path, FileStamp Stamp)> _found = new(StringComparer.Ordinal);
    private FileStamp? _metadataStamp;

    public string Folder { get; } = folder;

    public string SessionId { get; } = sessionId;

    public string MetadataPath => Path.Combine(Folder, OpenBitFunPaths.MetadataName);

    /// <summary>The metadata as last read; null when it is absent or does not parse.</summary>
    public OpenBitFunMetadata? Metadata { get; private set; }

    /// <summary>The metadata file's stamp as last read; null when it is no regular file.</summary>
    public FileStamp? MetadataStamp => _metadataStamp;

    /// <summary>Reads <c>metadata.json</c> again when its stamp changed; false when it is no regular file.</summary>
    public bool RefreshMetadata() => RefreshMetadata(OpenBitFunFiles.Stamp(MetadataPath));

    public bool RefreshMetadata(FileStamp? stamp)
    {
        if (stamp is null)
        {
            _metadataStamp = null;
            Metadata = null;
            return false;
        }

        if (stamp == _metadataStamp)
        {
            return true;
        }

        var read = OpenBitFunFiles.Read(MetadataPath, OpenBitFunFiles.MaxMetadata);
        _metadataStamp = read?.Stamp ?? stamp;
        Metadata = read is { Bytes: { } bytes } ? OpenBitFunDocuments.Metadata(bytes) : null;
        return true;
    }

    /// <summary>The turn files <c>turns/turn-&lt;n&gt;.json</c> (four digits at least), highest <c>n</c> first, with their stamps.</summary>
    public List<(string Path, FileStamp Stamp)> TurnFiles()
    {
        var found = new List<(string Digits, string Name, string Path, FileStamp Stamp)>();
        try
        {
            var directory = new DirectoryInfo(Path.Combine(Folder, OpenBitFunPaths.TurnsFolder));
            if (!directory.Exists || !OpenBitFunFiles.IsPlainDirectory(directory))
            {
                return [];
            }

            foreach (var file in directory.EnumerateFiles("turn-*.json", new EnumerationOptions { MatchType = MatchType.Simple, IgnoreInaccessible = true }))
            {
                if (TurnFile().Match(file.Name) is { Success: true } match && OpenBitFunFiles.IsRegular(file.Attributes))
                {
                    found.Add((match.Groups[1].Value, file.Name, file.FullName, new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks)));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return [];
        }

        found.Sort(static (a, b) =>
        {
            var byNumber = CompareNumbers(b.Digits, a.Digits);
            return byNumber != 0 ? byNumber : string.CompareOrdinal(b.Name, a.Name);
        });
        return [.. found.Select(f => (f.Path, f.Stamp))];
    }

    /// <summary>
    /// A text of every turn file's name and stamp, which changes whenever a turn file is written, added or removed, and the latest
    /// modification time among them.
    /// </summary>
    public (string Identity, long? LatestMs) TurnsState()
    {
        var text = new StringBuilder();
        long? latest = null;
        foreach (var (path, stamp) in TurnFiles())
        {
            text.Append(Path.GetFileName(path)).Append('=').Append(stamp.ToString()).Append(';');
            latest = latest is { } known ? Math.Max(known, stamp.ModifiedMs) : stamp.ModifiedMs;
        }

        return (text.ToString(), latest);
    }

    /// <summary>Forgets the turn documents read so far (they are read again when needed).</summary>
    public void ForgetTurns()
    {
        _turns.Clear();
        _found.Clear();
    }

    /// <summary>
    /// The turn file whose <c>turnId</c> is <paramref name="turnId"/>, searched from the highest <c>n</c> down; the file of a turn id
    /// found is remembered while it keeps its size and modification time.
    /// </summary>
    public OpenBitFunTurn? Turn(string? turnId)
    {
        if (turnId is null)
        {
            return null;
        }

        if (_found.TryGetValue(turnId, out var known) && OpenBitFunFiles.Stamp(known.Path) == known.Stamp
            && Document(known.Path, known.Stamp) is { } remembered && remembered.TurnId.IsText(turnId))
        {
            return remembered;
        }

        _found.Remove(turnId);
        var files = TurnFiles();
        foreach (var (path, stamp) in files)
        {
            if (Document(path, stamp) is { } turn && turn.TurnId.IsText(turnId))
            {
                _found[turnId] = (path, stamp);
                return turn;
            }
        }

        // Forget the documents of files that are gone.
        if (_turns.Count > files.Count)
        {
            var present = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var gone in _turns.Keys.Where(p => !present.Contains(p)).ToList())
            {
                _turns.Remove(gone);
            }
        }

        return null;
    }

    /// <summary>The phase from <c>lastTurn</c> and its time (METRICS 4.21 <i>Phase</i>); a phase without a time takes <c>lastActiveAt</c>.</summary>
    public (AgentPhase Phase, long? Since) Phase()
    {
        var meta = Metadata;
        var last = meta?.LastTurn;
        AgentPhase phase;
        long? at;
        if (last is { InProgress: true })
        {
            var turn = last.TurnId.IsString ? Turn(last.TurnId.Text) : null;
            var rounds = turn?.Rounds ?? [];
            if (rounds.Count > 0 && rounds[^1].Status is "streaming" or "pending")
            {
                (phase, at) = (AgentPhase.Generating, rounds[^1].StartTime);
            }
            else if (rounds.Count > 0)
            {
                (phase, at) = (AgentPhase.Tools, rounds[^1].EndTime);
            }
            else
            {
                var usage = meta!.Usage is { } current && current.TurnId == last.TurnId ? current.Timestamp : null;
                at = Max(turn?.StartTime, usage);
                phase = AgentPhase.Generating;
            }
        }
        else
        {
            phase = AgentPhase.Idle;
            at = last?.EndTime ?? meta?.LastFinishedAt;
        }

        return (phase, at ?? meta?.LastActiveAt);
    }

    private OpenBitFunTurn? Document(string path, FileStamp stamp)
    {
        if (_turns.TryGetValue(path, out var cached) && cached.Stamp == stamp)
        {
            return cached.Turn;
        }

        var read = OpenBitFunFiles.Read(path, OpenBitFunFiles.MaxTurn);
        var turn = read is { Bytes: { } bytes } ? OpenBitFunDocuments.Turn(bytes) : null;
        _turns[path] = (read?.Stamp ?? stamp, turn);
        return turn;
    }

    private static long? Max(long? a, long? b) => a is { } x && b is { } y ? Math.Max(x, y) : a ?? b;

    /// <summary>Compares two digit strings by their value, at any length.</summary>
    private static int CompareNumbers(string a, string b)
    {
        var x = a.TrimStart('0');
        var y = b.TrimStart('0');
        return x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
    }

    [GeneratedRegex(@"^turn-([0-9]{4,})\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex TurnFile();
}

/// <summary>
/// The session folders of OpenBitFun's homes (METRICS 4.21 <i>Sessions</i>) by session id: <c>&lt;home&gt;/projects/&lt;key&gt;/sessions/&lt;id&gt;/</c>
/// with a regular <c>metadata.json</c> whose <c>sessionId</c> is the folder name (or that does not parse); the first home in list
/// order, then the first key in ordinal order, has a session id. Folder states are kept, so each metadata file is parsed only
/// when it changed. Not thread-safe.
/// </summary>
internal sealed class OpenBitFunIndex
{
    private readonly HashSet<string> _missing = new(StringComparer.Ordinal);
    private Dictionary<string, OpenBitFunSession> _byFolder = new(StringComparer.Ordinal);

    /// <summary>Session id → its folder, in home, key and session order.</summary>
    public Dictionary<string, OpenBitFunSession> Sessions { get; private set; } = new(StringComparer.Ordinal);

    public OpenBitFunSession? Find(string sessionId) => Sessions.GetValueOrDefault(sessionId);

    public IEnumerable<OpenBitFunSession> All => _byFolder.Values;

    /// <summary>
    /// The folder of a session id not found by the last walk, looked up in the homes in order (keys in ordinal order); an id not
    /// found is not looked up again until the next walk.
    /// </summary>
    public OpenBitFunSession? Lookup(string sessionId, IReadOnlyList<string> homes)
    {
        if (Sessions.TryGetValue(sessionId, out var known))
        {
            return known;
        }

        if (string.IsNullOrEmpty(sessionId) || sessionId is "." or ".." || sessionId.IndexOfAny(['/', '\\']) >= 0 || !_missing.Add(sessionId))
        {
            return null;
        }

        foreach (var home in homes)
        {
            foreach (var key in Folders(Path.Combine(home, OpenBitFunPaths.ProjectsFolder)))
            {
                var sessions = OpenBitFunPaths.SessionsOf(home, key);
                var folder = Path.Combine(sessions, sessionId);
                if (_byFolder.ContainsKey(folder) || !OpenBitFunFiles.IsPlainFolder(sessions) || !OpenBitFunFiles.IsPlainFolder(folder))
                {
                    continue;
                }

                var session = new OpenBitFunSession(folder, sessionId);
                if (session.RefreshMetadata() && (session.Metadata is not { } meta || meta.SessionId.IsText(sessionId)))
                {
                    _missing.Remove(sessionId);
                    Sessions[sessionId] = session;
                    _byFolder[folder] = session;
                    return session;
                }
            }
        }

        return null;
    }

    /// <summary>Walks every home again; returns the sessions whose <c>metadata.json</c> stamp changed since the last walk (new ones too).</summary>
    public List<OpenBitFunSession> Refresh(IReadOnlyList<string> homes)
    {
        var sessions = new Dictionary<string, OpenBitFunSession>(StringComparer.Ordinal);
        var byFolder = new Dictionary<string, OpenBitFunSession>(StringComparer.Ordinal);
        var changed = new List<OpenBitFunSession>();
        foreach (var home in homes)
        {
            foreach (var key in Folders(Path.Combine(home, OpenBitFunPaths.ProjectsFolder)))
            {
                var sessionsFolder = OpenBitFunPaths.SessionsOf(home, key);
                foreach (var id in Folders(sessionsFolder))
                {
                    var folder = Path.Combine(sessionsFolder, id);
                    if (sessions.ContainsKey(id) || byFolder.ContainsKey(folder))
                    {
                        continue;
                    }

                    var session = _byFolder.GetValueOrDefault(folder) ?? new OpenBitFunSession(folder, id);
                    var before = session.MetadataStamp;
                    if (!session.RefreshMetadata())
                    {
                        continue;
                    }

                    if (session.Metadata is { } meta && !meta.SessionId.IsText(id))
                    {
                        continue;
                    }

                    if (before != session.MetadataStamp)
                    {
                        changed.Add(session);
                    }

                    sessions[id] = session;
                    byFolder[folder] = session;
                }
            }
        }

        Sessions = sessions;
        _byFolder = byFolder;
        _missing.Clear();
        return changed;
    }

    /// <summary>
    /// The session folder named by a changed path (a watcher, METRICS 4.21 <i>Tracked</i>): a known one, or a new folder that becomes
    /// a session (<c>Added</c>) when it is one, at the depth of a home of the list, and no other folder has its id yet. Null for
    /// any other folder; rediscovery walks the homes in order again.
    /// </summary>
    public (OpenBitFunSession Session, bool Added)? Notice(string folder, IReadOnlyList<string> homes)
    {
        if (_byFolder.TryGetValue(folder, out var known))
        {
            return (known, false);
        }

        var id = Path.GetFileName(folder);
        var sessionsFolder = Path.GetDirectoryName(folder);
        var key = sessionsFolder is null ? null : Path.GetDirectoryName(sessionsFolder);
        var projects = key is null ? null : Path.GetDirectoryName(key);
        var home = projects is null ? null : Path.GetDirectoryName(projects);
        if (home is null || string.IsNullOrEmpty(id) || Sessions.ContainsKey(id)
            || !string.Equals(Path.GetFileName(sessionsFolder), OpenBitFunPaths.SessionsFolder, StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(projects), OpenBitFunPaths.ProjectsFolder, StringComparison.Ordinal)
            || !homes.Contains(home, Locations.LocationPaths.Comparer) || !OpenBitFunFiles.IsPlainFolder(projects!)
            || !OpenBitFunFiles.IsPlainFolder(key!) || !OpenBitFunFiles.IsPlainFolder(sessionsFolder!) || !OpenBitFunFiles.IsPlainFolder(folder))
        {
            return null;
        }

        var session = new OpenBitFunSession(folder, id);
        if (!session.RefreshMetadata() || (session.Metadata is { } meta && !meta.SessionId.IsText(id)))
        {
            return null;
        }

        _missing.Remove(id);
        Sessions[id] = session;
        _byFolder[folder] = session;
        return (session, true);
    }

    /// <summary>Subfolders that are not links of a folder that is not one, in ordinal order (METRICS 4.21 <i>Folders</i>).</summary>
    private static List<string> Folders(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists || !OpenBitFunFiles.IsPlainDirectory(directory))
            {
                return [];
            }

            var names = directory.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Where(OpenBitFunFiles.IsPlainDirectory)
                .Select(d => d.Name)
                .ToList();
            names.Sort(StringComparer.Ordinal);
            return names;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return [];
        }
    }
}
