using AgentSpeed.Core.Alma;
using AgentSpeed.Core.Engine;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// Alma (METRICS 4.25): one chat database per data folder, found by the 1-second check since its folder is not watched. Sub-agents link
/// to their thread and side chats to the thread they are beside.
/// </summary>
internal sealed partial class MonitorCore
{
    private readonly Dictionary<string, AlmaAgent> _almaPushed = new(StringComparer.Ordinal);
    private AlmaSource? _alma;
    private AlmaSource? _almaUnread;
    private IReadOnlyList<string> _almaRoots = [];
    private bool _almaSeeded;

    internal AlmaSource? Alma => _alma;

    private void InitializeAlma(SourceLocations locations)
    {
        _almaRoots = locations.AlmaRoots;
        if (_enabled.Contains(SourceKind.Alma) && _almaRoots.Count > 0)
        {
            _alma = new AlmaSource(_almaRoots, _deduper);
        }
    }

    private void SeedAlma(long todayStartMs, ref int discovered, ref int filesRead, ref long bytesRead)
    {
        if (_alma is not { } source || _almaSeeded)
        {
            return;
        }

        var (updates, found, read, bytes) = source.Seed(todayStartMs);
        ApplyAlma(updates);
        discovered += found;
        filesRead += read;
        bytesRead += bytes;
        _almaSeeded = true;
    }

    /// <summary>The 1-second check: every database whose file or <c>-wal</c> changed.</summary>
    private bool RefreshAlma() => _alma is { } source && _almaSeeded && ApplyAlma(source.Refresh());

    private bool RediscoverAlma(long todayStartMs) => _alma is { } source && _almaSeeded && ApplyAlma(source.Rediscover(todayStartMs));

    private bool ApplyAlma(List<AlmaUpdate> updates)
    {
        var changed = false;
        foreach (var update in updates)
        {
            changed |= ApplyAlma(update);
        }

        return changed;
    }

    private bool ApplyAlma(AlmaUpdate update)
    {
        foreach (var id in update.Removed)
        {
            _almaPushed.Remove(id);
            _engine.RemoveAgent(id);
            _linksChanged |= _links.Remove(id);
        }

        var pushed = false;
        foreach (var agent in update.Agents.Values)
        {
            if (agent.LastLineMs is null || (_almaPushed.TryGetValue(agent.Id, out var known) && known == agent))
            {
                continue;
            }

            var link = new AgentLink(agent.Id, LinkKind.AlmaThread, agent.Id, agent.ParentId, null);
            if (!_links.TryGetValue(agent.Id, out var previous) || previous != link)
            {
                _links[agent.Id] = link;
                _linksChanged = true;
            }

            _almaPushed[agent.Id] = agent;
            _engine.UpdateAgent(new AgentInfo(agent.Id, SourceKind.Alma, agent.Project, agent.Model, agent.IsSubagent, agent.Phase,
                agent.InFlightStartMs, agent.LastLineMs, _parents.GetValueOrDefault(agent.Id)));
            pushed = true;
        }

        // A call without a thread, or whose thread is not tracked, counts in the totals and makes no agent.
        long? liveNow = update.Seeded ? null : Clock();
        foreach (var (response, completion) in update.Responses)
        {
            _responsesSeen++;
            _engine.Upsert(response, completion, update.Seeded, liveNow);
            _observer?.OnResponse(response, completion, update.Seeded);
        }

        return pushed || update.Responses.Count > 0 || update.Removed.Count > 0;
    }

    /// <summary>The first folder that has a database, else the first folder, and whether any database exists (METRICS 2.1).</summary>
    private (string Path, bool Available) AlmaLocation()
    {
        // While the source is off, one that is never read names the location.
        var source = _alma ?? (_almaUnread ??= new AlmaSource(_almaRoots, _deduper));
        return (source.DisplayRoot, source.Available);
    }
}
