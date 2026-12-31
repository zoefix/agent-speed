using AgentSpeed.Core.Pricing;
using AgentSpeed.Core.Remote;

namespace AgentSpeed.Core.Quota.Estimate;

/// <summary>
/// Keeps the quota estimate (QUOTAS 10) up to date: it gathers the history's and the live engine's spend, Codex's token
/// count lines, the sign-in keys and every snapshot of this computer and its hosts (<c>QuotaEstimator.Inputs.cs</c>), builds
/// the estimate when asked at most every 5 s while something changed and every minute anyway (weights decay, resets pass),
/// and keeps <c>&lt;data&gt;/quota/estimate.json</c> (at most once a minute, and at quit). The surfaces read each window's
/// estimate and the reports their entries from the latest build. Ids become keys as they arrive; neither ids, keys nor the
/// install id are ever logged. Thread-safe.
/// </summary>
public sealed partial class QuotaEstimator
{
    public const long BuildIntervalMs = 5_000;
    public const long HeartbeatMs = 60_000;
    public const long WriteIntervalMs = 60_000;

    /// <summary>The next build waits this many times what the last one took, so building never uses more than a twentieth of a core.</summary>
    internal const long RestFactor = 20;

    private readonly Lock _gate = new();
    private readonly Lock _buildGate = new();
    private readonly Lock _latestGate = new();
    private readonly string _install;
    private readonly string? _storePath;
    private readonly PriceBook? _pricing;
    private readonly Func<long> _clock;
    private readonly Func<long> _stopwatch;
    private EstimateEvaluation? _latest;
    private EstimateEvaluation? _localCodex;

    /// <summary>
    /// The windows Codex shows on each host, this computer's under the empty name: they tell whose they are (QUOTAS 10.1). Under the
    /// latest gate.
    /// </summary>
    private readonly Dictionary<string, IReadOnlyList<QuotaWindow>> _shownCodex = new(StringComparer.Ordinal);

    private IReadOnlyList<SkydiveMinute> _skydive = [];
    private SkydivePricing _skydivePricing;

    /// <summary>Replace the local minute snapshot. Never append overlapping live readings.</summary>
    public void SetSkydive(SkydiveActivity? activity, SkydivePricing pricing)
    {
        IReadOnlyList<SkydiveMinute> minutes = pricing.UsdPerThousand > 0 && activity is not null ? activity.Minutes : [];
        lock (_gate)
        {
            if (pricing != _skydivePricing || !ReferenceEquals(minutes, _skydive) && !minutes.SequenceEqual(_skydive))
            {
                _dirty = true;
            }
            _skydive = minutes;
            _skydivePricing = pricing;
        }
    }
    private long _lastBuildMs = long.MinValue;
    private long _lastBuildTookMs;
    private long _lastWriteMs = long.MinValue;
    private byte[]? _written;
    private bool _dirty = true;

    /// <param name="dataDirectory">The app's data folder (<c>quota/estimate-salt</c> with the install id, <c>quota/estimate.json</c>);
    /// null, or an install id that cannot be written, keeps everything in memory.</param>
    /// <param name="signIn">Where the sign-in files are (<see cref="QuotaSignIn.Files"/>); null reads none.</param>
    /// <param name="orca">Finds the Codex homes Orca keeps, whose sign-ins name the accounts of the rollouts in them; null looks for none.</param>
    public QuotaEstimator(string? dataDirectory, PriceBook? pricing, (string CodexAuth, string ClaudeState)? signIn = null, Func<long>? clock = null,
        Func<Locations.OrcaCodexHomes>? orca = null)
    {
        _pricing = pricing;
        _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _stopwatch = clock ?? (() => Environment.TickCount64);
        string? install = null;
        if (dataDirectory is not null)
        {
            try
            {
                install = EstimateInstallId.LoadOrCreate(Path.Combine(dataDirectory, "quota", "estimate-salt"));
                _storePath = Path.Combine(dataDirectory, "quota", "estimate.json");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                install = null;
            }
        }

        _install = install ?? EstimateInstallId.Ephemeral();
        _signIn = signIn is { } files ? new EstimateSignIn(AccountKeys.Salt, files.CodexAuth, files.ClaudeState, orca) : null;
    }

    /// <summary>The account salt as the hosts' quota config carries it (REMOTE 11.1): the same in every install.</summary>
    public RemoteSalt? Salt { get; } = RemoteSalt.Of(AccountKeys.Salt);

    /// <summary>The install id that keys the accounts without an id (tests).</summary>
    internal string InstallId => _install;

    /// <summary>Called on the building thread after a failed build, with the exception's type only.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>The latest build has an evaluation (tests).</summary>
    internal EstimateEvaluation? Latest
    {
        get
        {
            lock (_latestGate)
            {
                return _latest;
            }
        }
    }

