using AgentSpeed.Core.Alma;
using AgentSpeed.Core.Engine;

namespace AgentSpeed.Core.Monitoring;

internal sealed partial class MonitorCore
{
    private readonly List<SourceRoot> _almaWatchRoots = [];
    private AlmaSourceSet? _alma;
    private IReadOnlyList<string> _almaRootPaths = [];
    private bool _almaSeeded;

    internal AlmaSourceSet? Alma => _alma;

    private void InitializeAlma(SourceLocations locations)
    {
        _almaRootPaths = locations.AlmaRoots;
        if (_enabled.Contains(SourceKind.Alma) && _almaRootPaths.Count > 0)
        {
            _alma = new AlmaSourceSet(_almaRootPaths, _deduper);
        }
    }

    /// <summary>One watched folder per database folder; a database folder can change while its data folder fills in.</summary>
    private void RefreshAlmaAvailability()
    {
        if (_alma is null)
        {
            return;
        }

        var wanted = _alma.WatchDirectories();
        _almaWatchRoots.RemoveAll(root => !wanted.Contains(root.Path, PathComparer));
        foreach (var path in wanted)
        {
            if (!_almaWatchRoots.Exists(root => PathComparer.Equals(root.Path, path)))
            {
                _almaWatchRoots.Add(new SourceRoot(RootFamily.Alma, path, enabled: true));
            }
        }

        foreach (var root in _almaWatchRoots)
        {
            root.Available = _alma.Sources.Any(source => PathComparer.Equals(source.WatchDirectory, root.Path) && source.Available);
        }
    }

    private void SeedAlma(long todayStartMs)
    {
        if (_alma is not null && !_almaSeeded)
        {
            foreach (var update in _alma.Seed(todayStartMs))
            {
                ApplyAlma(update, seeded: true);
            }

            _almaSeeded = true;
        }
    }

    private bool RefreshAlma()
    {
        RefreshAlmaAvailability();
        var changed = false;
        foreach (var update in _alma?.Refresh() ?? [])
        {
            changed |= ApplyAlma(update, seeded: false);
        }

        return changed;
    }

    private bool ApplyAlma(AlmaUpdate update, bool seeded)
    {
        foreach (var id in update.Removed)
        {
            _engine.RemoveAgent(id);
            _linksChanged |= _links.Remove(id);
        }

        foreach (var state in update.Agents)
        {
            var link = new AgentLink(state.Id, LinkKind.AlmaSession, state.SessionId, state.ParentSessionId, 0);
            if (!_links.TryGetValue(state.Id, out var previous) || previous != link)
            {
                _links[state.Id] = link;
                _linksChanged = true;
            }

            _engine.UpdateAgent(new AgentInfo(state.Id, SourceKind.Alma, state.Project, state.Model,
                state.ParentSessionId is not null, state.Phase, state.StartMs, state.LastMs, _parents.GetValueOrDefault(state.Id)));
        }

        long? liveNow = seeded ? null : Clock();
        foreach (var (response, completion) in update.Responses)
        {
            _responsesSeen++;
            _engine.Upsert(response, completion, seeded, liveNow);
            _observer?.OnResponse(response, completion, seeded);
        }

        return update.Changed;
    }

    /// <summary>The first root whose database exists, else the first root, and whether any database exists (METRICS 2.1).</summary>
    private (string Path, bool Available) AlmaStatus()
    {
        if (_alma is { } alma)
        {
            return (alma.DisplayRoot, alma.Available);
        }

        var existing = _almaRootPaths.FirstOrDefault(root => SafeFileExists(AlmaDatabase.DatabasePath(root)));
        return (existing ?? (_almaRootPaths.Count > 0 ? _almaRootPaths[0] : string.Empty), existing is not null);
    }
}
