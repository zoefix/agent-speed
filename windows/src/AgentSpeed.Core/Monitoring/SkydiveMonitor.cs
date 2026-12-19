using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.Monitoring;

internal sealed class SkydiveMonitor
{
    private readonly List<string> _roots;
    private readonly Dictionary<string, SkydiveTimeline> _accounts = new(LocationPaths.Comparer);
    private long _lastDiscovery;
    private long _lastRead;
    private long _day;
    private SkydiveActivity? _sample;

    public SkydiveMonitor(IEnumerable<string> sessionRoots)
    {
        _roots = LocationPaths.Unique(sessionRoots.Select(Path.TrimEndingDirectorySeparator)
            .Where(path => string.Equals(Path.GetFileName(path), "sessions", LocationPaths.Comparison))
            .Select(Path.GetDirectoryName).OfType<string>()
            .Select(home => Path.Combine(home, "skydive", "tasks")));
    }

    private void Discover()
    {
        var files = LocationPaths.UniqueDatabases(_roots.SelectMany(Databases), path => path);
        foreach (var gone in _accounts.Keys.Except(files, LocationPaths.Comparer).ToArray())
        {
            _accounts.Remove(gone);
        }
        foreach (var file in files)
        {
            _accounts.TryAdd(file, new SkydiveTimeline());
        }
    }

    private List<SkydiveTimeline> Samples(long nowMs, long midnight, CancellationToken token)
    {
        var readable = new List<SkydiveTimeline>();
        foreach (var (path, account) in _accounts)
        {
            try
            {
                if (account.Refresh(path, nowMs, midnight, token))
                {
                    readable.Add(account);
                }
            }
            catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
            {
                // A missing, busy or incompatible account does not hide the other accounts.
            }
        }
        return readable;
    }

    public SkydiveActivity? Read(long nowMs, long todayStartMs)
    {
        if (_lastRead != 0 && nowMs >= _lastRead && nowMs - _lastRead < 1000 && _day == todayStartMs)
        {
            return _sample;
        }

        if (_lastDiscovery == 0 || nowMs < _lastRead || nowMs - _lastDiscovery >= 10_000 || _day != todayStartMs)
        {
            Discover();
            _lastDiscovery = nowMs;
        }
        _lastRead = nowMs;
        _day = todayStartMs;
        var readable = Samples(nowMs, todayStartMs, default);
        if (readable.Count == 0)
        {
            return _sample = null;
        }

        var day = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(nowMs).LocalDateTime);
        var today = readable.Count == 1 ? readable[0].Today(day)
            : SkydiveTimeline.Days(readable, TimeZoneInfo.Local).LastOrDefault(d => d.Day == day);
        return _sample = new SkydiveActivity(today?.Commands ?? 0, readable.Sum(a => a.Recent), readable.Any(a => a.Active))
            { Today = today, Minutes = readable.Count == 1 && _accounts.Count == 1 ? readable[0].Minutes : [] };
    }

    public static IReadOnlyList<SkydiveDay> History(SourceLocations locations, long nowMs, TimeZoneInfo zone, CancellationToken token)
    {
        var reader = new SkydiveMonitor(locations.MoreCodexRoots.Prepend(locations.CodexRoot));
        reader.Discover();
        return SkydiveTimeline.Days(reader.Samples(nowMs, 0, token), zone).ToArray();
    }

    private static IEnumerable<string> Databases(string root)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            if (!Directory.Exists(root))
            {
                return [];
            }

            return Directory.EnumerateDirectories(root, "com.openai.skydive.*", options)
                .SelectMany(folder => Directory.EnumerateDirectories(folder, "*", options))
                .Select(account => Path.Combine(account, "primary.sqlite3"))
                .Where(LocationPaths.IsRegularFile).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
