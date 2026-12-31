using System.Diagnostics;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.Engine;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Omp;
using AgentSpeed.Core.OpenCode;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Pi;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Core.WorkBuddy;

namespace AgentSpeed.Core.Monitoring;

internal interface IResponseObserver
{
    void OnResponse(ParsedResponse response, bool isCompletion, bool seeded);
}

internal sealed record SeedReport(long ElapsedMs, int FilesDiscovered, int FilesRead, long BytesRead, int Responses);

/// <summary>
/// Owns discovery, tailing, parsing and the engine for one configuration (METRICS 2 and 5). Single-threaded:
/// every public member must be called from the monitor thread; only seeding fans file reads out to the pool.
/// </summary>
internal sealed partial class MonitorCore : IDisposable
{
    public const long BacklogWindowMs = 15 * 60_000;
    public const long LargeFileBytes = 256L * 1024 * 1024;
    public const long LargeFileTailBytes = 64L * 1024 * 1024;
    public const long RecentWriteWindowMs = 2 * 60_000;

    /// <summary>
    /// The startup backlog's files read ahead of the one being applied stay under this many bytes (one file at least):
    /// a read file holds its extracted lines and task lines until it is applied in startup order.
    /// </summary>
    private const long MaxBacklogBytesInFlight = 256L * 1024 * 1024;

    /// <summary>From this much to read at once, the startup backlog is read with blocking garbage collections.</summary>
    private const long LargeBacklogBytes = 64L * 1024 * 1024;

    /// <summary>A conversation database that keeps changing is read at most this often (METRICS 5.4).</summary>
    public static readonly TimeSpan DatabaseReadInterval = TimeSpan.FromMilliseconds(500);

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IReadOnlySet<SourceKind> _enabled;
    private readonly SourceSet _enabledSet;
    private readonly IResponseObserver? _observer;
    private readonly Deduper _deduper = new();
    private readonly SpeedEngine _engine;
    private readonly Dictionary<string, TrackedFile> _files = new(PathComparer);
    private readonly Dictionary<string, AgentLink> _links = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _parents = new(StringComparer.Ordinal);
    private readonly Collector _collector = new();
    private readonly List<SourceRoot> _roots = [];
    private readonly Dictionary<TrackedFile, BackgroundRead> _wholeReads = [];
    private readonly CancellationTokenSource _backgroundStop = new();
    private readonly OpenCodeSourceSet? _openCode;
    private readonly List<SourceRoot> _openCodeWatchRoots = [];
    private readonly IReadOnlyList<string> _openCodeRootPaths;
    private readonly SourceLocations _locations;
    private readonly SkydiveMonitor? _skydive;
    private readonly AntigravityConnections _connections = new();
    private readonly bool _ompAutomatic;
    private readonly bool _piAutomatic;
    private string? _piDesktopRoot;
    private bool _openCodeSeeded;
    private bool _linksChanged;
    private long _removedMalformedLines;
    private long _removedOversizedLines;
    private int _responsesSeen;
    private bool _partialHistory;
    private long? _observedAtMs;
    private long _seededFiles;
    private IReadOnlyList<AgentFrame>? _restingFrames;
    private IReadOnlyList<AgentStatus> _resting = [];

    public MonitorCore(
        MonitorConfiguration configuration,
        string codexRoot,
        string claudeRoot,
        string dshRoot,
        long todayStartMs,
        IResponseObserver? observer = null)
        : this(configuration, new SourceLocations(codexRoot, claudeRoot, dshRoot, string.Empty, []), todayStartMs, observer)
    {
    }

    public MonitorCore(
        MonitorConfiguration configuration,
        SourceLocations locations,
        long todayStartMs,
        IResponseObserver? observer = null,
        PriceBook? pricing = null,
        TimeZoneInfo? zone = null)
    {
        _enabled = configuration.EnabledSources;
        _enabledSet = SourceSet.From(_enabled);
        _observer = observer;
        _engine = new SpeedEngine(todayStartMs, pricing, zone);
        _locations = locations;
        if (configuration.SkydiveEnabled)
        {
            _skydive = new SkydiveMonitor(locations.MoreCodexRoots.Prepend(locations.CodexRoot));
        }
        foreach (var (family, path, naming) in locations.FileRoots())
        {
            _roots.Add(new SourceRoot(family, path, Families.IsEnabled(family, _enabled), naming));
        }

        _openCodeRootPaths = locations.OpenCodeRoots;
        if (Families.IsEnabled(RootFamily.OpenCode, _enabled) && _openCodeRootPaths.Count > 0)
        {
            _openCode = new OpenCodeSourceSet(_openCodeRootPaths, _deduper);
            foreach (var directory in _openCode.WatchDirectories())
            {
                _openCodeWatchRoots.Add(new SourceRoot(RootFamily.OpenCode, directory, enabled: true));
            }
        }

        InitializeZCode(locations);
        InitializeDevin(locations);
        InitializeQoder(locations);
        InitializeOpenBitFun(locations);
        InitializeMinimaxCode(locations);
        InitializeAlma(locations);
        InitializeOpenClaw(locations);
        InitializeHermes(locations, zone);
        _ompAutomatic = locations.OmpAutomatic;
        _piAutomatic = locations.PiAutomatic;
        _piDesktopRoot = locations.PiDesktopRoot;
        _orca = locations.OrcaHomes;
        RefreshAvailability();
    }

    /// <summary>Receives the Codex rollouts' limits (QUOTAS 3); set before seeding.</summary>
    internal Quota.CodexQuotaCollector? CodexQuota { get; init; }

    /// <summary>Receives every response the engine holds (QUOTAS 10.3); set before seeding.</summary>
    internal Action<ParsedResponse>? Spent
    {
        get => _engine.Spent;
        init => _engine.Spent = value;
    }

    /// <summary>Live reporting's statistics watch (METRICS 11.10), as last published; the monitor thread sets it before reading.</summary>
    internal Reporting.ReportPerfWatch PerfWatch { get; set; } = Reporting.ReportPerfWatch.Off;

    /// <summary>The 14-day baselines of the score card (METRICS 6.11), from the history store.</summary>
    internal Perf.IPerfBaselines? PerfBaselines
    {
        get => _engine.PerfBaselines;
        set => _engine.PerfBaselines = value;
    }

    /// <summary>OpenCode's databases in list order; null when OpenCode is disabled.</summary>
    internal OpenCodeSourceSet? OpenCode => _openCode;

    /// <summary>
    /// While running, whole-file reads (<c>.jsonl.zst</c>, legacy Gemini <c>.json</c>) happen on the pool and are applied
    /// later by <see cref="ApplyCompletedReads"/>, so the live loop never waits for them (METRICS 5.3).
    /// </summary>
    public bool ReadWholeFilesInBackground { get; set; }

    /// <summary>Raised on a pool thread when a background read finished.</summary>
    public Action? BackgroundReadCompleted { get; set; }

    /// <summary>Runs on the pool thread right before a background read (tests use it to make a read slow).</summary>
    internal Action<string>? BeforeBackgroundRead { get; set; }

    public int PendingReadCount => _wholeReads.Count;

    /// <summary>The live clock for live reporting's counting rule (METRICS 11.4); tests replace it.</summary>
    internal Func<long> Clock { get; set; } = static () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Live reporting's monotonic clock, which keeps counting while the computer sleeps (METRICS 11.9); tests replace it.</summary>
    internal Func<long> MonotonicClock { get; set; } = static () => Environment.TickCount64;

