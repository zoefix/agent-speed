using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.OpenBitFun;

/// <summary>
/// Follows OpenBitFun for the live monitor (METRICS 4.21): one reader over the ledgers and homes of its location list, watched in
/// the ledger folders and the homes' <c>projects</c> folders. A list of ledgers or homes that changed starts the reader over like
/// at startup. Not thread-safe: owned by the monitor thread.
/// </summary>
internal sealed class OpenBitFunSource(IReadOnlyList<OpenBitFunRoot> roots, IDeduper deduper)
{
    private OpenBitFunReader _reader = new(roots, deduper);
    private bool _seeded;

    public IReadOnlyList<OpenBitFunRoot> Roots { get; } = roots;

    public OpenBitFunReader Reader => _reader;

    /// <summary>The first root that exists (the automatic ledger shows its user data folder), else the first root (METRICS 2.1).</summary>
    public string DisplayRoot
    {
        get
        {
            foreach (var root in Roots)
            {
                if (root.LedgerNow is not null || root.HomeNow is not null)
                {
                    return root.DisplayFolder;
                }
            }

            return Roots.Count > 0 ? Roots[0].DisplayFolder : string.Empty;
        }
    }

    /// <summary>Detected: a ledger or a home exists (METRICS 4.21).</summary>
    public bool Available => _seeded ? _reader.Detected : Roots.Any(r => r.LedgerNow is not null || r.HomeNow is not null);

    public int UnreadableCount => _reader.UnreadableCount;

    public long MalformedRows => _reader.MalformedRows;

    public IEnumerable<OpenBitFunAgent> Agents => _reader.Agents;

    public int ActiveSessionCount(long todayStartMs) => _reader.ActiveSessionCount(todayStartMs);

    /// <summary>The ledger folders and the homes' <c>projects</c> folders that exist, each once.</summary>
    public IReadOnlyList<string> WatchDirectories() => LocationPaths.Unique(_reader.Ledgers
        .Concat(_reader.Homes.Select(home => Path.Combine(home, OpenBitFunPaths.ProjectsFolder)))
        .Where(OpenBitFunFiles.DirectoryExists));

    /// <summary>A path inside a ledger or a home's <c>projects</c> folder.</summary>
    public bool IsWatchedPath(string path) =>
        _reader.Ledgers.Any(ledger => IsInside(path, ledger)) || _reader.Homes.Any(home => IsInside(path, ProjectsOf(home)));

    /// <summary>Startup read (METRICS 4.21 <i>Reading</i>): the ledger files and session folders of the startup window.</summary>
    public (OpenBitFunUpdate Update, int Discovered, int Read, long Bytes) Seed(long todayStartMs, long nowMs)
    {
        var update = _reader.Startup(todayStartMs - Monitoring.MonitorCore.BacklogWindowMs, nowMs);
        _seeded = true;
        return (update, _reader.FilesDiscovered, _reader.FilesRead, _reader.BytesRead);
    }

    /// <summary>
    /// The watcher's changed paths (the ledger files and session folders they name; other files below a home read nothing), or
    /// without paths the 1-second fallback (the ledgers and the sessions with activity in the last 15 minutes). Null when nothing
    /// changed.
    /// </summary>
    /// <param name="todayStartMs">The start of the day being read, when known: it moves the window of skipped ledger files.</param>
    public OpenBitFunUpdate? Refresh(IReadOnlyCollection<string>? paths, long nowMs, long? todayStartMs = null)
    {
        if (!_seeded)
        {
            return null;
        }

        if (todayStartMs is { } start)
        {
            _reader.WindowStartMs = start - Monitoring.MonitorCore.BacklogWindowMs;
        }

        OpenBitFunUpdate update;
        if (paths is null)
        {
            update = _reader.Cycle(nowMs, OpenBitFunScope.Recent);
        }
        else
        {
            var folders = paths.Select(SessionFolderOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var ledgers = paths.Any(path => _reader.Ledgers.Any(ledger => IsInside(path, ledger)));
            if (folders.Count == 0 && !ledgers)
            {
                return null;
            }

            update = _reader.Cycle(nowMs, OpenBitFunScope.Named, folders, ledgers);
        }

        return update.Changed ? update : null;
    }

    /// <summary>
    /// Every 10 seconds: the roots resolved again (a new ledger or home is read as at startup; one that is gone starts the reader
    /// over) and every session folder looked at; null when nothing changed.
    /// </summary>
    public OpenBitFunUpdate? Rediscover(long todayStartMs, long nowMs)
    {
        if (!_seeded)
        {
            var (seeded, _, _, _) = Seed(todayStartMs, nowMs);
            return seeded.Changed ? seeded : null;
        }

        var (ledgers, homes) = OpenBitFunPaths.Resolve(Roots);
        if (_reader.Ledgers.All(l => ledgers.Contains(l, StringComparer.Ordinal)) && _reader.Homes.All(h => homes.Contains(h, StringComparer.Ordinal)))
        {
            _reader.WindowStartMs = todayStartMs - Monitoring.MonitorCore.BacklogWindowMs;
            var update = _reader.Cycle(nowMs, OpenBitFunScope.All);
            return update.Changed ? update : null;
        }

        var removed = _reader.AgentIds.ToList();
        _reader = new OpenBitFunReader(Roots, deduper);
        var (fresh, _, _, _) = Seed(todayStartMs, nowMs);
        fresh.Removed.AddRange(removed.Where(id => !fresh.Agents.ContainsKey(id)));
        return fresh.Changed ? fresh : null;
    }

    /// <summary><c>&lt;home&gt;/projects/&lt;key&gt;/sessions/&lt;id&gt;</c> of a changed <c>metadata.json</c> or turn file; null for any other path.</summary>
    private string? SessionFolderOf(string path)
    {
        var name = Path.GetFileName(path);
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return null;
        }

        var folder = string.Equals(name, OpenBitFunPaths.MetadataName, StringComparison.Ordinal) ? parent
            : name.StartsWith("turn-", StringComparison.Ordinal) && string.Equals(Path.GetFileName(parent), OpenBitFunPaths.TurnsFolder, StringComparison.Ordinal)
                ? Path.GetDirectoryName(parent)
                : null;
        return folder is not null && _reader.Homes.Any(home => IsInside(folder, ProjectsOf(home))) ? folder : null;
    }

    private static string ProjectsOf(string home) => Path.Combine(home, OpenBitFunPaths.ProjectsFolder);

    private static bool IsInside(string path, string folder) =>
        path.Length > folder.Length + 1 && path.StartsWith(folder, LocationPaths.Comparison) && path[folder.Length] is '/' or '\\';
}
