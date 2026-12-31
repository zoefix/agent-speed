using AgentSpeed.Core.IO;
using AgentSpeed.Core.Pi;
using AgentSpeed.Core.WorkBuddy;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// The values an agent's own facts do not hold (EXECUTION-MODES, Current values): session-current facts in another program's
/// database and values in config files, checked at startup and at every rediscovery.
/// </summary>
internal sealed partial class MonitorCore
{
    private readonly ConfiguredValues _configured = new();
    private readonly Dictionary<string, SessionStore> _workBuddySessions = new(PathComparer);
    private readonly Dictionary<string, PiDesktopStore> _piDesktopSessions = new(PathComparer);

    /// <summary>An agent takes the config files of the root it is read under (METRICS 2.1 Configured values).</summary>
    private ExecutionModes ConfiguredOf(TrackedFile tracked) =>
        _configured.Of(tracked.Parser.Source, tracked.Root.Path, tracked.Parser.AgentId, tracked.Parser.Model, ConfigFileOf(tracked.Root));

    /// <summary>
    /// The config file a root's list entry names (METRICS 2.1): Gemini CLI's settings file, agy's own for an Orca session folder (4.8).
    /// </summary>
    private string? ConfigFileOf(SourceRoot root) => root switch
    {
        { Family: RootFamily.Gemini } => _locations.GeminiSettingsOf(root.Path),
        { Naming: TranscriptNaming.AntigravitySlots } => _locations.OrcaConfig,
        _ => null,
    };

    /// <summary>Checks the files; every agent a change touches is pushed again. True when a value changed.</summary>
    private bool RefreshAgentContext()
    {
        var changed = _configured.Refresh();
        changed |= RefreshWorkBuddySessions();
        changed |= RefreshPiDesktopSessions();
        foreach (var tracked in _files.Values)
        {
            PushAgent(tracked);
        }

        return changed;
    }

    private bool RefreshWorkBuddySessions()
    {
        var read = _files.Values.Where(f => WorkBuddyPaths.IsWorkBuddy(f.Parser.Source) && f.Parser.LastLineMs is not null).ToList();
        var changed = false;
        foreach (var group in read.GroupBy(f => f.Root.Path, PathComparer))
        {
            if (!_workBuddySessions.TryGetValue(group.Key, out var store))
            {
                _workBuddySessions[group.Key] = store = WorkBuddyPaths.Sessions(group.Key);
            }

            changed |= store.Refresh([.. group.Select(f => WorkBuddyPaths.SessionId(f.Parser.AgentId))]);
            foreach (var tracked in group)
            {
                tracked.Parser.SessionModes = store.Of(WorkBuddyPaths.SessionId(tracked.Parser.AgentId));
            }
        }

        return changed;
    }

    /// <summary>The project and current effort of PI-Desktop's sessions, from the <c>pi.sqlite</c> beside their folder (METRICS 4.13).</summary>
    private bool RefreshPiDesktopSessions()
    {
        var read = _files.Values.Select(f => f.Parser).OfType<PiParser>().Where(p => p.IsDesktop).ToList();
        var changed = false;
        foreach (var group in read.GroupBy(p => PiDesktopPaths.DatabaseOf(p.AgentId), PathComparer).Where(g => g.Key.Length > 0))
        {
            if (!_piDesktopSessions.TryGetValue(group.Key, out var store))
            {
                _piDesktopSessions[group.Key] = store = new PiDesktopStore(group.Key);
            }

            changed |= store.Refresh([.. group.Select(p => PiDesktopPaths.SessionId(p.AgentId))]);
            foreach (var parser in group)
            {
                parser.DesktopSession = store.Of(PiDesktopPaths.SessionId(parser.AgentId));
            }
        }

        return changed;
    }
}
