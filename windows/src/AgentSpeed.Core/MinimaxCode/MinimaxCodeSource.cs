using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.MinimaxCode;

/// <summary>
/// Follows MiniMax Code for the live monitor (METRICS 4.24): the databases of its location list, one reader each in list order,
/// every session read by one database only. The automatic entry's profile folders are looked for again at every
/// rediscovery. Not thread-safe: owned by the monitor thread.
/// </summary>
/// <param name="automaticFolders">The automatic entry's data folders now; null takes this process's environment.</param>
internal sealed class MinimaxCodeSource(IReadOnlyList<MinimaxCodeRoot> roots, IDeduper deduper, Func<IReadOnlyList<string>>? automaticFolders = null)
{
    private readonly SessionClaims _claims = new();
    private readonly Func<IReadOnlyList<string>> _automaticFolders = automaticFolders ?? MinimaxCodePaths.AutomaticFolders;
    private List<MinimaxCodeReader> _readers = [];
    private List<MinimaxCodeRoot>? _expanded;
    private long _expandedAt;
    private long _todayStartMs;
    private long _removedMalformedRows;

    public IReadOnlyList<MinimaxCodeRoot> Roots { get; } = roots;

    public IReadOnlyList<MinimaxCodeReader> Readers => _readers;

    /// <summary>The first root that names an existing database, else the first root (METRICS 2.1).</summary>
    public string DisplayRoot
    {
        get
        {
            var expanded = Expanded(fresh: false);
            foreach (var root in expanded)
            {
                if (root.DatabaseNow is not null)
                {
                    return root.Path;
                }
            }

            return expanded.Count > 0 ? expanded[0].Path : string.Empty;
        }
    }

    /// <summary>Detected: a database exists (METRICS 4.24).</summary>
    public bool Available => _readers.Any(r => r.Exists) || MinimaxCodePaths.Databases(Expanded(fresh: false), static () => []).Count > 0;

    public bool Unsupported => _readers.Any(r => r.Status == MinimaxCodeStatus.Unsupported);

    public int UnreadableCount => _readers.Count(r => r.Status == MinimaxCodeStatus.Unreadable);

    public long MalformedRows => _removedMalformedRows + _readers.Sum(r => r.MalformedRows);

    public IEnumerable<MinimaxCodeAgent> Agents => _readers.SelectMany(r => r.Agents);

    /// <summary>Every database's folder, each once: a watcher observes <c>runtime-state.sqlite</c> and its <c>-wal</c> there.</summary>
    public IReadOnlyList<string> WatchDirectories() =>
        LocationPaths.Unique(_readers.Select(r => r.WatchDirectory).Where(d => d.Length > 0));

    public bool IsWatchedPath(string path) => _readers.Any(r => r.IsWatchedPath(path));

    public int ActiveSessionCount(long todayStartMs) => _readers.Sum(r => r.ActiveSessionCount(todayStartMs));

    /// <summary>The databases the roots name now, in list order (the profile folders looked for again).</summary>
    public List<string> Databases() => MinimaxCodePaths.Databases(Expanded(fresh: true), static () => []);

    /// <summary>Startup read (METRICS 4.24, 5): every database in list order.</summary>
    public (List<MinimaxCodeUpdate> Updates, int Discovered, int Read, long Bytes) Seed(long todayStartMs)
    {
        _todayStartMs = todayStartMs;
        var updates = new List<MinimaxCodeUpdate>();
        if (Sync(Databases(), force: true) is { } removed)
        {
            updates.Add(removed);
        }

        var (read, bytes) = (0, 0L);
        foreach (var reader in _readers)
        {
            if (reader.Refresh(todayStartMs) is { } update)
            {
                updates.Add(update);
            }

            read += reader.Status == MinimaxCodeStatus.Ready ? 1 : 0;
            bytes += reader.Status == MinimaxCodeStatus.Ready ? reader.DatabaseBytes : 0;
        }

        return (updates, _readers.Count(r => r.Exists), read, bytes);
    }

    /// <summary>The watcher's changed paths and the 1-second fallback: every database whose file or <c>-wal</c> changed.</summary>
    public List<MinimaxCodeUpdate> Refresh() => [.. _readers.Select(r => r.Refresh(_todayStartMs)).OfType<MinimaxCodeUpdate>()];

    /// <summary>
    /// Every 10 seconds: the roots resolved again (profile folders included). A list of databases that changed starts every
    /// reader over like at startup, so the earliest database keeps its sessions; each database keeps owning its keys.
    /// </summary>
    public List<MinimaxCodeUpdate> Rediscover(long todayStartMs)
    {
        _todayStartMs = todayStartMs;
        var updates = new List<MinimaxCodeUpdate>();
        if (Sync(Databases(), force: false) is { } removed)
        {
            updates.Add(removed);
        }

        updates.AddRange(Refresh());
        return updates;
    }

    /// <summary>
    /// The roots with the automatic entry's data folders: found again by every read of the list, else at most every 10 seconds,
    /// so the source row (read twice a second) does not list the home folder each time.
    /// </summary>
    private List<MinimaxCodeRoot> Expanded(bool fresh)
    {
        var now = Environment.TickCount64;
        if (fresh || _expanded is null || now - _expandedAt >= 10_000)
        {
            _expanded = MinimaxCodePaths.Expand(Roots, _automaticFolders);
            _expandedAt = now;
        }

        return _expanded;
    }

    /// <summary>One reader per database in list order; the agents of the readers it replaced leave.</summary>
    private MinimaxCodeUpdate? Sync(List<string> databases, bool force)
    {
        if (!force && databases.SequenceEqual(_readers.Select(r => r.Path), StringComparer.Ordinal))
        {
            return null;
        }

        var removed = new MinimaxCodeUpdate();
        foreach (var reader in _readers)
        {
            removed.Removed.AddRange(reader.AgentIds);
            _removedMalformedRows += reader.MalformedRows;
            reader.Release();
        }

        _readers = [.. databases.Select((path, position) => new MinimaxCodeReader(path, _claims, position, deduper))];
        return removed.Changed ? removed : null;
    }
}