    /// <summary>Pi's automatic roots as rediscovery reads them again (METRICS 4.13); tests replace it.</summary>
    internal Func<IReadOnlyList<string>> AutomaticPiRoots { get; set; } = static () => LiveMonitor.DefaultPiRoots;

    /// <summary>PI-Desktop's root among them, as rediscovery reads it again (METRICS 4.13); tests replace it.</summary>
    internal Func<string> AutomaticPiDesktopRoot { get; set; } = static () => LiveMonitor.DefaultPiDesktopRoot;

    /// <summary>
    /// A new Pi root covers a folder read as omp so far: its files must count once, as Pi, so the session starts over
    /// with freshly resolved roots instead of moving them (today's omp responses would stay counted).
    /// </summary>
    public bool RestartRequested { get; private set; }

    /// <summary>Transcript roots (file families).</summary>
    public IReadOnlyList<SourceRoot> Roots => _roots;

    /// <summary>Every folder a file watcher should observe, including the OpenCode database folder.</summary>
    public IEnumerable<SourceRoot> WatchRoots => _roots.Where(root => !IsWatchedWithItsAccounts(root))
        .Concat(_orcaWatchRoots)
        .Concat(_zcodeWatchRoots)
        .Concat(_openCodeWatchRoots)
        .Concat(_openClawWatchRoots)
        .Concat(_hermesWatchRoots)
        .Concat(_devinWatchRoots)
        .Concat(_qoderWatchRoots)
        .Concat(_openBitFunWatchRoots)
        .Concat(_minimaxCodeWatchRoots);

    public bool AnyEnabledRootAvailable => _roots.Any(r => r.Enabled && r.Available) || _openCodeWatchRoots.Any(r => r.Available)
        || _zcode?.Available == true || _openClaw?.Available == true || _hermes?.Available == true || _devin?.Available == true
        || _qoder?.Available == true || _openBitFun?.Available == true || _minimaxCode?.Available == true || _alma?.Available == true;

    public int TrackedFileCount => _files.Count;

    /// <summary>The paths of the files that are read (tests).</summary>
    internal IReadOnlyCollection<string> TrackedPaths => _files.Keys;

    /// <summary>Antigravity databases with an open connection (METRICS 5.4 caps them).</summary>
    internal int OpenDatabaseConnections => _files.Values.Count(f => f.Tailer is AntigravityTailer { HasConnection: true });

    /// <summary>Open Antigravity connections that use <c>immutable=1</c> (closed conversations, METRICS 4.5).</summary>
    internal int ImmutableDatabaseConnections => _files.Values.Count(f => f.Tailer is AntigravityTailer { IsImmutable: true });

    public void RefreshAvailability()
    {
        RefreshZCodeAvailability();
        RefreshOrcaWatchRoots();
        RefreshOpenClawWatchRoots();
        RefreshHermesWatchRoots();
        RefreshDevinWatchRoots();
        RefreshQoderWatchRoots();
        RefreshOpenBitFunWatchRoots();
        RefreshMinimaxCodeWatchRoots();
        foreach (var root in _roots)
        {
            root.Available = SafeDirectoryExists(root.DetectionPath);
        }

        RefreshOpenCodeAvailability();
    }

    /// <summary>A watched OpenCode folder is available while a database of the list in it exists.</summary>
    private bool RefreshOpenCodeAvailability()
    {
        if (_openCode is null)
        {
            return false;
        }

        _openCode.CheckExists();
        var changed = false;
        foreach (var root in _openCodeWatchRoots)
        {
            var available = _openCode.Sources.Any(s => PathComparer.Equals(s.WatchDirectory, root.Path) && s.DatabaseExists);
            changed |= available != root.Available;
            root.Available = available;
        }

        return changed;
    }

