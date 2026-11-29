using AgentSpeed.Core.Engine;
using AgentSpeed.Core.OpenBitFun;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// OpenBitFun (METRICS 4.21): one reader over the ledgers and homes of the list, watched in the ledger folders and the homes'
/// <c>projects</c> folders; rediscovery resolves the roots again and looks at every session folder. Sub-agent sessions link to
/// the agent of their parent session (6.7).
/// </summary>
internal sealed partial class MonitorCore
{
    private readonly List<SourceRoot> _openBitFunWatchRoots = [];
    private readonly Dictionary<string, OpenBitFunAgent> _openBitFunPushed = new(StringComparer.Ordinal);
    private OpenBitFunSource? _openBitFun;
    private IReadOnlyList<OpenBitFunRoot> _openBitFunRoots = [];
    private bool _openBitFunSeeded;

    internal OpenBitFunSource? OpenBitFun => _openBitFun;

    private void InitializeOpenBitFun(SourceLocations locations)
    {
        _openBitFunRoots = locations.OpenBitFunRoots;
        if (_enabled.Contains(SourceKind.OpenBitFun) && _openBitFunRoots.Count > 0)
        {
            _openBitFun = new OpenBitFunSource(_openBitFunRoots, _deduper);
        }
    }

    /// <summary>One watched folder per ledger and per home's <c>projects</c> folder; the filter takes <c>*.json</c>.</summary>
    private void RefreshOpenBitFunWatchRoots()
    {
        if (_openBitFun is null)
        {
            return;
        }

        var wanted = _openBitFun.WatchDirectories();
        _openBitFunWatchRoots.RemoveAll(root => !wanted.Contains(root.Path, PathComparer));
        foreach (var path in wanted)
        {
            if (!_openBitFunWatchRoots.Exists(root => PathComparer.Equals(root.Path, path)))
            {
                _openBitFunWatchRoots.Add(new SourceRoot(RootFamily.OpenBitFun, path, enabled: true));
            }
        }

        foreach (var root in _openBitFunWatchRoots)
        {
            root.Available = SafeDirectoryExists(root.Path);
        }
    }

    private void SeedOpenBitFun(long nowMs, long todayStartMs, ref int discovered, ref int filesRead, ref long bytesRead)
    {
        if (_openBitFun is not { } source || _openBitFunSeeded)
        {
            return;
        }

        var (update, found, read, bytes) = source.Seed(todayStartMs, nowMs);
        ApplyOpenBitFun(update, seeded: true);
        discovered += found;
        filesRead += read;
        bytesRead += bytes;
        _openBitFunSeeded = true;
        RefreshOpenBitFunWatchRoots();
    }

    /// <summary>Watched paths (null: the 1-second fallback): the ledger files and the session folders that changed.</summary>
    private bool RefreshOpenBitFun(IReadOnlyCollection<string>? paths, long nowMs, long? todayStartMs = null)
    {
        if (_openBitFun is not { } source || !_openBitFunSeeded)
        {
            return false;
        }

        return source.Refresh(paths, nowMs, todayStartMs) is { } update && ApplyOpenBitFun(update, seeded: false);
    }

    private bool RediscoverOpenBitFun(long nowMs, long todayStartMs)
    {
        if (_openBitFun is not { } source || !_openBitFunSeeded)
        {
            return false;
        }

        var changed = source.Rediscover(todayStartMs, nowMs) is { } update && ApplyOpenBitFun(update, update.Seeded);
        RefreshOpenBitFunWatchRoots();
        return changed;
    }

    private bool ApplyOpenBitFun(OpenBitFunUpdate update, bool seeded)
    {
        foreach (var id in update.Removed)
        {
            _openBitFunPushed.Remove(id);
            _engine.RemoveAgent(id);
            _linksChanged |= _links.Remove(id);
        }

        var pushed = false;
        foreach (var agent in update.Agents.Values)
        {
            if (agent.LastLineMs is null || (_openBitFunPushed.TryGetValue(agent.Id, out var known) && known == agent))
            {
                continue;
            }

            var link = new AgentLink(agent.Id, LinkKind.OpenBitFunSession, agent.Id, agent.ParentId, null);
            if (!_links.TryGetValue(agent.Id, out var previous) || previous != link)
            {
                _links[agent.Id] = link;
                _linksChanged = true;
            }

            _openBitFunPushed[agent.Id] = agent;
            _engine.UpdateAgent(new AgentInfo(agent.Id, SourceKind.OpenBitFun, agent.Project, agent.Model, agent.IsSubagent, agent.Phase,
                agent.InFlightStartMs, agent.LastLineMs, _parents.GetValueOrDefault(agent.Id)));
            pushed = true;
        }

        long? liveNow = seeded ? null : Clock();
        foreach (var (response, completion) in update.Responses)
        {
            _responsesSeen++;
            _engine.Upsert(response, completion, seeded, liveNow);
            _observer?.OnResponse(response, completion, seeded);
        }

        return pushed || update.Responses.Count > 0 || update.Removed.Count > 0;
    }

    /// <summary>The first root that exists, else the first root, and whether a ledger or a home exists (METRICS 2.1).</summary>
    private (string Path, bool Available) OpenBitFunLocation()
    {
        if (_openBitFun is { } source)
        {
            return (source.DisplayRoot, source.Available);
        }

        var unread = new OpenBitFunSource(_openBitFunRoots, _deduper);
        return (unread.DisplayRoot, unread.Available);
    }
}