    /// <summary>
    /// Builds now when something changed and the last build is at least 5 s old, or the last one is a minute old; writes the
    /// store when it is due. Called from the quota readers' worker.
    /// </summary>
    public bool BuildIfDue()
    {
        if (!_buildGate.TryEnter())
        {
            return false;
        }

        try
        {
            var now = _clock();
            var started = _stopwatch();
            EstimateInput input;
            IReadOnlyList<SkydiveMinute> skydive;
            SkydivePricing pricing;
            lock (_gate)
            {
                EnsureLoaded();
                var due = _lastBuildMs == long.MinValue || now - _lastBuildMs >= HeartbeatMs || (_dirty && now - _lastBuildMs >= Math.Max(BuildIntervalMs, RestFactor * _lastBuildTookMs));
                if (!due)
                {
                    return false;
                }

                Prune(now);
                input = Inputs(now);
                skydive = _skydive;
                pricing = _skydivePricing;
                _dirty = false;
            }

            var model = EstimateModel.Build(input, AccountKeys.Salt, _install, _pricing?.CurrentVersion ?? PriceBook.Bundled.Version);
            var evaluation = EstimateEvaluation.Of(model, now);
            EstimateEvaluation? local = null;
            if (skydive.Count > 0 && model.CodexAccountOf(null, ShownCodex(), now) is { } account)
            {
                // Avoid attributing usage across an observed account switch.
                var keys = model.Timeline(SourceKind.Codex);
                var matched = skydive.Where(m => KeyTimeline.InForce(keys, m.StartMs) is not { } key || key.Key == account).ToArray();
                if (matched.Length > 0)
                {
                    local = EstimateEvaluation.EvaluateWith(model, now, model.Ledger.WithSkydive(account, matched, pricing));
                }
            }
            lock (_latestGate)
            {
                _latest = evaluation;
                _localCodex = local;
            }

            _lastBuildMs = now;
            _lastBuildTookMs = _stopwatch() - started;
            Write(evaluation, now, force: false);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log?.Invoke("Quota estimate: a build failed (" + e.GetType().Name + ").");
            _lastBuildMs = _clock();
            return false;
        }
        finally
        {
            _buildGate.Exit();
        }
    }

    /// <summary>Builds once more when anything changed and writes the store (quit).</summary>
    public void Flush()
    {
        lock (_buildGate)
        {
            _lastBuildMs = long.MinValue;
        }

        BuildIfDue();
        if (Latest is { } latest)
        {
            lock (_buildGate)
            {
                Write(latest, _clock(), force: true);
            }
        }
    }

    private IReadOnlyList<QuotaWindow>? ShownCodex()
    {
        lock (_latestGate)
        {
            return _shownCodex.GetValueOrDefault(string.Empty);
        }
    }

    private void ShowCodex(string? host, IReadOnlyList<QuotaWindow> windows)
    {
        lock (_latestGate)
        {
            _shownCodex[host ?? string.Empty] = windows;
        }
    }

    /// <summary>
    /// What a window of this computer's source (<paramref name="host"/> null) or of a host's shows (QUOTAS 10.7, 10.8): the
    /// newest instance of the account the source spends on now; null without one.
    /// </summary>
    public QuotaWindowEstimate? Display(SourceKind source, string? host, string windowId, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(windowId);
        lock (_latestGate)
        {
            var local = host is null && source == SourceKind.Codex && EstimateNames.MinutesOf(windowId) == QuotaWindow.WeekMinutes
                ? _localCodex : null;
            if ((local ?? _latest) is not { } latest)
            {
                return null;
            }

            var account = source == SourceKind.Codex ? latest.Model.CodexAccountOf(host, _shownCodex.GetValueOrDefault(host ?? string.Empty), nowMs)
                : host is null ? latest.Model.AccountOf(source, nowMs) : latest.Model.HostAccountOf(host, source, nowMs);
            if (account is null || latest.EntryFor(account, windowId, nowMs) is not { } entry)
            {
                return null;
            }

            var result = QuotaWindowEstimate.From(entry);
            if (local is not null && _latest?.EntryFor(account, windowId, nowMs) is { } baseline)
            {
                result = result with { SkydiveMicroUsd = Math.Max(0, entry.UsedMicroUsd - baseline.UsedMicroUsd) };
            }
            return result;
        }
    }

    /// <summary>
    /// The report entries at <paramref name="nowMs"/> (REPORTING-EXTENSIONS 11.2) of the sources <paramref name="include"/>
    /// keeps, each account tagged for the service of api origin <paramref name="origin"/>.
    /// </summary>
    public IReadOnlyList<QuotaReportEntry> Entries(long nowMs, string origin, Func<SourceKind, bool> include)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(include);
        lock (_latestGate)
        {
            return _latest?.Entries(nowMs, origin, include) ?? [];
        }
    }

    /// <summary>The store when a minute passed since the last write (or <paramref name="force"/>) and it changed; under the build gate.</summary>
    private void Write(EstimateEvaluation evaluation, long now, bool force)
    {
        if (_storePath is null || (!force && _lastWriteMs != long.MinValue && now - _lastWriteMs < WriteIntervalMs))
        {
            return;
        }

        byte[] data;
        lock (_latestGate)
        {
            data = EstimateStore.Serialize(evaluation.Store());
        }

        if (_written is not null && data.AsSpan().SequenceEqual(_written))
        {
            return;
        }

        try
        {
            Core.Network.AtomicFile.Write(_storePath, data);
            _written = data;
            _lastWriteMs = now;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next build.
        }
    }
}
