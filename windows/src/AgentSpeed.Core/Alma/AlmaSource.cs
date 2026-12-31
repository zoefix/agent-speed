using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

/// <summary>
/// Follows Alma for the live monitor (METRICS 4.25): the databases of its location list, one reader each in list order, every thread
/// read by one database only. Its data folders are not watched: Alma's logs, caches and recordings change in them all the time, and the
/// 1-second check of the database and its <c>-wal</c> finds what matters. Not thread-safe: owned by the monitor thread.
/// </summary>
/// <param name="folders">Data folders in list order.</param>
internal sealed class AlmaSource(IReadOnlyList<string> folders, IDeduper deduper)
{
    private readonly SessionClaims _claims = new();
    private List<AlmaReader> _readers = [];
    private long _todayStartMs;
    private long _removedMalformedRows;

    public IReadOnlyList<AlmaReader> Readers => _readers;

    /// <summary>The first folder that has a database, else the first folder (METRICS 2.1).</summary>
    public string DisplayRoot => folders.FirstOrDefault(folder => AlmaPaths.DatabaseOf(folder) is not null) ?? folders.FirstOrDefault() ?? string.Empty;

    /// <summary>Detected: a database exists.</summary>
    public bool Available => _readers.Any(r => r.Exists) || AlmaPaths.Databases(folders).Count > 0;

    public bool Unsupported => _readers.Any(r => r.Status == AlmaStatus.Unsupported);

    public int UnreadableCount => _readers.Count(r => r.Status == AlmaStatus.Unreadable);

    public long MalformedRows => _removedMalformedRows + _readers.Sum(r => r.MalformedRows);

    public IEnumerable<AlmaAgent> Agents => _readers.SelectMany(r => r.Agents);

    public int ActiveSessionCount(long todayStartMs) => _readers.Sum(r => r.ActiveSessionCount(todayStartMs));

    /// <summary>Startup read (METRICS 4.25, 5): every database in list order.</summary>
    public (List<AlmaUpdate> Updates, int Discovered, int Read, long Bytes) Seed(long todayStartMs)
    {
        var updates = Rediscover(todayStartMs);
        var read = _readers.Where(r => r.Status == AlmaStatus.Ready).ToList();
        return (updates, _readers.Count(r => r.Exists), read.Count, read.Sum(r => r.DatabaseBytes));
    }

    /// <summary>The 1-second check: every database whose file or <c>-wal</c> changed.</summary>
    public List<AlmaUpdate> Refresh() => [.. _readers.Select(r => r.Refresh(_todayStartMs)).OfType<AlmaUpdate>()];

    /// <summary>
    /// Every 10 seconds: the databases looked up again. A list that changed starts every reader over like at startup, so the earliest
    /// database keeps its threads; each database keeps owning its keys.
    /// </summary>
    public List<AlmaUpdate> Rediscover(long todayStartMs)
    {
        _todayStartMs = todayStartMs;
        var updates = new List<AlmaUpdate>();
        var databases = AlmaPaths.Databases(folders);
        if (!databases.SequenceEqual(_readers.Select(r => r.Path), StringComparer.Ordinal))
        {
            var removed = new AlmaUpdate();
            foreach (var reader in _readers)
            {
                removed.Removed.AddRange(reader.AgentIds);
                _removedMalformedRows += reader.MalformedRows;
                reader.Release();
            }

            _readers = [.. databases.Select((path, position) => new AlmaReader(path, _claims, position, deduper))];
            updates.Add(removed);
        }

        updates.AddRange(Refresh());
        return updates;
    }
}
