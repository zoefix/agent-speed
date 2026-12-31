using System.Diagnostics;
using AgentSpeed.Core.Antigravity;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Omp;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Core.WorkBuddy;

namespace AgentSpeed.Core;

/// <summary>Reads local agent transcripts on background threads and publishes snapshots to a <see cref="SpeedHub"/>.</summary>
public sealed class LiveMonitor : IDisposable
{
    private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ChangePublishMinInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan SeedPublishInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TimeZoneRefreshInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ErrorBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxSessionBackoff = TimeSpan.FromMinutes(1);
    private const int MaxPendingPaths = 10_000;

    private readonly SpeedHub _hub;
    private readonly object _gate = new();
    private readonly object _pendingGate = new();
    private readonly AutoResetEvent _wake = new(false);
    private HashSet<string> _pendingPaths = new(StringComparer.Ordinal);
    private long _pendingSince;
    private bool _rescanRequested;
    private MonitorConfiguration _configuration;
    private SubsetKey[] _subsets = [];
    private int _subsetsChanged;
    private IReadOnlyList<Perf.PerfRecord>? _perfRecords;
    private int _perfRecordsChanged;

    /// <summary>The local date the current baselines end before; owned by the monitor thread.</summary>
    private string? _baselineDay;
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private CancellationTokenSource? _session;
    private bool _disposed;

    /// <summary>The remote hosts' received state, kept across sessions (REMOTE 7 <i>Monitor restart</i>).</summary>
    private readonly Remote.RemoteFeed _remoteFeed = new();
    private readonly RemoteChanges _remoteChanges;
    private bool _remoteWatch;

    /// <param name="pricing">Prices every response (METRICS 9); null leaves costs unknown.</param>
    public LiveMonitor(SpeedHub hub, MonitorConfiguration? configuration = null, PriceBook? pricing = null)
    {
        ArgumentNullException.ThrowIfNull(hub);
        _hub = hub;
        _configuration = configuration ?? MonitorConfiguration.Default;
        Pricing = pricing;
        _remoteChanges = new RemoteChanges(SignalWake);
    }

    /// <summary>The remote hosts' live side, fed by <see cref="Remote.RemoteCoordinator"/>.</summary>
    internal Remote.RemoteFeed RemoteFeed => _remoteFeed;

    /// <summary>Follows the enabled sources (REMOTE 7 <i>Sources</i>) and the report watch (METRICS 11.10); set by the coordinator.</summary>
    internal Action? RemoteSettingsChanged { get; set; }

    /// <summary>Live reporting's statistics watch is on: the hosts' relays send their tool calls (REMOTE 5.3 <c>watch</c>).</summary>
    internal bool ReportWatchOn => _hub.PerfWatch.On;

    public PriceBook? Pricing { get; }

    /// <summary>The Codex limits seen in this computer's rollouts (QUOTAS 3), kept across monitor restarts.</summary>
    public Quota.CodexQuotaCollector CodexQuota { get; } = new();

    /// <summary>The quota estimate (QUOTAS 10): every response the engine holds and every Codex token count line; set before <c>Start</c>.</summary>
    public Quota.Estimate.QuotaEstimator? Estimator
    {
        get => _estimator;
        set
        {
            _estimator = value;
            CodexQuota.LineRead = value is null ? null : value.CodexLine;
            CodexQuota.HomesChanged = value is null ? null : value.CodexHomesChanged;
        }
    }

    private Quota.Estimate.QuotaEstimator? _estimator;

    /// <summary>Runs on the pool thread before each background whole-file read (tests make reads slow with it).</summary>
    internal Action<string>? BeforeBackgroundRead { get; set; }

    public MonitorConfiguration Configuration
    {
        get
        {
            lock (_gate)
            {
                return _configuration;
            }
        }
    }