    public void Dispose()
    {
        _backgroundStop.Cancel();
        if (_wholeReads.Count > 0)
        {
            try
            {
                Task.WaitAll([.. _wholeReads.Values.Select(r => r.Task)], TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
        }

        _wholeReads.Clear();
        _openCode?.Dispose();
        foreach (var tracked in _files.Values)
        {
            (tracked.Tailer as AntigravityTailer)?.Dispose();
        }

        _connections.CloseAll();
    }

    /// <summary>Applies whole-file reads that finished in the background, each in one step; true when anything changed.</summary>
    public bool ApplyCompletedReads()
    {
        if (_wholeReads.Count == 0)
        {
            return false;
        }

        var changed = false;
        foreach (var (tracked, read) in _wholeReads.Where(r => r.Value.Task.IsCompleted).ToList())
        {
            _wholeReads.Remove(tracked);
            if (!_files.TryGetValue(tracked.Path, out var current) || !ReferenceEquals(current, tracked))
            {
                continue;
            }

            try
            {
                var (prepared, began) = read.Task.GetAwaiter().GetResult();
                if (TryCommit(tracked, prepared, seeded: false) && (prepared.Result.BytesRead > 0 || prepared.Result.WasReset))
                {
                    Observe(began);
                    changed = true;
                }
            }
            catch (OperationCanceledException)
            {
                continue;
            }
            catch (Exception e)
            {
                HandleReadFailure(tracked, e);
                changed = true;
                continue;
            }

            if (read.Again)
            {
                StartBackgroundRead(tracked);
            }
        }

        return changed;
    }

    /// <summary>Reads the startup backlog of every enabled, available root (METRICS 5).</summary>
    public SeedReport Seed(long nowMs, long todayStartMs, CancellationToken cancellationToken, Action<double>? progress = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var plans = new List<ReadPlan>();
        var discovered = 0;
        Dictionary<SourceRoot, List<DiscoveredFile>>? codex = null;
        foreach (var root in _roots)
        {
            if (!root.Enabled || root.Seeded)
            {
                continue;
            }

            root.Available = SafeDirectoryExists(root.DetectionPath);
            if (!root.Available)
            {
                continue;
            }

            // A file reachable from two roots of the list is one file, under the first root that reaches it (METRICS 2.1).
            foreach (var file in FilesOf(root, ref codex, cancellationToken))
            {
                if (_files.ContainsKey(file.Path))
                {
                    continue;
                }

                discovered++;

                var tracked = NewTrackedFile(root, file.Path);
                _files[file.Path] = tracked;
                if (PlanInitialRead(tracked, file, todayStartMs) is { } plan)
                {
                    plans.Add(plan);
                }
            }

            root.Seeded = true;
        }

        // A large backlog allocates fast on several threads for a few seconds: blocking collections that compact keep its
        // short-lived objects from piling up in the background collector's older generations (lower peak memory).
        var latency = System.Runtime.GCSettings.LatencyMode;
        var large = plans.Sum(PlanBytes) >= LargeBacklogBytes;
        if (large)
        {
            System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.Batch;
        }

        int filesRead;
        long bytesRead;
        try
        {
            (filesRead, bytesRead) = ReadPlans(plans, seeded: true, cancellationToken, progress);
        }
        finally
        {
            if (large)
            {
                System.Runtime.GCSettings.LatencyMode = latency;
            }
        }
        if (_openCode is { } openCode && !_openCodeSeeded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefreshOpenCodeAvailability();
            var (updates, databasesRead, databaseBytes) = openCode.Seed(todayStartMs);
            foreach (var update in updates)
            {
                ApplyOpenCode(update, seeded: true);
            }

            discovered += updates.Count;
            filesRead += databasesRead;
            bytesRead += databaseBytes;
            _openCodeSeeded = true;
        }

        SeedZCode(todayStartMs);
        SeedOpenClaw(todayStartMs, cancellationToken, ref discovered, ref filesRead, ref bytesRead);
        SeedHermes(todayStartMs, cancellationToken, ref discovered, ref filesRead, ref bytesRead);
        SeedDevin(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
        SeedQoder(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
        SeedOpenBitFun(nowMs, todayStartMs, ref discovered, ref filesRead, ref bytesRead);
        SeedMinimaxCode(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
        SeedAlma(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
        RefreshAgentContext();
        return new SeedReport(stopwatch.ElapsedMilliseconds, discovered, filesRead, bytesRead, _responsesSeen);
    }

    /// <summary>Handles paths reported by a watcher. Returns true when anything was read.</summary>
    public bool ProcessPaths(IEnumerable<string> paths, long nowMs, long todayStartMs)
    {
        var began = MonotonicClock();
        return Observed(began, ProcessPathsCore(paths, nowMs, todayStartMs));
    }

    private bool ProcessPathsCore(IEnumerable<string> paths, long nowMs, long todayStartMs)
    {
        var changed = false;
        List<string>? openCodePaths = null;
        var zcodeChanged = false;
        var openClawChanged = false;
        var openClawNew = false;
        var hermesChanged = false;
        var devinChanged = false;
        var qoderChanged = false;
        var minimaxCodeChanged = false;
        List<string>? openBitFunPaths = null;
        List<(SourceRoot Root, string Path)>? codexPaths = null;
        foreach (var incoming in paths)
        {
            var path = incoming;
            path = DroidTranscriptOf(path);
            if (Path.GetFileName(path) == "summary.json")
            {
                var updates = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, "updates.jsonl");
                if (_roots.Any(root => root.Family == RootFamily.GrokBuild
                    && TranscriptDiscovery.IsAcceptablePath(root.Path, updates, TranscriptNaming.GrokBuildSession)))
                {
                    path = updates;
                }
            }
            if (_zcode?.IsWatchedPath(path) == true)
            {
                zcodeChanged = true;
                continue;
            }
            if (_openCode?.IsWatchedPath(path) == true)
            {
                (openCodePaths ??= []).Add(path);
                continue;
            }

            if (_openClaw?.IsWatchedPath(path) == true)
            {
                openClawChanged = true;
                openClawNew |= !_openClaw.IsTracked(path);
                continue;
            }

            if (_hermes?.IsWatchedPath(path) == true)
            {
                hermesChanged = true;
                continue;
            }

            if (_devin?.IsWatchedPath(path) == true)
            {
                devinChanged = true;
                continue;
            }

            if (_qoder?.IsWatchedPath(path) == true)
            {
                qoderChanged = true;
                continue;
            }

            if (_minimaxCode?.IsWatchedPath(path) == true)
            {
                minimaxCodeChanged = true;
                continue;
            }

            if (_openBitFun?.IsWatchedPath(path) == true)
            {
                (openBitFunPaths ??= []).Add(path);
                continue;
            }

            if (CodexNames.InUse(path) is { } name && _files.TryGetValue(name, out var used) && SafeFileExists(name))
            {
                changed |= ReadLive(used);
                continue;
            }

            if (_files.TryGetValue(path, out var tracked) || _files.TryGetValue(AntigravityPaths.DatabaseOf(path), out tracked))
            {
                if (!SafeFileExists(tracked.Path))
                {
                    Remove(tracked);
                    changed = true;
                }
                else
                {
                    changed |= ReadLive(tracked);
                }

                continue;
            }

            foreach (var root in _roots)
            {
                if (root.Enabled && root.Seeded && TranscriptDiscovery.IsAcceptablePath(root.Path, path, root.Naming))
                {
                    if (root.Family == RootFamily.Codex)
                    {
                        (codexPaths ??= []).Add((root, path));
                        break;
                    }

                    var file = root.Family == RootFamily.Antigravity ? AntigravityPaths.DatabaseOf(path) : path;
                    changed |= AddRuntimeFile(root, file, todayStartMs);
                    break;
                }
            }
        }

        if (codexPaths is not null)
        {
            changed |= AddCodexFiles(codexPaths, todayStartMs);
        }

        if (zcodeChanged && _zcodeSeeded)
        {
            changed |= RefreshZCode();
        }

        if (openCodePaths is not null && _openCodeSeeded && _openCode is { } openCode)
        {
            foreach (var update in openCode.Refresh(openCodePaths))
            {
                changed |= ApplyOpenCode(update, seeded: false);
            }
        }

        if (openClawChanged)
        {
            changed |= RefreshOpenClaw(discover: openClawNew);
        }

        if (hermesChanged)
        {
            changed |= RefreshHermes(discover: false);
        }

        if (devinChanged)
        {
            changed |= RefreshDevin();
        }

        if (qoderChanged)
        {
            changed |= RefreshQoder();
        }

        if (minimaxCodeChanged)
        {
            changed |= RefreshMinimaxCode();
        }

        if (openBitFunPaths is not null)
        {
            changed |= RefreshOpenBitFun(openBitFunPaths, nowMs, todayStartMs);
        }

        return changed;
    }

    /// <summary>1-second fallback: stats files modified in the last 2 minutes.</summary>
    public bool PollRecent(long nowMs)
    {
        var began = MonotonicClock();
        return Observed(began, PollRecentCore(nowMs));
    }

    private bool PollRecentCore(long nowMs)
    {
        var cutoff = DateTime.UnixEpoch.AddMilliseconds(nowMs - RecentWriteWindowMs);
        var changed = false;
        if (_openCodeSeeded && _openCode is { } openCode)
        {
            foreach (var update in openCode.RefreshIfChanged())
            {
                changed |= ApplyOpenCode(update, seeded: false);
            }
        }

        changed |= _zcodeSeeded && RefreshZCode();
        changed |= RefreshOpenClaw(discover: false);
        changed |= RefreshHermes(discover: false);
        changed |= RefreshDevin();
        changed |= RefreshQoder();
        changed |= RefreshMinimaxCode();
        changed |= RefreshAlma();
        changed |= RefreshOpenBitFun(null, nowMs);
        _connections.CloseIdle();
        List<TrackedFile>? due = null;
        foreach (var tracked in _files.Values)
        {
            if (tracked.KnownWriteUtc >= cutoff || tracked.Dirty || tracked.Parser is GrokBuild.GrokParser { PendingUsageCount: > 0 })
            {
                (due ??= []).Add(tracked);
            }
        }

        if (due is null)
        {
            return changed;
        }

        foreach (var tracked in due)
        {
            if (Stamp(tracked) is not { } stamp)
            {
                Remove(tracked);
                changed = true;
            }
            else if (tracked.Dirty || stamp.Length != tracked.KnownLength || stamp.WriteUtc != tracked.KnownWriteUtc)
            {
                changed |= ReadLive(tracked);
            }
        }

        return changed;
    }

    /// <summary>10-second full rediscovery; also seeds roots that appeared after startup.</summary>
    public bool Rediscover(long nowMs, long todayStartMs, CancellationToken cancellationToken)
    {
        var began = MonotonicClock();
        return Observed(began, RediscoverCore(nowMs, todayStartMs, cancellationToken));
    }

    private bool RediscoverCore(long nowMs, long todayStartMs, CancellationToken cancellationToken)
    {
        var changed = false;
        if (_openCode is { } openCode && _openCodeSeeded)
        {
            changed |= RefreshOpenCodeAvailability();
            foreach (var update in openCode.Rediscover(nowMs, todayStartMs))
            {
                changed |= ApplyOpenCode(update, seeded: update.Reset);
            }
        }

        RefreshZCodeAvailability();
        if (_zcodeSeeded)
        {
            changed |= RefreshZCode();
        }

        if (_devin is not null && !_devinSeeded)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedDevin(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RediscoverDevin(todayStartMs);
        }

        if (_qoder is not null && !_qoderSeeded)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedQoder(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RediscoverQoder(todayStartMs);
        }

        if (_openBitFun is not null && !_openBitFunSeeded)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedOpenBitFun(nowMs, todayStartMs, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RediscoverOpenBitFun(nowMs, todayStartMs);
        }

        if (_minimaxCode is not null && !_minimaxCodeSeeded)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedMinimaxCode(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RediscoverMinimaxCode(todayStartMs);
        }

        if (_alma is not null && !_almaSeeded)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedAlma(todayStartMs, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RediscoverAlma(todayStartMs);
        }

        changed |= LeaveMovedPiDesktopRoot();
        AddNewPiRoots();
        if (RestartRequested)
        {
            return changed;
        }

        AddNewOmpRoots();
        changed |= RefreshCodexHomes();
        RefreshOpenClawWatchRoots();
        if (_openClaw is not null && !_openClawSeeded && _openClaw.Available)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedOpenClaw(todayStartMs, cancellationToken, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RefreshOpenClaw(discover: true);
        }

        if (_hermes is not null && !_hermesSeeded && _hermes.Available)
        {
            var (discovered, filesRead, bytesRead) = (0, 0, 0L);
            SeedHermes(todayStartMs, cancellationToken, ref discovered, ref filesRead, ref bytesRead);
            changed = true;
        }
        else
        {
            changed |= RefreshHermes(discover: true);
        }

        Dictionary<SourceRoot, List<DiscoveredFile>>? codex = null;
        foreach (var root in _roots.ToList())
        {
            if (!root.Enabled)
            {
                continue;
            }

            var available = SafeDirectoryExists(root.DetectionPath);
            changed |= available != root.Available;
            root.Available = available;
            if (!available)
            {
                continue;
            }

            if (!root.Seeded)
            {
                Seed(nowMs, todayStartMs, cancellationToken);
                codex = null;
                changed = true;
                continue;
            }

            var seen = new HashSet<string>(PathComparer);
            foreach (var file in FilesOf(root, ref codex, cancellationToken))
            {
                seen.Add(file.Path);
                if (!_files.TryGetValue(file.Path, out var tracked))
                {
                    changed |= AddRuntimeFile(root, file.Path, todayStartMs, file);
                }
                else if (file.Length != tracked.KnownLength || file.LastWriteUtc != tracked.KnownWriteUtc)
                {
                    changed |= ReadLive(tracked);
                }
            }

            foreach (var tracked in _files.Values.Where(f => f.Root == root && !seen.Contains(f.Path)).ToList())
            {
                Remove(tracked);
                changed = true;
            }
        }

        return RefreshAgentContext() || changed;
    }

    /// <summary>Files of that source with at least one line today; the WorkBuddy format counts main sessions only (DESIGN 5).</summary>
    public int SessionCount(SourceKind kind, long todayStartMs)
    {
        if (kind == SourceKind.OpenCode)
        {
            return _openCode?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.ZCode)
        {
            return _zcode?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.OpenClaw)
        {
            return _openClaw?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.Hermes)
        {
            return _hermes?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.Devin)
        {
            return _devin?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.Qoder)
        {
            return _qoder?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.OpenBitFun)
        {
            return _openBitFun?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.MinimaxCode)
        {
            return _minimaxCode?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        if (kind == SourceKind.Alma)
        {
            return _alma?.ActiveSessionCount(todayStartMs) ?? 0;
        }

        var mainOnly = WorkBuddyPaths.WritesWorkBuddyFormat(kind)
            || kind is SourceKind.Kimi or SourceKind.GrokBuild or SourceKind.Pi or SourceKind.Droid or SourceKind.QoderCli;
        var count = 0;
        foreach (var tracked in _files.Values)
        {
            if (tracked.Parser.Source == kind && tracked.Parser.LastLineMs >= todayStartMs
                && !(mainOnly && tracked.Parser.IsSubagent))
            {
                count++;
            }
        }

        return count;
    }

    public IReadOnlyList<MonitorWarning> Warnings(int unfinalizedToday = 0)
    {
        var warnings = new List<MonitorWarning>();
        if (_partialHistory)
        {
            warnings.Add(new MonitorWarning.PartialHistory());
        }

        var unreadable = UnreadableFileCount;
        if (unreadable > 0)
        {
            warnings.Add(new MonitorWarning.UnreadableFiles(unreadable));
        }

        var malformed = MalformedLineCount;
        if (malformed > 0)
        {
            warnings.Add(new MonitorWarning.MalformedLines((int)Math.Min(malformed, int.MaxValue)));
        }

        if (unfinalizedToday > 0)
        {
            warnings.Add(new MonitorWarning.UnfinalizedUsage(unfinalizedToday));
        }

        if (_zcode?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.ZCode));
        }

        if (_openCode?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.OpenCode));
        }

        if (_files.Values.Any(f => f.Parser is AntigravityParser { Unsupported: true }))
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.Antigravity));
        }

