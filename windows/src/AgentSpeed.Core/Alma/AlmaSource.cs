using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Alma;

internal sealed record AlmaAgent(string Id, string SessionId, string? ParentSessionId, string? Project,
    string? Model, AgentPhase Phase, long? StartMs, long LastMs);

internal sealed class AlmaUpdate
{
    public List<(ParsedResponse Response, bool Completion)> Responses { get; } = [];
    public List<AlmaAgent> Agents { get; } = [];
    public List<string> Removed { get; } = [];
    public bool Changed => Responses.Count > 0 || Agents.Count > 0 || Removed.Count > 0;
}

/// <param name="claims">Shared with the source's other databases: a session one of them reads is skipped here (METRICS 2.1).</param>
/// <param name="position">This database's position in the list, its claim owner.</param>
internal sealed class AlmaSource(string root, IDeduper deduper, SessionClaims? claims = null, int position = 0)
{
    private AlmaCursor _cursor;
    private readonly Dictionary<string, AlmaAgent> _agents = new(StringComparer.Ordinal);
    private AntigravityStamp? _stamp;
    private FileIdentity? _identity;
    private string? _lastPath;
    private long _sinceMs;
    private long? _lastReadMs;

    internal Func<long> ClockMs { get; set; } = static () => Environment.TickCount64;

    public string RootPath => root;

    public string DatabasePath => AlmaDatabase.DatabasePath(root);
    public string WatchDirectory => Path.GetDirectoryName(DatabasePath) ?? string.Empty;
    public bool Available => File.Exists(DatabasePath);
    public bool Unsupported { get; private set; }
    public bool Unreadable { get; private set; }
    public IEnumerable<AlmaAgent> Agents => _agents.Values;

    public AlmaUpdate Seed(long todayStartMs)
    {
        _sinceMs = Math.Max(0, todayStartMs - Monitoring.MonitorCore.BacklogWindowMs);
        var update = Refresh(force: true);
        _lastReadMs = null;
        return update;
    }

    public int ActiveSessionCount(long todayStartMs) => _agents.Values.Count(a => a.SessionId != "@aux" && a.LastMs >= todayStartMs && a.ParentSessionId is null);

    public bool IsWatchedPath(string path) =>
        string.Equals(path, DatabasePath, PathComparison) || string.Equals(path, DatabasePath + "-wal", PathComparison);

    public AlmaUpdate Refresh(bool force = false)
    {
        var update = new AlmaUpdate();
        var path = DatabasePath;
        var stamp = AntigravityStamp.Of(path);
        var identity = ReadIdentity(path);
        var replaced = !string.Equals(path, _lastPath, PathComparison)
            || (_identity is { } knownIdentity && identity is { } currentIdentity && knownIdentity != currentIdentity);
        if (stamp is null || replaced)
        {
            update.Removed.AddRange(_agents.Keys);
            _agents.Clear();
            _cursor = default;
            claims?.ReleaseAll(position);
            _stamp = null;
            _lastReadMs = null;
        }

        _lastPath = path;
        _identity = identity;
        if (stamp is null || (!force && stamp == _stamp))
        {
            return update;
        }

        var now = ClockMs();
        if (!force && _lastReadMs is { } previousRead && now - previousRead < 500)
        {
            return update;
        }

        _lastReadMs = now;
        try
        {
            using var database = AlmaDatabase.Open(DatabasePath);
            var (rows, next) = database.Read(_sinceMs, _cursor);
            foreach (var group in rows.GroupBy(r => r.SessionId))
            {
                if (group.Key != "@aux" && !Claim(group.Key))
                {
                    continue;
                }

                var latest = group.Last();
                var id = path + "#" + group.Key;
                var agent = new AlmaAgent(id, group.Key, latest.ParentId,
                    latest.Directory is { } cwd ? PathText.Basename(cwd) : null, latest.Model,
                    latest.Running ? AgentPhase.Generating : AgentPhase.Idle, latest.Running ? latest.TimeMs : null, latest.TimeMs);
                if (!_agents.TryGetValue(id, out var known) || (agent.LastMs >= known.LastMs && agent != known))
                {
                    _agents[id] = agent;
                    update.Agents.Add(agent);
                }

                foreach (var row in group)
                {
                    if (row.Response is not { } response)
                    {
                        continue;
                    }

                    if (deduper.TryClaim(response.Key, response.AgentId, out _))
                    {
                        update.Responses.Add((response, true));
                    }
                }
            }

            _cursor = next;
            Unsupported = false;
            Unreadable = false;
            _stamp = stamp;
        }
        catch (SqliteException error) when ((error.Code & 255) == SqliteNative.Error)
        {
            Unsupported = true;
            _stamp = stamp;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Unreadable = true;
        }

        return update;
    }

    private bool Claim(string session) => claims?.Claim(session, position) ?? true;

    private static FileIdentity? ReadIdentity(string path)
    {
        try
        {
            using var handle = TranscriptTailer.Open(path);
            return FileIdentity.From(handle);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
