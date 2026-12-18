using AgentSpeed.Core.Engine;
using AgentSpeed.Core.MinimaxCode;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// MiniMax Code (METRICS 4.24): one runtime database per data folder or user location, watched in its folder; rediscovery
/// looks the profile folders and the user locations' databases up again. Sub-agent sessions link to their parent session.
/// </summary>
internal sealed partial class MonitorCore
{
    private readonly List<SourceRoot> _minimaxCodeWatchRoots = [];
    private readonly Dictionary<string, MinimaxCodeAgent> _minimaxCodePushed = new(StringComparer.Ordinal);
    private MinimaxCodeSource? _minimaxCode;
    private MinimaxCodeSource? _minimaxCodeUnread;
    private IReadOnlyList<MinimaxCodeRoot> _minimaxCodeRoots = [];
    private bool _minimaxCodeSeeded;

    /// <summary>MiniMax Code's automatic data folders as rediscovery finds them again (METRICS 4.24); tests replace it.</summary>
    internal Func<IReadOnlyList<string>> AutomaticMinimaxCodeFolders { get; set; } = static () => LiveMonitor.DefaultMinimaxCodeFolders;

    internal MinimaxCodeSource? MinimaxCode => _minimaxCode;

    private void InitializeMinimaxCode(SourceLocations locations)
    {
        _minimaxCodeRoots = locations.MinimaxCodeRoots;
        if (_enabled.Contains(SourceKind.MinimaxCode) && _minimaxCodeRoots.Count > 0)
        {
            _minimaxCode = new MinimaxCodeSource(_minimaxCodeRoots, _deduper, () => AutomaticMinimaxCodeFolders());
        }
    }

    /// <summary>One watched folder per database folder; the filter takes <c>runtime-state.sqlite</c> and its <c>-wal</c>.</summary>
    private void RefreshMinimaxCodeWatchRoots()
    {
        if (_minimaxCode is null)
        {
            return;
        }

        var wanted = _minimaxCode.WatchDirectories();
        _minimaxCodeWatchRoots.RemoveAll(root => !wanted.Contains(root.Path, PathComparer));
        foreach (var path in wanted)
        {
            if (!_minimaxCodeWatchRoots.Exists(root => PathComparer.Equals(root.Path, path)))
            {
                _minimaxCodeWatchRoots.Add(new SourceRoot(RootFamily.MinimaxCode, path, enabled: true));
            }
        }

        foreach (var root in _minimaxCodeWatchRoots)
        {
            root.Available = SafeDirectoryExists(root.Path);
        }
    }

    private void SeedMinimaxCode(long todayStartMs, ref int discovered, ref int filesRead, ref long bytesRead)
    {
        if (_minimaxCode is not { } source || _minimaxCodeSeeded)
        {
            return;
        }

        var (updates, found, read, bytes) = source.Seed(todayStartMs);
        foreach (var update in updates)
        {
            ApplyMinimaxCode(update, seeded: true);
        }

        discovered += found;
        filesRead += read;
        bytesRead += bytes;
        _minimaxCodeSeeded = true;
        RefreshMinimaxCodeWatchRoots();
    }

    /// <summary>A watched path, the 1-second fallback: every database whose file or <c>-wal</c> changed.</summary>
    private bool RefreshMinimaxCode()
    {
        if (_minimaxCode is not { } source || !_minimaxCodeSeeded)
        {
            return false;
        }

        var changed = false;
        foreach (var update in source.Refresh())
        {
            changed |= ApplyMinimaxCode(update, update.Seeded);
        }

        return changed;
    }

    private bool RediscoverMinimaxCode(long todayStartMs)
    {
        if (_minimaxCode is not { } source || !_minimaxCodeSeeded)
        {
            return false;
        }

        var changed = false;
        foreach (var update in source.Rediscover(todayStartMs))
        {
            changed |= ApplyMinimaxCode(update, update.Seeded);
        }

        RefreshMinimaxCodeWatchRoots();
        return changed;
    }

    private bool ApplyMinimaxCode(MinimaxCodeUpdate update, bool seeded)
    {
        foreach (var id in update.Removed)
        {
            _minimaxCodePushed.Remove(id);
            _engine.RemoveAgent(id);
            _linksChanged |= _links.Remove(id);
        }

        var pushed = false;
        foreach (var agent in update.Agents.Values)
        {
            if (agent.LastLineMs is null || (_minimaxCodePushed.TryGetValue(agent.Id, out var known) && known == agent))
            {
                continue;
            }

            var link = new AgentLink(agent.Id, LinkKind.MinimaxCodeSession, agent.Id, agent.ParentId, null);
            if (!_links.TryGetValue(agent.Id, out var previous) || previous != link)
            {
                _links[agent.Id] = link;
                _linksChanged = true;
            }

            _minimaxCodePushed[agent.Id] = agent;
            _engine.UpdateAgent(new AgentInfo(agent.Id, SourceKind.MinimaxCode, agent.Project, agent.Model, agent.IsSubagent, agent.Phase,
                agent.InFlightStartMs, agent.LastLineMs, _parents.GetValueOrDefault(agent.Id)) { Work = agent.Work });
            pushed = true;
        }

        long? liveNow = seeded ? null : Clock();
        foreach (var (response, completion, agentId, call) in update.Completions)
        {
            if (response is null)
            {
                // A tool call's first result read live (METRICS 11.10), in read order among the responses.
                if (liveNow is { } now)
                {
                    _engine.CountCall(agentId!, SourceKind.MinimaxCode, call, now);
                }

                continue;
            }

            _responsesSeen++;
            _engine.Upsert(response, completion, seeded, liveNow);
            _observer?.OnResponse(response, completion, seeded);
        }

        return pushed || update.Completions.Count > 0 || update.Removed.Count > 0;
    }

    /// <summary>The first root that names an existing database, else the first root, and whether any database exists (METRICS 2.1).</summary>
    private (string Path, bool Available) MinimaxCodeLocation()
    {
        if (_minimaxCode is { } source)
        {
            return (source.DisplayRoot, source.Available);
        }

        // Never read (the source is off): it only names the location and whether a database exists.
        var unread = _minimaxCodeUnread ??= new MinimaxCodeSource(_minimaxCodeRoots, _deduper, () => AutomaticMinimaxCodeFolders());
        return (unread.DisplayRoot, unread.Available);
    }
}