        if (_openClaw?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.OpenClaw));
        }

        if (_devin?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.Devin));
        }

        if (_qoder?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.Qoder));
        }

        if (_minimaxCode?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.MinimaxCode));
        }

        if (_alma?.Unsupported == true)
        {
            warnings.Add(new MonitorWarning.UnsupportedFormat(SourceKind.Alma));
        }

        return warnings;
    }

    public long MalformedLineCount =>
        _removedMalformedLines + _files.Values.Sum(f => f.Parser.MalformedLines) + (_openCode?.MalformedRows ?? 0)
        + (_openClaw?.MalformedLines ?? 0) + (_hermes?.MalformedLines ?? 0) + (_devin?.MalformedRows ?? 0) + (_qoder?.MalformedRows ?? 0)
        + (_openBitFun?.MalformedRows ?? 0) + (_minimaxCode?.MalformedRows ?? 0) + (_alma?.MalformedRows ?? 0);

    public long OversizedLineCount => _removedOversizedLines + _files.Values.Sum(f => f.Tailer.OversizedLines) + (_hermes?.OversizedLines ?? 0);

    public int UnreadableFileCount =>
        _files.Values.Count(f => f.Unreadable) + (_openCode?.UnreadableCount ?? 0) + (_zcode?.UnreadableCount ?? 0)
        + (_openClaw?.UnreadableCount ?? 0) + (_hermes?.UnreadableCount ?? 0) + (_devin?.UnreadableCount ?? 0)
        + (_qoder?.UnreadableCount ?? 0) + (_openBitFun?.UnreadableCount ?? 0) + (_minimaxCode?.UnreadableCount ?? 0)
        + (_alma?.UnreadableCount ?? 0);

    public bool PartialHistory => _partialHistory;

    /// <param name="subsets">Source sets whose measured peak today the snapshot reports in <see cref="SpeedSnapshot.SubsetPeaks"/>.</param>
    public (SpeedSnapshot Snapshot, IReadOnlyList<SpeedEvent> Events) BuildSnapshot(
        long nowMs, long todayStartMs, MonitorState state, bool observeLive, IReadOnlyCollection<SourceSet>? subsets) =>
        BuildSnapshot(nowMs, todayStartMs, state, observeLive, subsets?.Select(set => new SubsetKey(set)).ToArray());

    /// <param name="subsets">
    /// Subsets whose measured peak today the snapshot reports: every host's in <see cref="SpeedSnapshot.SubsetPeaks"/>, those
    /// with hosts in <see cref="SpeedSnapshot.HostSubsetPeaks"/>.
    /// </param>
    public (SpeedSnapshot Snapshot, IReadOnlyList<SpeedEvent> Events) BuildSnapshot(
        long nowMs, long todayStartMs, MonitorState state, bool observeLive, IReadOnlyCollection<SubsetKey>? subsets = null)
    {
        ResolveParents();
        _engine.FollowPerfWatch(PerfWatch);
        var frame = _engine.Compute(nowMs, todayStartMs, observeLive);
        var agents = frame.Agents.Select(a => Status(a, nowMs)).ToList();
        if (!ReferenceEquals(frame.RestingAgents, _restingFrames))
        {
            _restingFrames = frame.RestingAgents;
            _resting = [.. frame.RestingAgents.Select(a => Status(a, nowMs))];
        }

        var local = Enum.GetValues<SourceKind>()
            .Select(kind => WithEngineSums(
                BuildSourceStatus(kind, todayStartMs, frame.SourceLive[(int)kind],
                    frame.SourceToday[(int)kind], agents.Count(a => a.Source == kind && a.Phase == AgentPhase.Generating),
                    frame.SourceLiveEstimated[(int)kind]),
                frame))
            .ToList();
        var sources = WithRemoteSources(local);
        var warnings = Warnings(frame.UnfinalizedToday);
        var peaks = subsets is { Count: > 0 } ? SubsetPeaks(subsets) : (SpeedSnapshot.Empty.SubsetPeaks, SpeedSnapshot.Empty.HostSubsetPeaks);
        var (hosts, hostSources) = _remote.HasHosts ? HostStatuses(frame, local, warnings) : ([], []);

        var snapshot = new SpeedSnapshot(
            DateTimeOffset.FromUnixTimeMilliseconds(nowMs),
            state,
            frame.Live,
            frame.EstimatedShare,
            frame.PeakToday,
            frame.PeakTodayAtMs is { } at ? UnixTime.FromMs(at) : null,
            frame.AverageToday,
            frame.Today,
            sources,
            agents,
            frame.GeneratingCount,
            frame.ToolsCount,
            frame.History,
            frame.LastResponse,
            warnings)
        {
            SubsetPeaks = peaks.Item1,
            Skydive = _skydive?.Read(nowMs, todayStartMs),
            HostSubsetPeaks = peaks.Item2,
            DayStart = DateTimeOffset.FromUnixTimeMilliseconds(todayStartMs),
            LiveCost = frame.LiveCost,
            TodayCost = frame.TodayCost,
            Report = frame.Report,
            TodayModes = frame.TodayModes,
            ObservedAtMs = _observedAtMs,
            Hosts = hosts,
            HostSources = hostSources,
            RestingAgents = _resting,
        };
        _observedAtMs = null;
        return (snapshot, frame.Events);
    }

    private static AgentStatus Status(AgentFrame a, long nowMs) => new(
        a.Info.Id,
        a.Info.Source,
        a.Info.Project ?? string.Empty,
        a.Info.Model,
        a.Phase,
        a.Info.IsSubagent,
        a.Live,
        a.RecentSpeed,
        UnixTime.FromMs(a.Info.LastLineMs ?? nowMs),
        a.ParentId)
    {
        Modes = a.Info.Modes, SessionModes = a.Info.SessionModes, ConfiguredModes = a.Info.ConfiguredModes,
        Intelligence = a.Intelligence, Perf = a.Perf, Work = a.Work, Host = a.Info.Host,
        InFlightSince = a.Phase == AgentPhase.Generating && a.Info.InFlightStartMs is { } start ? UnixTime.FromMs(start) : null,
        OutputSinceInFlight = a.OutputSinceInFlight,
        LastResponseEnd = a.LastEndMs is { } end ? UnixTime.FromMs(end) : null,
        RepeatFailureAt = a.RepeatFailureMs is { } failure ? UnixTime.FromMs(failure) : null,
    };

    /// <summary>A read that began at <paramref name="began"/> changed the engine: the next snapshot keeps the earliest such time.</summary>
    private void Observe(long began) => _observedAtMs = _observedAtMs is { } earliest ? Math.Min(earliest, began) : began;

    private bool Observed(long began, bool changed)
    {
        if (changed)
        {
            Observe(began);
        }

        return changed;
    }

    /// <summary>A disabled source carries no cost or intelligence, like its tokens.</summary>
    private static SourceStatus WithEngineSums(SourceStatus status, EngineFrame frame)
    {
        var index = (int)status.Kind;
        return !status.Enabled || frame.SourceLiveCost.Length <= index ? status : status with
        {
            LiveCost = frame.SourceLiveCost[index],
            TodayCost = frame.SourceTodayCost[index],
            UnpricedModels = frame.SourceUnpricedModels[index],
            UnpricedFacts = frame.SourceUnpricedFacts[index],
            Intelligence = frame.SourceIntelligence[index],
            TodayModes = frame.TodayModes.Where(m => m.Source == status.Kind).ToArray(),
        };
    }

    /// <summary>Snapshot while seeding: no measurements yet, only the state and the sources.</summary>
    public SpeedSnapshot BuildStartingSnapshot(long nowMs, long todayStartMs, double progress)
    {
        var sources = Enum.GetValues<SourceKind>()
            .Select(kind => BuildSourceStatus(kind, todayStartMs, Rate.Zero, TokenTotals.Zero, 0))
            .ToList();
        return SpeedSnapshot.Empty with
        {
            Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(nowMs),
            State = MonitorState.Starting(Math.Clamp(progress, 0, 1)),
            Sources = sources,
            DayStart = DateTimeOffset.FromUnixTimeMilliseconds(todayStartMs),
        };
    }

    private SourceStatus BuildSourceStatus(
        SourceKind kind, long todayStartMs, Rate live, TokenTotals today, int activeAgents, Rate liveEstimated = default)
    {
        var enabled = _enabled.Contains(kind);
        string path;
        bool available, rootEnabled;
        if (kind == SourceKind.ZCode)
        {
            (path, available) = ZCodeStatus();
            rootEnabled = _zcode is not null;
        }
        else if (kind == SourceKind.OpenClaw)
        {
            (path, available) = OpenClawStatus();
            rootEnabled = _openClaw is not null;
        }
        else if (kind == SourceKind.Hermes)
        {
            (path, available) = HermesStatus();
            rootEnabled = _hermes is not null;
        }
        else if (kind == SourceKind.Devin)
        {
            (path, available) = DevinLocation();
            rootEnabled = _devin is not null;
        }
        else if (kind == SourceKind.Qoder)
        {
            (path, available) = QoderLocation();
            rootEnabled = _qoder is not null;
        }
        else if (kind == SourceKind.OpenBitFun)
        {
            (path, available) = OpenBitFunLocation();
            rootEnabled = _openBitFun is not null;
        }
        else if (kind == SourceKind.MinimaxCode)
        {
            (path, available) = MinimaxCodeLocation();
            rootEnabled = _minimaxCode is not null;
        }
        else if (kind == SourceKind.Alma)
        {
            (path, available) = AlmaLocation();
            rootEnabled = _alma is not null;
        }
        else if (kind == SourceKind.OpenCode)
        {
            (path, available) = OpenCodeStatus();
            rootEnabled = _openCode is not null;
        }
        else
        {
            // The first detected root names the source, else the first root (METRICS 2.1).
            var family = Families.Of(kind);
            var roots = _roots.Where(r => r.Family == family).ToList();
            var detected = roots.FirstOrDefault(r => r.Available);
            path = detected?.Path ?? (roots.Count > 0 ? roots[0].Path : string.Empty);
            available = detected is not null;
            rootEnabled = roots.Any(r => r.Enabled);
        }

        return new SourceStatus(
            kind,
            enabled,
            path,
            available,
            rootEnabled ? SessionCount(kind, todayStartMs) : 0,
            enabled ? live : Rate.Zero,
            enabled ? today : TokenTotals.Zero,
            enabled ? activeAgents : 0,
            enabled ? liveEstimated : Rate.Zero)
        { ConfiguredModes = kind == SourceKind.Codex && path.Length > 0 ? _configured.Of(kind, path, string.Empty, null) : ExecutionModes.Empty };
    }

    /// <summary>The first root whose database exists, else the first root, and whether any database exists (METRICS 2.1).</summary>
    private (string Path, bool Available) OpenCodeStatus()
    {
        if (_openCode is { } openCode)
        {
            return (openCode.DisplayRoot, openCode.Sources.Any(s => s.DatabaseExists));
        }

        var existing = _openCodeRootPaths.FirstOrDefault(root => SafeFileExists(OpenCodeDatabase.DatabasePath(root)));
        return (existing ?? (_openCodeRootPaths.Count > 0 ? _openCodeRootPaths[0] : string.Empty), existing is not null);
    }

    private ReadPlan? PlanInitialRead(TrackedFile tracked, DiscoveredFile file, long todayStartMs)
    {
        tracked.KnownLength = file.Length;
        tracked.KnownWriteUtc = file.LastWriteUtc;
        var modifiedMs = new DateTimeOffset(DateTime.SpecifyKind(file.LastWriteUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        if (modifiedMs < todayStartMs - BacklogWindowMs)
        {
            if (tracked.Parser is Droid.DroidParser droid)
            {
                return PlanDroidAtEnd(tracked, droid, file);
            }

            StartAtEnd(tracked, file);
            return null;
        }

        // A frame stream cannot be entered in the middle (METRICS 5.1).
        if (file.Length > LargeFileBytes && tracked.Tailer is ZstdFrameTailer)
        {
            _partialHistory = true;
            tracked.Tailer.StartAt(file.Length);
            return null;
        }

        if (file.Length > DocumentTailer.MaxBytes && tracked.Tailer is DocumentTailer)
        {
            _partialHistory = true;
            StartAtEnd(tracked, file);
            return null;
        }

        if (file.Length > LargeFileBytes && tracked.Tailer is FileTailer)
        {
            _partialHistory = true;
            return new ReadPlan(
                tracked, file.LastWriteUtc, file.Length - LargeFileTailBytes, StartAlignment.SkipToNextLine, file.Length);
        }

        return new ReadPlan(tracked, file.LastWriteUtc, 0, StartAlignment.None, file.Length);
    }

    private static void StartAtEnd(TrackedFile tracked, DiscoveredFile file)
    {
        if (tracked.Tailer is WholeFileTailer whole)
        {
            whole.StartAtEnd(file.Length, file.LastWriteUtc);
        }
        else if (tracked.Tailer is AntigravityTailer database)
        {
            database.StartAtEnd(file.Length, file.LastWriteUtc);
        }
        else
        {
            tracked.Tailer.StartAt(file.Length, StartAlignment.SkipPartialLine);
        }
    }

    private (int Files, long Bytes) ReadPlans(
        List<ReadPlan> plans, bool seeded, CancellationToken cancellationToken, Action<double>? progress)
    {
        plans.Sort(static (a, b) =>
        {
            var byTime = a.LastWriteUtc.CompareTo(b.LastWriteUtc);
            return byTime != 0 ? byTime : string.CompareOrdinal(a.File.Path, b.File.Path);
        });

        var totalBytes = Math.Max(1, plans.Sum(p => Math.Max(0, p.ExpectedLength - p.StartOffset)));
        var degree = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

        var inFlight = new Queue<(ReadPlan Plan, Task<Prepared> Task)>();
        long inFlightBytes = 0;
        long doneBytes = 0, bytesRead = 0;
        var filesRead = 0;
        var next = 0;
        try
        {
            while (next < plans.Count || inFlight.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                while (next < plans.Count && inFlight.Count < degree
                       && (inFlight.Count == 0 || inFlightBytes + PlanBytes(plans[next]) <= MaxBacklogBytesInFlight))
                {
                    var plan = plans[next++];
                    inFlightBytes += PlanBytes(plan);
                    plan.File.Tailer.StartAt(plan.StartOffset, plan.Align);
                    inFlight.Enqueue((plan, Task.Run(() => Prepare(plan.File, cancellationToken), cancellationToken)));
                }

                var (current, task) = inFlight.Dequeue();
                inFlightBytes -= PlanBytes(current);
                Prepared prepared;
                try
                {
                    prepared = task.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    HandleReadFailure(current.File, e);
                    continue;
                }

                if (!TryCommit(current.File, prepared, seeded) || !current.Counted)
                {
                    continue;
                }

                current.File.SeedOrder ??= ++_seededFiles;
                filesRead++;
                bytesRead += prepared.Result.BytesRead;
                doneBytes += Math.Max(0, current.ExpectedLength - current.StartOffset);
                progress?.Invoke((double)doneBytes / totalBytes);
            }
        }
        finally
        {
            if (inFlight.Count > 0)
            {
                try
                {
                    Task.WaitAll([.. inFlight.Select(i => i.Task)], TimeSpan.FromSeconds(5));
                }
                catch (AggregateException)
                {
                }
            }
        }

        return (filesRead, bytesRead);
    }

    private static long PlanBytes(ReadPlan plan) => Math.Max(0, plan.ExpectedLength - plan.StartOffset);

    private static Prepared Prepare(TrackedFile tracked, CancellationToken cancellationToken)
    {
        var batch = tracked.Parser.NewBatch();
        tracked.Parser.PrepareBatch(batch, tracked.Tailer.Offset);
        var result = tracked.Tailer.ReadAppended(batch, cancellationToken);
        return new Prepared(batch, result);
    }

    private bool TryCommit(TrackedFile tracked, Prepared prepared, bool seeded)
    {
        try
        {
            Commit(tracked, prepared, seeded);
            return true;
        }
        catch (Exception)
        {
            tracked.Unreadable = true;
            _collector.Items.Clear();
            return false;
        }
    }

    private void Commit(TrackedFile tracked, Prepared prepared, bool seeded)
    {
        if (prepared.Result.WasReset)
        {
            tracked.Parser.Reset();
        }

        _collector.Items.Clear();
        _engine.FollowPerfWatch(PerfWatch);
        tracked.Parser.Seeding = seeded;
        tracked.Parser.CallSink = _collector;
        try
        {
            prepared.Batch.ApplyTo(_collector);
        }
        finally
        {
            tracked.Parser.Seeding = false;
            tracked.Parser.CallSink = null;
        }

        _partialHistory |= tracked.Tailer is DocumentTailer { Oversized: true } || tracked.Parser is GrokBuild.GrokParser { PendingOverflow: true };
        tracked.KnownLength = prepared.Result.Length;
        tracked.KnownWriteUtc = prepared.Result.LastWriteUtc;
        tracked.Unreadable = false;
        if (tracked.Tailer is AntigravityTailer database)
        {
            _connections.Touch(database);
        }

        PushAgent(tracked);
        long? liveNowMs = seeded ? null : Clock();
        foreach (var (response, isCompletion, agentId, call) in _collector.Items)
        {
            if (response is null)
            {
                // A tool call's first result read live (METRICS 11.10), in read order among the responses.
                if (liveNowMs is { } now && _enabled.Contains(tracked.Parser.Source))
                {
                    _engine.CountCall(agentId!, tracked.Parser.Source, call, now);
                }

                continue;
            }

            _responsesSeen++;
            if (_enabled.Contains(response.Source))
            {
                _engine.Upsert(response, isCompletion, seeded, liveNowMs);
            }

            _observer?.OnResponse(response, isCompletion, seeded);
        }

        _collector.Items.Clear();
    }

    private bool ReadLive(TrackedFile tracked)
    {
        if (ReadWholeFilesInBackground && tracked.Tailer is WholeFileTailer)
        {
            StartBackgroundRead(tracked);
            return false;
        }

        if (tracked.Tailer is AntigravityTailer database)
        {
            // The first (complete) read of a database runs off the live loop; later reads are rate limited (METRICS 5.4).
            if (_wholeReads.ContainsKey(tracked) || (ReadWholeFilesInBackground && database.NeedsCompleteRead))
            {
                tracked.Dirty = false;
                StartBackgroundRead(tracked);
                return false;
            }

            if (database.LastReadTimestamp != 0 && Stopwatch.GetElapsedTime(database.LastReadTimestamp) < DatabaseReadInterval)
            {
                tracked.Dirty = true;
                return false;
            }

            tracked.Dirty = false;
        }

        try
        {
            var previousVersion = tracked.Parser.Version;
            var prepared = Prepare(tracked, CancellationToken.None);
            return TryCommit(tracked, prepared, seeded: false)
                && (prepared.Result.BytesRead > 0 || prepared.Result.WasReset || tracked.Parser.Version != previousVersion);
        }
        catch (Exception e)
        {
            HandleReadFailure(tracked, e);
            return false;
        }
    }

    private void StartBackgroundRead(TrackedFile tracked)
    {
        if (_wholeReads.TryGetValue(tracked, out var running))
        {
            running.Again = true;
            return;
        }

        var token = _backgroundStop.Token;
        var before = BeforeBackgroundRead;
        var clock = MonotonicClock;
        var task = Task.Run(() =>
        {
            before?.Invoke(tracked.Path);
            var began = clock();
            return (Prepare(tracked, token), began);
        }, token);
        _wholeReads[tracked] = new BackgroundRead(task);
        task.ContinueWith(
            static (_, state) => ((Action?)state)?.Invoke(),
            BackgroundReadCompleted,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private bool AddRuntimeFile(SourceRoot root, string path, long todayStartMs, DiscoveredFile? known = null)
    {
        DiscoveredFile file;
        if (known is { } discovered)
        {
            file = discovered;
        }
        else
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return false;
            }

            file = new DiscoveredFile(info.FullName, info.Length, info.LastWriteTimeUtc);
        }

        if (_files.ContainsKey(file.Path))
        {
            return false;
        }

        var tracked = NewTrackedFile(root, file.Path);
        _files[file.Path] = tracked;
        if (PlanInitialRead(tracked, file, todayStartMs) is not { } plan)
        {
            return false;
        }

        tracked.Tailer.StartAt(plan.StartOffset, plan.Align);
        return ReadLive(tracked);
    }

    private void PushAgent(TrackedFile tracked)
    {
        var parser = tracked.Parser;
        if (parser.Version == tracked.PushedVersion && _configured.Version == tracked.PushedConfiguredVersion)
        {
            return;
        }

        tracked.PushedVersion = parser.Version;
        tracked.PushedConfiguredVersion = _configured.Version;
        if (parser.LastLineMs is null)
        {
            return;
        }

        if (!_enabled.Contains(parser.Source))
        {
            _engine.RemoveAgent(parser.AgentId);
            _linksChanged |= _links.Remove(parser.AgentId);
            return;
        }

        var link = AgentLink.Of(parser);
        if (!_links.TryGetValue(parser.AgentId, out var known) || known != link)
        {
            _links[parser.AgentId] = link;
            _linksChanged = true;
        }

        _engine.UpdateAgent(new AgentInfo(
            parser.AgentId,
            parser.Source,
            parser.Project ?? DisplayProject(parser),
            parser.Model,
            parser.IsSubagent,
            parser.Phase,
            parser.InFlightStartMs,
            parser.LastLineMs,
            _parents.GetValueOrDefault(parser.AgentId))
        {
            Modes = parser.Modes, SessionModes = parser.SessionModes, ConfiguredModes = ConfiguredOf(tracked), Work = parser.WorkActions,
        });
    }

    /// <summary>Applies one read of the OpenCode database; true when anything changed.</summary>
    private bool ApplyOpenCode(OpenCodeUpdate update, bool seeded)
    {
        foreach (var id in update.Removed)
        {
            _engine.RemoveAgent(id);
            _linksChanged |= _links.Remove(id);
        }

        foreach (var state in update.Agents.Values)
        {
            PushOpenCodeAgent(state);
        }

        long? liveNowMs = seeded ? null : Clock();
        foreach (var (response, isCompletion) in update.Responses)
        {
            _responsesSeen++;
            _engine.Upsert(response, isCompletion, seeded, liveNowMs);
            _observer?.OnResponse(response, isCompletion, seeded);
        }

        return !update.IsEmpty;
    }

    private void PushOpenCodeAgent(OpenCodeAgentState state)
    {
        if (state.LastLineMs is null)
        {
            return;
        }

        var link = new AgentLink(state.Id, LinkKind.OpenCodeSession, state.SessionId, state.ParentSessionId, state.CreatedMs);
        if (!_links.TryGetValue(state.Id, out var known) || known != link)
        {
            _links[state.Id] = link;
            _linksChanged = true;
        }

        _engine.UpdateAgent(new AgentInfo(
            state.Id,
            SourceKind.OpenCode,
            state.Project,
            state.Model,
            state.IsSubagent,
            state.Phase,
            state.InFlightStartMs,
            state.LastLineMs,
            _parents.GetValueOrDefault(state.Id)) { Modes = state.Modes });
    }

    /// <summary>
    /// What the UI shows when a transcript names no project: an Antigravity conversation without a workspace shows its
    /// store (<c>antigravity-cli</c>, <c>antigravity</c>, <c>antigravity-ide</c>), or <c>orca</c> in an Orca slot. Display
    /// only; parsers keep null.
    /// </summary>
    private static string? DisplayProject(TranscriptParser parser) =>
        parser is AntigravityParser ? AntigravityPaths.StoreNameOf(parser.AgentId) : null;

    /// <summary>Every known agent's performance evaluation at <paramref name="nowMs"/> (the dumps; before the first snapshot).</summary>
    internal List<Perf.PerfAgentView> PerfViews(long nowMs)
    {
        ResolveParents();
        return _engine.PerfViews(nowMs);
    }

    /// <summary>An agent's parent link (METRICS 6.7) as last resolved; null for none.</summary>
    internal string? ParentOf(string agentId)
    {
        ResolveParents();
        return _parents.GetValueOrDefault(agentId);
    }

    private TrackedFile NewTrackedFile(SourceRoot root, string path)
    {
        return new TrackedFile(root, path, _deduper, CodexQuota);
    }

    /// <summary>Re-resolves parent links over the engine's agents after any of them changed (METRICS 6.7).</summary>
    private void ResolveParents()
    {
        if (!_linksChanged)
        {
            return;
        }

        _linksChanged = false;
        var resolved = ParentLinks.Resolve(_links.Values, PathComparer);
        foreach (var id in _links.Keys)
        {
            var parent = resolved.GetValueOrDefault(id);
            if (!string.Equals(parent, _parents.GetValueOrDefault(id), StringComparison.Ordinal))
            {
                _engine.SetParent(id, parent);
            }
        }

        _parents.Clear();
        foreach (var (id, parent) in resolved)
        {
            _parents[id] = parent;
        }
    }

    private void HandleReadFailure(TrackedFile tracked, Exception error)
    {
        if (error is FileNotFoundException or DirectoryNotFoundException)
        {
            Remove(tracked);
        }
        else
        {
            tracked.Unreadable = true;
        }
    }

    /// <summary>The file no longer exists: its agent leaves the list, its responses stay in every total (METRICS 6.7).</summary>
    private void Remove(TrackedFile tracked)
    {
        if (_files.Remove(tracked.Path))
        {
            if (tracked.Tailer is AntigravityTailer database)
            {
                _connections.Forget(database);
                database.Dispose();
            }

            _removedMalformedLines += tracked.Parser.MalformedLines;
            _removedOversizedLines += tracked.Tailer.OversizedLines;
            _engine.RemoveAgent(tracked.Parser.AgentId);
            _linksChanged |= _links.Remove(tracked.Parser.AgentId);
        }
    }

    /// <summary>Size and time as the tracker compares them; Antigravity combines the database and its <c>-wal</c>.</summary>
    private static (long Length, DateTime WriteUtc)? Stamp(TrackedFile tracked)
    {
        if (tracked.Tailer is AntigravityTailer)
        {
            return AntigravityStamp.Of(tracked.Path) is { } stamp ? (stamp.Length, stamp.LastWriteUtc) : null;
        }

        try
        {
            var info = new FileInfo(tracked.Path);
            return info.Exists ? (info.Length, tracked.Parser switch
            {
                GrokBuild.GrokParser => GrokBuild.GrokFiles.Modified(tracked.Path, info.LastWriteTimeUtc),
                Droid.DroidParser => Droid.DroidPaths.Modified(tracked.Path, info.LastWriteTimeUtc),
                _ => info.LastWriteTimeUtc,
            }) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Automatic omp roots follow the profiles on disk: a profile created while running is read from then on.</summary>
    private void AddNewOmpRoots()
    {
        if (!_ompAutomatic || !Families.IsEnabled(RootFamily.Omp, _enabled))
        {
            return;
        }

        var known = new HashSet<string>(_roots.Where(r => r.Family == RootFamily.Omp).Select(r => r.Path), PathComparer);
        var pi = _roots.Where(r => r.Family == RootFamily.Pi).Select(r => r.Path).ToList();
        foreach (var path in PiPaths.WithoutPi(SourceLocations.NormalizeAll(LiveMonitor.DefaultOmpRoots), pi))
        {
            if (known.Add(path))
            {
                _roots.Add(new SourceRoot(RootFamily.Omp, path, enabled: true));
            }
        }
    }

    /// <summary>
    /// Automatic Pi roots follow Pi's settings (METRICS 4.13): a custom session folder set while running is read from then
    /// on, and an omp root that became Pi's stops being read as omp (METRICS 4.7), also while Pi is turned off.
    /// </summary>
    private void AddNewPiRoots()
    {
        if (!_piAutomatic)
        {
            return;
        }

        var known = new HashSet<string>(_roots.Where(r => r.Family == RootFamily.Pi).Select(r => r.Path), PathComparer);
        var added = SourceLocations.NormalizeAll(AutomaticPiRoots()).Where(known.Add).ToList();
        if (added.Count == 0)
        {
            return;
        }

        var omp = _roots.Where(r => r.Family == RootFamily.Omp).Select(r => r.Path).ToList();
        if (PiPaths.WithoutPi(omp, added).Count < omp.Count)
        {
            RestartRequested = true;
            return;
        }

        var enabled = Families.IsEnabled(RootFamily.Pi, _enabled);
        foreach (var path in added)
        {
            _roots.Add(new SourceRoot(RootFamily.Pi, path, enabled));
        }
    }

    /// <summary>
    /// PI-Desktop's data was moved while running (METRICS 4.13): the folder it left is a backup, so only the one in force is read,
    /// never both. A user location stays.
    /// </summary>
    private bool LeaveMovedPiDesktopRoot()
    {
        if (_piDesktopRoot is not { } previous)
        {
            return false;
        }

        _piDesktopRoot = Locations.LocationPaths.Normalized(AutomaticPiDesktopRoot());
        return !PathComparer.Equals(previous, _piDesktopRoot) && !_locations.PiUserRoots.Contains(previous, PathComparer)
            && _roots.Find(r => r.Family == RootFamily.Pi && PathComparer.Equals(r.Path, previous)) is { } left && RemoveRoot(left);
    }

    /// <summary>A root that is no longer one of its source's: its files leave the list with it, their responses stay in every total.</summary>
    private bool RemoveRoot(SourceRoot root)
    {
        _roots.Remove(root);
        foreach (var tracked in _files.Values.Where(f => f.Root == root).ToList())
        {
            Remove(tracked);
        }

        return true;
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return path.Length > 0 && Directory.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <param name="Counted">False for a read that only takes a baseline (Factory Droid's sidecar), not counted as a file read.</param>
    private readonly record struct ReadPlan(
        TrackedFile File, DateTime LastWriteUtc, long StartOffset, StartAlignment Align, long ExpectedLength, bool Counted = true);

    private readonly record struct Prepared(ILineBatch Batch, TailReadResult Result);

    /// <param name="task">The read and the monotonic time it began.</param>
    private sealed class BackgroundRead(Task<(Prepared Prepared, long Began)> task)
    {
        public Task<(Prepared Prepared, long Began)> Task { get; } = task;

        /// <summary>The file changed again while it was being read.</summary>
        public bool Again { get; set; }
    }

    /// <summary>Responses and live tool results of one read, in the order they were read.</summary>
    private sealed class Collector : IResponseSink, ICallSink
    {
        public List<(ParsedResponse? Response, bool IsCompletion, string? AgentId, Work.WorkAction Call)> Items { get; } = [];

        public void OnResponse(ParsedResponse response, bool isCompletion) => Items.Add((response, isCompletion, null, default));

        public void OnCallResult(string agentId, SourceKind source, Work.WorkAction action) => Items.Add((null, false, agentId, action));
    }
}