    public static string DefaultCodexRoot
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("CODEX_HOME");
            return string.IsNullOrEmpty(home)
                ? Path.Combine(UserHome, ".codex", "sessions")
                : Path.Combine(home, "sessions");
        }
    }

    public static string DefaultClaudeRoot
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return string.IsNullOrEmpty(dir)
                ? Path.Combine(UserHome, ".claude", "projects")
                : Path.Combine(dir, "projects");
        }
    }

    public static string DefaultDshRoot
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("DSH_HOME");
            return string.IsNullOrEmpty(home)
                ? Path.Combine(UserHome, ".dsh", "sessions")
                : Path.Combine(home, "sessions");
        }
    }

    /// <summary><c>%XDG_DATA_HOME%\opencode</c>, else <c>~/.local/share/opencode</c> (the folder that contains opencode.db).</summary>
    public static string DefaultOpenCodeRoot
    {
        get
        {
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            return string.IsNullOrEmpty(data)
                ? Path.Combine(UserHome, ".local", "share", "opencode")
                : Path.Combine(data, "opencode");
        }
    }

    /// <summary><c>&lt;home&gt;/.gemini/tmp</c>, where home is <c>%GEMINI_CLI_HOME%</c>, else the user profile.</summary>
    public static string DefaultGeminiRoot => Path.Combine(GeminiHome, ".gemini", "tmp");

    /// <summary>Every default Gemini CLI root; on macOS also the seatbelt sandbox root (METRICS 2).</summary>
    internal static IReadOnlyList<string> DefaultGeminiRoots => OperatingSystem.IsMacOS()
        ? [DefaultGeminiRoot, Path.Combine(GeminiHome, ".cache", ".gemini", "tmp")]
        : [DefaultGeminiRoot];

    /// <summary>
    /// The default omp <c>sessions</c> folder (<c>%PI_CODING_AGENT_DIR%\sessions</c>, else <c>~/.omp/agent/sessions</c>);
    /// unless a folder is chosen, every named profile's root is read as well (METRICS 2, 4.7).
    /// </summary>
    public static string DefaultOmpRoot => OmpPaths.DefaultRoot();

    /// <summary>The default omp root followed by one root per named profile.</summary>
    internal static IReadOnlyList<string> DefaultOmpRoots => OmpPaths.AutomaticRoots();

    /// <summary>
    /// Pi's default sessions folder (<c>%PI_CODING_AGENT_DIR%\sessions</c>, else <c>~/.pi/agent/sessions</c>); unless a
    /// folder is chosen, the custom session folder of Pi's own settings and PI-Desktop's are read as well (METRICS 2, 4.13).
    /// </summary>
    public static string DefaultPiRoot => Pi.PiPaths.DefaultRoot();

    /// <summary>
    /// PI-Desktop's sessions folder: in <c>%PI_DESKTOP_DATA_DIR%</c>, else in the folder the user moved its data to, else
    /// <c>~/.pi-desktop/sessions</c> (METRICS 2, 4.13).
    /// </summary>
    public static string DefaultPiDesktopRoot => Pi.PiDesktopPaths.AutomaticRoot();

    /// <summary>Pi's default root, its custom session folders, then PI-Desktop's sessions folder.</summary>
    internal static IReadOnlyList<string> DefaultPiRoots => [.. Pi.PiPaths.AutomaticRoots(), DefaultPiDesktopRoot];

    /// <summary>
    /// OpenClaw's default state folder (<c>%OPENCLAW_STATE_DIR%</c>, else <c>~/.openclaw</c> under <c>%OPENCLAW_HOME%</c> or the
    /// home folder); unless a folder or database is chosen, every named-profile folder is read as well (METRICS 2, 4.14).
    /// </summary>
    public static string DefaultOpenClawRoot => OpenClaw.OpenClawPaths.DefaultStateFolder();

    /// <summary>
    /// Hermes Agent's home (<c>%HERMES_HOME%</c>, resolved to the root of a profile home; else <c>%LOCALAPPDATA%\hermes</c>,
    /// macOS <c>~/.hermes</c>); its <c>logs</c> folder and every profile's are read (METRICS 2, 4.15).
    /// </summary>
    public static string DefaultHermesRoot => Hermes.HermesPaths.AutomaticHome();

    /// <summary>
    /// Factory Droid's sessions folder, <c>%USERPROFILE%\.factory\sessions</c> (macOS <c>~/.factory/sessions</c>); no environment
    /// variable moves it (METRICS 2, 4.16).
    /// </summary>
    public static string DefaultDroidRoot => Droid.DroidPaths.DefaultRoot(UserHome);

    /// <summary>The Factory Droid sessions folder a setting stands for: its <c>sessions</c> folder or the folder itself; null: the default.</summary>
    public static string DroidRoot(string? setting) => SourceLocations.DroidRootOf(setting);

    /// <summary>
    /// The Devin CLI's database: <c>%CHISEL_SESSION_DB%</c>, else <c>%APPDATA%\devin\cli\sessions.db</c> (macOS and Linux: the XDG
    /// data folder, else <c>~/.local/share/devin/cli/sessions.db</c>), METRICS 2, 4.17.
    /// </summary>
    public static string DefaultDevinDatabase => Devin.DevinPaths.AutomaticDatabase();

    /// <summary>The folder the automatic Devin entry names in Settings: the CLI folder that holds the database (DESIGN 5).</summary>
    public static string DefaultDevinRoot => Devin.DevinRoot.Database(DefaultDevinDatabase).DisplayFolder;

    /// <summary>
    /// Qoder IDE's chat databases, one per edition: <c>%APPDATA%\Qoder\SharedClientCache\cache\db\local.db</c> and the same below
    /// <c>%APPDATA%\QoderCN</c> (macOS <c>~/Library/Application Support</c>, Linux the XDG config folder), METRICS 2, 4.18.
    /// </summary>
    public static IReadOnlyList<string> DefaultQoderDatabases => Qoder.QoderPaths.AutomaticDatabases();

    /// <summary>The IDE data folders the automatic Qoder IDE entry names in Settings, international edition first (DESIGN 5).</summary>
    public static IReadOnlyList<string> DefaultQoderRoots => Qoder.QoderPaths.AutomaticDataFolders();

    /// <summary>
    /// Qoder CLI's roots: <c>%QODER_CONFIG_DIR%\projects</c>, else <c>~\.qoder\projects</c>, then <c>%QODERCN_CONFIG_DIR%\projects</c>,
    /// else <c>~\.qoder-cn\projects</c> (METRICS 2, 4.19).
    /// </summary>
    public static IReadOnlyList<string> DefaultQoderCliRoots => Qoder.QoderCliPaths.AutomaticRoots();

    /// <summary>
    /// CodeBuddy Code's root: <c>%CODEBUDDY_CONFIG_DIR%\projects</c> when the variable is not blank, else <c>~\.codebuddy\projects</c>
    /// (METRICS 2, 4.20).
    /// </summary>
    public static string DefaultCodeBuddyCodeRoot => WorkBuddy.CodeBuddyCodePaths.AutomaticRoot();

    /// <summary>
    /// OpenBitFun's ledger: <c>%OPENBITFUN_USER_ROOT%\data\token_usage\records</c> when the variable is not blank, else below
    /// <c>%APPDATA%\openbitfun</c> (macOS <c>~/Library/Application Support</c>, Linux the XDG config folder), METRICS 2, 4.21.
    /// </summary>
    public static string DefaultOpenBitFunLedger => OpenBitFun.OpenBitFunPaths.Automatic().Ledger;

    /// <summary>OpenBitFun's home: <c>%OPENBITFUN_HOME%</c> when not blank, else <c>~\.openbitfun</c> (METRICS 2, 4.21).</summary>
    public static string DefaultOpenBitFunHome => OpenBitFun.OpenBitFunPaths.Automatic().Home;

    /// <summary>The folders the automatic OpenBitFun entry names in Settings: the user data folder and the home (DESIGN 5).</summary>
    public static IReadOnlyList<string> DefaultOpenBitFunRoots =>
        [OpenBitFun.OpenBitFunPaths.UserFolderOf(DefaultOpenBitFunLedger), DefaultOpenBitFunHome];

    /// <summary>
    /// Command Code's root: <c>%HOME%\.commandcode\projects</c> when <c>HOME</c> is not blank, else <c>~\.commandcode\projects</c>
    /// (METRICS 2, 4.22).
    /// </summary>
    public static string DefaultCommandCodeRoot => CommandCode.CommandCodePaths.AutomaticRoot();

    /// <summary>Qianwen Go desktop keeps one projects tree per account in this folder (METRICS 4.23).</summary>
    public static string DefaultQianwenGoRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qianwen", "User Data", "qwen-agent");

    /// <summary>
    /// MiniMax Code's data folders: <c>%MINIMAX_DATA_DIR%</c>, else <c>%MAVIS_DATA_DIR%</c>, else <c>~\.minimax</c>, then every profile
    /// folder <c>~\.minimax-&lt;profile&gt;</c> (METRICS 2, 4.24).
    /// </summary>
    public static IReadOnlyList<string> DefaultMinimaxCodeFolders => MinimaxCode.MinimaxCodePaths.AutomaticFolders();

    /// <summary>Alma's data folder: <c>%ALMA_DATA_DIR%</c>, else <c>%APPDATA%\alma</c> (METRICS 2, 4.25).</summary>
    public static IReadOnlyList<string> DefaultAlmaFolders => Alma.AlmaPaths.AutomaticFolders();

    /// <summary>Every automatic OpenClaw state folder: the override alone, else <c>.openclaw</c> and its profiles.</summary>
    public static IReadOnlyList<string> DefaultOpenClawRoots => OpenClaw.OpenClawPaths.AutomaticStateFolders();

    /// <summary>Native Antigravity stores, then T3 Code's (METRICS 2, 4.8).</summary>
    public static IReadOnlyList<string> DefaultAntigravityStores => AntigravityPaths.DefaultStores(AgyFolder, T3CodeHome);

    /// <summary>The Antigravity folders read for a setting (null: the default stores); a <c>*-backup</c> store is never read.</summary>
    public static IReadOnlyList<string> AntigravityStores(string? setting) => AntigravityPaths.Stores(AgyFolder, setting, T3CodeHome);

    /// <summary>
    /// The automatic Antigravity entry: the stores, then Orca's session folders, <c>%APPDATA%\orca\agy-sessions</c> and
    /// <c>~\.gemini\sessions</c>, each one root whether or not it exists (METRICS 2, 4.8).
    /// </summary>
    internal static IReadOnlyList<AntigravityRoot> AutomaticAntigravityRoots => AntigravityPaths.AutomaticRoots(AgyFolder, T3CodeHome,
        AntigravityPaths.OrcaSessionFolders(Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), UserHome));

    /// <summary>agy's own config file, the configured value of Orca's chats, which run without a <c>--gemini-dir</c> (METRICS 4.8).</summary>
    internal static string OrcaConfig => ConfiguredValues.AntigravityConfigIn(AgyFolder);

    /// <summary><c>~/.gemini</c>, agy's own folder (METRICS 4.8).</summary>
    private static string AgyFolder => Path.Combine(UserHome, ".gemini");

    private static string? T3CodeHome => AntigravityPaths.T3CodeHome(Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), UserHome);

    /// <summary>The WorkBuddy (China edition) data folder, <c>~/.workbuddy</c>; transcripts are in its <c>projects</c> folder (METRICS 4.9).</summary>
    public static string DefaultWorkBuddyFolder => WorkBuddyPaths.DefaultDataFolder(SourceKind.WorkBuddy, UserHome);

    /// <summary>The WorkBuddy AI (international edition) data folder, <c>~/.workbuddy-ai</c> (METRICS 4.9).</summary>
    public static string DefaultWorkBuddyAiFolder => WorkBuddyPaths.DefaultDataFolder(SourceKind.WorkBuddyAi, UserHome);

    /// <summary>
    /// The data folder a WorkBuddy row names (DESIGN 5): the default one, else the chosen folder, or the parent of a chosen
    /// <c>projects</c> folder.
    /// </summary>
    public static string WorkBuddyDataFolder(SourceKind source, string? setting) =>
        string.IsNullOrWhiteSpace(setting)
            ? WorkBuddyPaths.DefaultDataFolder(source, UserHome)
            : WorkBuddyPaths.DataFolderOf(setting);

    public static string DefaultZCodeRoot
    {
        get
        {
            var baseDir = Environment.GetEnvironmentVariable("ZCODE_DATA_BASE_DIR");
            return Path.Combine(string.IsNullOrWhiteSpace(baseDir) ? UserHome : baseDir, ".zcode", "cli", "db");
        }
    }

    public static string DefaultKimiRoot => Path.Combine(
        Environment.GetEnvironmentVariable("KIMI_CODE_HOME") is { Length: > 0 } home ? home : Path.Combine(UserHome, ".kimi-code"), "sessions");

    public static string DefaultGrokBuildRoot => Path.Combine(
        Environment.GetEnvironmentVariable("GROK_HOME") is { Length: > 0 } home ? home : Path.Combine(UserHome, ".grok"), "sessions");

    private static string GeminiHome
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("GEMINI_CLI_HOME");
            return string.IsNullOrEmpty(home) ? UserHome : home;
        }
    }

    private static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                return;
            }

            var stop = new CancellationTokenSource();
            _stop = stop;
            _thread = new Thread(() => Run(stop.Token))
            {
                IsBackground = true,
                Name = "Agent Speed monitor",
                Priority = ThreadPriority.BelowNormal,
            };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        CancellationTokenSource? stop;
        lock (_gate)
        {
            thread = _thread;
            stop = _stop;
            _thread = null;
            _stop = null;
        }

        if (thread is null || stop is null)
        {
            return;
        }

        stop.Cancel();
        SignalWake();
        if (thread != Thread.CurrentThread && thread.Join(TimeSpan.FromSeconds(5)))
        {
            stop.Dispose();
        }

        lock (_pendingGate)
        {
            _pendingPaths = new HashSet<string>(StringComparer.Ordinal);
            _pendingSince = 0;
            _rescanRequested = false;
        }
    }

    /// <summary>Source sets of every host whose measured peak today every snapshot reports in <see cref="SpeedSnapshot.SubsetPeaks"/>.</summary>
    public IReadOnlyCollection<SourceSet> Subsets => [.. Volatile.Read(ref _subsets).Where(k => !k.HasHosts).Select(k => k.Sources)];

    /// <summary>Every requested subset, with or without hosts.</summary>
    public IReadOnlyCollection<SubsetKey> SubsetKeys => Volatile.Read(ref _subsets).AsReadOnly();

    /// <summary>
    /// Requests <see cref="SpeedSnapshot.SubsetPeaks"/> for these sets (one per floating orb that tracks a subset,
    /// METRICS 6.8). Callable from any thread, also before <see cref="Start"/>; kept across configuration changes. A
    /// running monitor publishes a fresh snapshot promptly when the sets change.
    /// </summary>
    public void SetSubsets(IReadOnlyCollection<SourceSet> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        SetSubsets(sets.Select(set => new SubsetKey(set)).ToArray());
    }

    /// <summary>
    /// Requests the measured peaks of these subsets (one per orb or board): every host's in
    /// <see cref="SpeedSnapshot.SubsetPeaks"/>, those with hosts in <see cref="SpeedSnapshot.HostSubsetPeaks"/> (DESIGN 13).
    /// </summary>
    public void SetSubsets(IReadOnlyCollection<SubsetKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var next = keys.Distinct().ToArray();
        lock (_gate)
        {
            var current = _subsets;
            if (current.Length == next.Length && current.All(next.Contains))
            {
                return;
            }

            Volatile.Write(ref _subsets, next);
        }

        Interlocked.Exchange(ref _subsetsChanged, 1);
        SignalWake();
    }

    /// <summary>
    /// The stored performance records the score card's baselines come from (METRICS 6.11 <i>Baseline</i>): callable from
    /// any thread (the history service calls it after each analysis); kept across configuration changes.
    /// </summary>
    public void SetPerfRecords(IReadOnlyList<Perf.PerfRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        Volatile.Write(ref _perfRecords, records);
        Interlocked.Exchange(ref _perfRecordsChanged, 1);
        SignalWake();
    }

    /// <summary>
    /// Applies new settings; the monitor re-reads its sources in the background when what it reads changed. Location lists that
    /// name the same folders as before (METRICS 2.1) are taken without reading again.
    /// </summary>
    public void Update(MonitorConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var previous = Configuration;
        var readsSame = !configuration.Equals(previous) && configuration.EnabledSources.SetEquals(previous.EnabledSources)
            && string.Equals(SourceLocations.Resolve(configuration).Signature(), SourceLocations.Resolve(previous).Signature(), StringComparison.Ordinal);
        var sourcesChanged = false;
        lock (_gate)
        {
            if (configuration.Equals(_configuration))
            {
                return;
            }

            sourcesChanged = !configuration.EnabledSources.SetEquals(_configuration.EnabledSources);
            var restart = !readsSame || !ReferenceEquals(previous, _configuration);
            _configuration = configuration;
            try
            {
                if (restart)
                {
                    _session?.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (sourcesChanged)
        {
            RemoteSettingsChanged?.Invoke();
        }

        SignalWake();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Stop();
        _wake.Dispose();
    }

    private void Run(CancellationToken stopToken)
    {
        var backoff = ErrorBackoff;
        while (!stopToken.IsCancellationRequested)
        {
            MonitorConfiguration configuration;
            using var session = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
            lock (_gate)
            {
                configuration = _configuration;
                _session = session;
            }

            try
            {
                RunSession(configuration, session.Token);
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested)
            {
                backoff = ErrorBackoff;
            }
            catch (Exception)
            {
                WaitFor(backoff, stopToken);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxSessionBackoff.Ticks));
            }
            finally
            {
                lock (_gate)
                {
                    _session = null;
                }
            }
        }
    }

    private void RunSession(MonitorConfiguration configuration, CancellationToken token)
    {
        var zone = TimeZoneInfo.Local;
        using var core = new MonitorCore(
            configuration, SourceLocations.Resolve(configuration), LocalDay.StartMs(NowMs(), zone), pricing: Pricing, zone: zone)
        {
            CodexQuota = CodexQuota,
            Spent = _estimator is { } estimator ? estimator.Spent : null,
        };
        core.ReadWholeFilesInBackground = true;
        core.BackgroundReadCompleted = SignalWake;
        core.BeforeBackgroundRead = BeforeBackgroundRead;
        _baselineDay = null;
        ApplyPerfRecords(core, NowMs(), zone, force: true);

        var watchers = new Dictionary<SourceRoot, RootWatcher>();
        try
        {
            ResetPending();
            EnsureWatchers(core, watchers);
            if (!core.AnyEnabledRootAvailable)
            {
                // The hosts' received state joins as seeded (REMOTE 7 Monitor restart).
                core.ApplyRemote(_remoteFeed.Attach(_remoteChanges));
                Publish(core, StateOf(core), zone, observeLive: false);
            }
            else
            {
                var lastSeedPublish = 0L;
                PublishSafely(core.BuildStartingSnapshot(NowMs(), LocalDay.StartMs(NowMs(), zone), 0));
                core.Seed(NowMs(), LocalDay.StartMs(NowMs(), zone), token, progress =>
                {
                    if (Stopwatch.GetElapsedTime(lastSeedPublish) >= SeedPublishInterval)
                    {
                        lastSeedPublish = Stopwatch.GetTimestamp();
                        PublishSafely(core.BuildStartingSnapshot(NowMs(), LocalDay.StartMs(NowMs(), zone), progress));
                    }
                });
                // Seeding decodes hundreds of megabytes; return the freed memory instead of keeping it committed.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

                // The hosts' received state joins as seeded, before the peak is established (REMOTE 7 Monitor restart).
                core.ApplyRemote(_remoteFeed.Attach(_remoteChanges));
                Publish(core, StateOf(core), zone, observeLive: true);
            }

            Loop(core, watchers, zone, token);
        }
        finally
        {
            _remoteFeed.Detach(_remoteChanges);
            _remoteChanges.Clear();
            foreach (var watcher in watchers.Values)
            {
                watcher.Dispose();
            }
        }
    }

    private void Loop(MonitorCore core, Dictionary<SourceRoot, RootWatcher> watchers, TimeZoneInfo zone, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        var nextPublish = PublishInterval;
        var nextPoll = PollInterval;
        var nextDiscovery = DiscoveryInterval;
        var nextZoneRefresh = TimeZoneRefreshInterval;
        var lastPublish = TimeSpan.Zero;
        var dirty = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var elapsed = Stopwatch.GetElapsedTime(start);
            var due = Min(dirty ? lastPublish + ChangePublishMinInterval : nextPublish, nextPoll, nextDiscovery);
            var pendingDue = PendingDeadline(start);
            if (pendingDue is { } pending && pending < due)
            {
                due = pending;
            }

            var wait = due - elapsed;
            if (wait > TimeSpan.Zero)
            {
                WaitHandle.WaitAny([_wake, token.WaitHandle], wait);
                token.ThrowIfCancellationRequested();
            }

            elapsed = Stopwatch.GetElapsedTime(start);
            var now = NowMs();
            core.PerfWatch = _hub.PerfWatch;
            if (core.PerfWatch.On != _remoteWatch)
            {
                _remoteWatch = core.PerfWatch.On;
                RemoteSettingsChanged?.Invoke();
            }

            if (elapsed >= nextZoneRefresh)
            {
                TimeZoneInfo.ClearCachedData();
                zone = TimeZoneInfo.Local;
                core.HermesZone = zone;
                nextZoneRefresh = elapsed + TimeZoneRefreshInterval;
            }

            var today = LocalDay.StartMs(now, zone);
            var changed = false;
            try
            {
                if (TakeRescanRequest() || elapsed >= nextDiscovery)
                {
                    changed |= core.Rediscover(now, today, token);
                    if (core.RestartRequested)
                    {
                        return;
                    }

                    EnsureWatchers(core, watchers);
                    nextDiscovery = elapsed + DiscoveryInterval;
                }

                changed |= core.ApplyCompletedReads();
                changed |= core.ApplyRemote(_remoteChanges.Take());
                if (TakePendingPaths(start, elapsed) is { } paths)
                {
                    changed |= core.ProcessPaths(paths, now, today);
                }

                if (elapsed >= nextPoll)
                {
                    changed |= core.PollRecent(now);
                    nextPoll = elapsed + PollInterval;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                WaitFor(ErrorBackoff, token);
            }

            elapsed = Stopwatch.GetElapsedTime(start);
            dirty |= changed | (Interlocked.Exchange(ref _subsetsChanged, 0) != 0) | ApplyPerfRecords(core, now, zone, force: false);
            if (elapsed >= nextPublish || (dirty && elapsed - lastPublish >= ChangePublishMinInterval))
            {
                Publish(core, StateOf(core), zone, observeLive: true);
                lastPublish = elapsed;
                nextPublish = elapsed + PublishInterval;
                dirty = false;
            }
        }
    }

    /// <summary>The baselines over the stored records, rebuilt when they change and when the local day does (METRICS 6.11).</summary>
    private bool ApplyPerfRecords(MonitorCore core, long nowMs, TimeZoneInfo zone, bool force)
    {
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(nowMs), zone)
            .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var changed = Interlocked.Exchange(ref _perfRecordsChanged, 0) != 0;
        if (!force && !changed && today == _baselineDay)
        {
            return false;
        }

        _baselineDay = today;
        core.PerfBaselines = Volatile.Read(ref _perfRecords) is { } records ? new Perf.PerfHistory(records, today) : null;
        return true;
    }

    private void Publish(MonitorCore core, MonitorState state, TimeZoneInfo zone, bool observeLive)
    {
        var now = NowMs();
        SpeedSnapshot snapshot;
        IReadOnlyList<SpeedEvent> events;
        try
        {
            (snapshot, events) = core.BuildSnapshot(now, LocalDay.StartMs(now, zone), state, observeLive, Volatile.Read(ref _subsets));
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            return;
        }

        PublishSafely(snapshot, events.Count > 0 ? events : null);
    }

    private void PublishSafely(SpeedSnapshot snapshot, IReadOnlyList<SpeedEvent>? events = null)
    {
        try
        {
            _hub.PublishLive(snapshot, events);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
    }

    private static MonitorState StateOf(MonitorCore core) =>
        core.AnyEnabledRootAvailable || core.HasRemoteHosts ? MonitorState.Running : MonitorState.NoSources;

    private void EnsureWatchers(MonitorCore core, Dictionary<SourceRoot, RootWatcher> watchers)
    {
        var roots = core.WatchRoots.ToArray();
        var current = roots.ToHashSet();
        foreach (var old in watchers.Keys.Where(root => !current.Contains(root)).ToList())
        {
            watchers.Remove(old, out var watcher);
            watcher?.Dispose();
        }

        foreach (var root in roots)
        {
            var wanted = root.Enabled && root.Available;
            if (wanted && !watchers.ContainsKey(root))
            {
                if (RootWatcher.TryCreate(root.Path, root.Naming, OnWatcherPath, OnWatcherOverflow) is { } watcher)
                {
                    watchers[root] = watcher;
                }
            }
            else if (!wanted && watchers.Remove(root, out var stale))
            {
                stale.Dispose();
            }
        }
    }

    private void OnWatcherPath(string path)
    {
        var signal = false;
        lock (_pendingGate)
        {
            if (_pendingPaths.Count < MaxPendingPaths)
            {
                _pendingPaths.Add(path);
            }
            else
            {
                _rescanRequested = true;
            }

            if (_pendingSince == 0)
            {
                _pendingSince = Stopwatch.GetTimestamp();
                signal = true;
            }
        }

        if (signal)
        {
            SignalWake();
        }
    }

    private void OnWatcherOverflow()
    {
        lock (_pendingGate)
        {
            _rescanRequested = true;
        }

        SignalWake();
    }

    private TimeSpan? PendingDeadline(long start)
    {
        lock (_pendingGate)
        {
            if (_pendingSince == 0)
            {
                return _rescanRequested ? TimeSpan.Zero : null;
            }

            return Stopwatch.GetElapsedTime(start, _pendingSince) + Debounce;
        }
    }

    private HashSet<string>? TakePendingPaths(long start, TimeSpan elapsed)
    {
        lock (_pendingGate)
        {
            if (_pendingSince == 0 || Stopwatch.GetElapsedTime(start, _pendingSince) + Debounce > elapsed)
            {
                return null;
            }

            var paths = _pendingPaths;
            _pendingPaths = new HashSet<string>(StringComparer.Ordinal);
            _pendingSince = 0;
            return paths;
        }
    }

    private bool TakeRescanRequest()
    {
        lock (_pendingGate)
        {
            var requested = _rescanRequested;
            _rescanRequested = false;
            return requested;
        }
    }

    private void ResetPending()
    {
        lock (_pendingGate)
        {
            _pendingPaths = new HashSet<string>(StringComparer.Ordinal);
            _pendingSince = 0;
            _rescanRequested = false;
        }
    }

    private void SignalWake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void WaitFor(TimeSpan delay, CancellationToken token) => token.WaitHandle.WaitOne(delay);

    private static TimeSpan Min(TimeSpan a, TimeSpan b, TimeSpan c) => a < b ? (a < c ? a : c) : (b < c ? b : c);

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>The remote feed's changes waiting for the monitor thread, in order.</summary>
    private sealed class RemoteChanges(Action wake) : Remote.IRemoteFeedSink
    {
        private readonly Lock _lock = new();
        private List<Remote.RemoteFeedChange> _pending = [];

        public void RemoteFeed(IReadOnlyList<Remote.RemoteFeedChange> changes)
        {
            lock (_lock)
            {
                _pending.AddRange(changes);
            }

            wake();
        }

        public IReadOnlyList<Remote.RemoteFeedChange> Take()
        {
            lock (_lock)
            {
                if (_pending.Count == 0)
                {
                    return [];
                }

                var taken = _pending;
                _pending = [];
                return taken;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _pending = [];
            }
        }
    }
}
