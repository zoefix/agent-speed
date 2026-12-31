using AgentSpeed.Core.IO;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Quota;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// Codex's homes besides the default one while the Codex list has its automatic entry: Orca's, one per account (METRICS 4.2), and the
/// agent-scoped ones of OpenClaw (4.14); and its rollouts, of which one file may have names in several homes.
/// </summary>
internal sealed partial class MonitorCore
{
    private readonly List<SourceRoot> _orcaWatchRoots = [];
    private OrcaCodexHomes? _orca;

    /// <summary>More than one Codex root exists, so a rollout may have names in several (METRICS 4.2 <i>Same file</i>).</summary>
    private bool _severalCodexRoots;

    /// <summary>Orca's homes as rediscovery finds them again; tests replace it.</summary>
    internal Func<OrcaCodexHomes> CurrentOrcaHomes { get; set; } = OrcaCodexHomes.Current;

    /// <summary>The names of the rollouts that are read and of those that are skipped; tests replace how it tells files apart.</summary>
    internal CodexFileNames CodexNames { get; init; } = new();

    /// <summary>
    /// New homes join behind the automatic ones known already, before the user locations; one of Orca's that is gone leaves with its
    /// files. Every other tracked file stays as it is. True when a root left.
    /// </summary>
    private bool RefreshCodexHomes()
    {
        if (!_locations.CodexAutomatic)
        {
            return false;
        }

        var before = _orca;
        _orca = before is null ? null : CurrentOrcaHomes();
        var wanted = (_locations with { OpenClawRoots = CurrentOpenClawRoots(), OrcaHomes = _orca }).CodexRoots();
        var changed = false;
        foreach (var gone in _roots.Where(r => r.Family == RootFamily.Codex && before?.Roots.Contains(r.Path, PathComparer) == true
                     && !wanted.Contains(r.Path, PathComparer)).ToList())
        {
            changed |= RemoveRoot(gone);
        }

        var next = 0;
        foreach (var path in wanted)
        {
            var at = _roots.FindIndex(r => r.Family == RootFamily.Codex && PathComparer.Equals(r.Path, path));
            if (at < 0)
            {
                at = next;
                _roots.Insert(at, new SourceRoot(RootFamily.Codex, path, Families.IsEnabled(RootFamily.Codex, _enabled)));
            }

            next = at + 1;
        }

        RefreshOrcaWatchRoots();
        return changed;
    }

    /// <summary>One watched folder per <c>codex-accounts</c> folder serves all its accounts.</summary>
    private void RefreshOrcaWatchRoots()
    {
        var wanted = _orca?.AccountFolders ?? [];
        _orcaWatchRoots.RemoveAll(root => !wanted.Contains(root.Path, PathComparer));
        foreach (var path in wanted)
        {
            if (!_orcaWatchRoots.Exists(root => PathComparer.Equals(root.Path, path)))
            {
                _orcaWatchRoots.Add(new SourceRoot(RootFamily.Codex, path, Families.IsEnabled(RootFamily.Codex, _enabled)));
            }
        }

        foreach (var root in _orcaWatchRoots)
        {
            root.Available = SafeDirectoryExists(root.Path);
        }
    }

    /// <summary>The root is an account's, inside a folder that is watched as a whole.</summary>
    private bool IsWatchedWithItsAccounts(SourceRoot root) => root.Family == RootFamily.Codex
        && _orcaWatchRoots.Exists(accounts => accounts.Available && LocationPaths.IsBelow(root.Path, accounts.Path));

    /// <summary>
    /// The files of a root now. Those of the Codex roots come from one discovery of all of them, made when the first is asked for.
    /// </summary>
    private IReadOnlyList<DiscoveredFile> FilesOf(
        SourceRoot root, ref Dictionary<SourceRoot, List<DiscoveredFile>>? codex, CancellationToken cancellationToken) =>
        root.Family == RootFamily.Codex
            ? (codex ??= DiscoverCodex(cancellationToken)).GetValueOrDefault(root) ?? []
            : TranscriptDiscovery.Enumerate(root.Path, root.Naming, cancellationToken);

    private Dictionary<SourceRoot, List<DiscoveredFile>> DiscoverCodex(CancellationToken cancellationToken)
    {
        var roots = _roots.Where(r => r is { Family: RootFamily.Codex, Enabled: true } && SafeDirectoryExists(r.Path)).ToList();
        var files = roots.ConvertAll(r => TranscriptDiscovery.Enumerate(r.Path, r.Naming, cancellationToken));
        CodexNames.Update(roots.Count > 1 ? files : [], IsReadAs);
        return roots.Zip(files).ToDictionary(pair => pair.First, pair => CodexNames.Read(pair.Second));
    }

    /// <summary>
    /// After every discovery: tells Codex's limits and the quota estimate whether several accounts may be at work (QUOTAS 3 <i>Several
    /// accounts</i>) and which names are one rollout.
    /// </summary>
    private void ShareCodexHomes()
    {
        _severalCodexRoots = _roots.Count(r => r is { Family: RootFamily.Codex, Enabled: true, Available: true }) > 1;
        var several = _severalCodexRoots || (Families.IsEnabled(RootFamily.Codex, _enabled) && _orca?.Accounts.Count > 0);
        CodexQuota?.Follow(several ? new CodexHomes(true, new Dictionary<string, string>(CodexNames.Skipped, PathComparer)) : CodexHomes.One);
    }

    /// <summary>The path is tracked and, as far as its last read tells, still names the file with this identity.</summary>
    private bool IsReadAs(string path, FileIdentity identity) => _files.TryGetValue(path, out var tracked)
        && (tracked.Tailer.Identity is not { FileIndex: not 0 } read || read == identity);

    /// <summary>
    /// Rollouts a watcher reported that are not tracked, in root order and then in path order: a further name of a file that is read
    /// means a change of that file, any other is a new file.
    /// </summary>
    private bool AddCodexFiles(IEnumerable<(SourceRoot Root, string Path)> reported, long todayStartMs)
    {
        var changed = false;
        foreach (var (root, path) in reported.OrderBy(r => _roots.IndexOf(r.Root)).ThenBy(r => r.Path, StringComparer.Ordinal).ToList())
        {
            if (!SafeFileExists(path))
            {
                continue;
            }

            var used = _severalCodexRoots
                ? CodexNames.Join(path, _files.Values.Where(f => f.Root.Family == RootFamily.Codex).Select(f => f.Path))
                : null;
            changed |= used is not null ? ReadLive(_files[used]) : AddRuntimeFile(root, path, todayStartMs);
        }

        return changed;
    }
}
