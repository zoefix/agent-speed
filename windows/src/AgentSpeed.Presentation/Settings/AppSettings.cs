using System.Collections.Immutable;
using AgentSpeed.Core;
using AgentSpeed.Core.Locations;
using AgentSpeed.Presentation.Settings.Locations;
using AgentSpeed.Presentation.Chart;
using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.Hero;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings.Boards;
using AgentSpeed.Presentation.Settings.Orbs;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Presentation.Titles;
using AgentSpeed.Presentation.Updates;

namespace AgentSpeed.Presentation.Settings;

public enum AppearanceMode
{
    Auto,
    Light,
    Dark,
}

public enum BarDisplayMode
{
    GlyphAndValue,
    ValueOnly,
    GlyphOnly,
}

public enum EffectsIntensity
{
    Off,
    Soft,
    Standard,
    Max,
}

/// <summary>Orb center as a fraction (0..1) of a monitor's work area, so it survives resolution and DPI changes.</summary>
public readonly record struct OrbAnchor(double X, double Y);

/// <summary>A window's restore bounds in DIPs (virtual-screen coordinates) and whether it was maximized.</summary>
public readonly record struct WindowFrame(double Left, double Top, double Width, double Height, bool Maximized)
{
    public const double MinHistoryWidth = 720;
    public const double MinHistoryHeight = 540;
    public const double MaxExtent = 16_384;
    public const double MaxOffset = 100_000;

    /// <summary>The smallest share window frame kept; the window enforces its own minimum when it is restored.</summary>
    public const double MinShareWidth = 400;
    public const double MinShareHeight = 400;

    /// <summary>Null unless every value is finite and inside the history window's limits.</summary>
    public static WindowFrame? ValidHistory(WindowFrame? frame) => Valid(frame, MinHistoryWidth, MinHistoryHeight);

    /// <summary>Null unless every value is finite and inside the share window's limits.</summary>
    public static WindowFrame? ValidShare(WindowFrame? frame) => Valid(frame, MinShareWidth, MinShareHeight);

    private static WindowFrame? Valid(WindowFrame? frame, double minWidth, double minHeight) =>
        frame is { } f
        && double.IsFinite(f.Left) && double.IsFinite(f.Top) && double.IsFinite(f.Width) && double.IsFinite(f.Height)
        && f.Width >= minWidth && f.Width <= MaxExtent
        && f.Height >= minHeight && f.Height <= MaxExtent
        && Math.Abs(f.Left) <= MaxOffset && Math.Abs(f.Top) <= MaxOffset
            ? f
            : null;
}

/// <summary>All user settings (DESIGN section 5). Immutable; use <c>with</c> to change.</summary>
public sealed record AppSettings
{
    public const double MinOrbSize = 96;
    public const double MaxOrbSize = 240;
    public const double DefaultOrbSize = 148;
    public const double MinOrbOpacity = 0.4;
    public const double MaxOrbOpacity = 1.0;
    public const int MaxStoredMonitors = 16;
    public const int MaxPathLength = 32_767;

    public static IReadOnlyList<double> OrbSizePresets { get; } = [112, 148, 196];

    private static readonly SourceKind[] AllSources = Enum.GetValues<SourceKind>();

    public static AppSettings Default { get; } = new();

    public AppearanceMode Appearance { get; init; } = AppearanceMode.Auto;

    public AppLanguage Language { get; init; } = AppLanguage.System;

    public SpeedMetric Metric { get; init; } = SpeedMetric.Output;

    /// <summary>Redline for the output-speed metric (tok/s).</summary>
    public double RedlineOutput { get; init; } = HeatMath.DefaultRedline;

    /// <summary>Redline for the total-throughput metric (tok/s, includes cached input).</summary>
    public double RedlineTotal { get; init; } = HeatMath.DefaultRedlineTotal;

    /// <summary>Redline of the selected metric; heat and tiers always use this.</summary>
    public double Redline => RedlineFor(Metric);

    public double RedlineFor(SpeedMetric metric) => metric == SpeedMetric.Total ? RedlineTotal : RedlineOutput;

    public AppSettings WithRedline(SpeedMetric metric, double redline) => metric == SpeedMetric.Total
        ? this with { RedlineTotal = HeatMath.ClampRedlineTotal(redline) }
        : this with { RedlineOutput = HeatMath.ClampRedline(redline) };

    public bool ShowOnTaskbar { get; init; } = true;

    public BarDisplayMode BarMode { get; init; } = BarDisplayMode.GlyphAndValue;

    public bool BarColoredGlyph { get; init; } = true;

    public bool BarShowUnit { get; init; } = true;

    /// <summary>
    /// <c>settings.bar.system</c> (DESIGN 15): this computer's CPU and memory in a block right after the network block, stored as
    /// <c>taskbar.systemUsage</c>. Off by default; hidden in glyph-only mode.
    /// </summary>
    public bool BarSystemUsage { get; init; }

    public bool BarSkydive { get; init; } = true;

    /// <summary>
    /// Where the Windows taskbar widget sits (DESIGN 3, Position on the taskbar): DIPs from its default spot next to the
    /// notification area toward the taskbar's start; 0 is the default spot. Set by dragging the widget.
    /// </summary>
    public double TaskbarOffset { get; init; }

    /// <summary><c>settings.taskbar.size</c> (DESIGN 3, Size), stored as <c>taskbar.size</c>: how large the widget draws its content.</summary>
    public TaskbarSize TaskbarSize { get; init; } = TaskbarSize.Standard;

    /// <summary>
    /// The taskbar's second value (DESIGN 3): with <see cref="CostSettings.LiveUnit"/> tokens, the live money rate after
    /// the value (the live value choice <c>settings.liveUnit.both</c>). Off by default; hidden in glyph-only mode.
    /// </summary>
    public bool BarSecondary { get; init; }

    /// <summary>
    /// <c>settings.bar.intelligence</c> (DESIGN 10, Menu bar and taskbar): the 性能 block after the value, the money block
    /// and the network block. Off by default; hidden in glyph-only mode; needs no network measuring.
    /// </summary>
    public bool BarIntelligence { get; init; }

    /// <summary>
    /// <c>settings.bar.quota</c> (DESIGN 10, Menu bar and taskbar, <i>Quota</i>): the quota source whose windows the 額度 block
    /// shows after the 性能 block; null (default) is off. Hidden in glyph-only mode.
    /// </summary>
    public SourceKind? BarQuota { get; init; }

    /// <summary><c>settings.bar.quota.percent</c>: the 額度 block's percents used (default) or remaining.</summary>
    public BarQuotaPercent BarQuotaPercent { get; init; }

    /// <summary>
    /// The single orb's visibility before multiple orbs (<c>orb.show</c>). Read and written back unchanged so a downgrade
    /// restores it; the app uses <see cref="ShowOrbs"/>. The same holds for the other <c>Orb*</c> values below.
    /// </summary>
    public bool ShowOrb { get; init; } = true;

    /// <summary>Master switch of all floating orbs (DESIGN 2b); files without it take <see cref="ShowOrb"/>.</summary>
    public bool ShowOrbs { get; init; } = true;

    /// <summary>Every floating orb and its positions per display arrangement (settings value <c>orbs</c>).</summary>
    public OrbsDocument Orbs { get; init; } = OrbsDocument.ProcessDefault;

    /// <summary>The leaderboard boards and their positions (settings value <c>boards</c>, DESIGN 2c); none by default.</summary>
    public BoardsDocument Boards { get; init; } = BoardsDocument.Empty;

    /// <summary>Name plates under the orbs (<c>orbNames</c>, DESIGN 2b Name plate); an orb's <c>showName</c> overrides it.</summary>
    public OrbNamesMode OrbNames { get; init; } = OrbNamesMode.Auto;

    public double OrbSize { get; init; } = DefaultOrbSize;

    public double OrbOpacity { get; init; } = MaxOrbOpacity;

    public bool OrbAlwaysOnTop { get; init; } = true;

    public bool OrbClickThrough { get; init; }

    public bool OrbFadeWhenIdle { get; init; }

    public EffectsIntensity Effects { get; init; } = EffectsIntensity.Standard;

    public bool CelebratePeaks { get; init; } = true;

    public bool ResponsePulses { get; init; } = true;

    public bool CodexEnabled { get; init; } = true;

    public bool SkydiveEnabled { get; init; } = true;
    public bool SkydiveFastest { get; init; }
    public double SkydiveUsdPerThousand { get; init; } = 40;
    public SkydivePricing SkydivePricing => new(SkydiveFastest, (decimal)SkydiveUsdPerThousand);

    public bool ClaudeCodeEnabled { get; init; } = true;

    public bool ClaudeDesktopEnabled { get; init; } = true;

    public bool DeepSeekEnabled { get; init; } = true;

    public bool OpenCodeEnabled { get; init; } = true;

    public bool GeminiEnabled { get; init; } = true;

    public bool OmpEnabled { get; init; } = true;

    public bool AntigravityEnabled { get; init; } = true;

    public bool WorkBuddyEnabled { get; init; } = true;

    public bool WorkBuddyAiEnabled { get; init; } = true;

    public bool ZCodeEnabled { get; init; } = true;

    public bool KimiEnabled { get; init; } = true;

    public bool GrokBuildEnabled { get; init; } = true;

    public bool PiEnabled { get; init; } = true;

    public bool OpenClawEnabled { get; init; } = true;

    public bool HermesEnabled { get; init; } = true;

    public bool DroidEnabled { get; init; } = true;

    public bool DevinEnabled { get; init; } = true;

    public bool QoderEnabled { get; init; } = true;

    public bool QoderCliEnabled { get; init; } = true;

    public bool CodeBuddyCodeEnabled { get; init; } = true;

    public bool OpenBitFunEnabled { get; init; } = true;

    public bool CommandCodeEnabled { get; init; } = true;
    public bool QianwenGoEnabled { get; init; } = true;

    public bool MinimaxCodeEnabled { get; init; } = true;

    public bool AlmaEnabled { get; init; } = true;

    /// <summary>
    /// The stored <c>sourceLocations</c> value (DESIGN 5, METRICS 2.1); null while it is absent, and then the lists come from
    /// <see cref="LegacyRoots"/>.
    /// </summary>
    public LocationLists? StoredLocations { get; init; }

    /// <summary>
    /// The single-folder values of earlier versions as loaded (<c>sources.codexRoot</c>, … <c>sources.droidRoot</c>): read only
    /// while <see cref="StoredLocations"/> is absent, to migrate, and written back unchanged, never edited, so a downgrade
    /// restores the single folder (METRICS 2.1 Migration).
    /// </summary>
    public LegacyLocations LegacyRoots { get; init; } = LegacyLocations.Empty;

    /// <summary>Every source's location list: the stored value, else the single folders of an earlier version as <c>[folder]</c>.</summary>
    public LocationLists Locations => StoredLocations ?? LocationLists.FromLegacy(LegacyRoots);

    /// <summary>The lists after an edit; from then on the earlier single-folder values are no longer read.</summary>
    public AppSettings WithLocations(LocationLists lists)
    {
        ArgumentNullException.ThrowIfNull(lists);
        return this with { StoredLocations = lists };
    }

    public int ChartSeconds { get; init; } = 120;

    /// <summary>The dashboard shows every agent instead of the collapsed list.</summary>
    public bool AgentsExpanded { get; init; }

    /// <summary>
    /// Vehicle key of the last non-idle speed title (for example <c>sportsCar</c>); the dashboard hero keeps that vehicle
    /// parked while idle, also across relaunches (DESIGN 4c "Idle"). Null shows the walker.
    /// </summary>
    public string? HeroLastTitle { get; init; }

    /// <summary>The General title theme and the custom title sets (settings value <c>titleThemes</c>, DESIGN 1).</summary>
    public TitleThemesDocument TitleThemes { get; init; } = TitleThemesDocument.Default;

    /// <summary>Last frame of the Usage History window; null opens it at its default size, centered.</summary>
    public WindowFrame? HistoryWindow { get; init; }

    /// <summary>The history's effort and speed section shows this kind (DESIGN 4b, 3b): effort or speed.</summary>
    public ExecutionModeKind HistoryModeKind { get; init; } = ExecutionModeKind.Effort;

    /// <summary>The sort of the history's 性能表現 table, which the window remembers (DESIGN 12).</summary>
    public History.Perf.PerfSort HistoryPerfSort { get; init; } = History.Perf.PerfSort.Default;

    /// <summary>The card the share window opens on (settings value <c>shareKind</c>, SHARE 1).</summary>
    public ShareKind ShareKind { get; init; } = ShareKind.Week;

    /// <summary>Share cards show amounts (settings value <c>shareShowsCost</c>, SHARE 5).</summary>
    public bool ShareShowsCost { get; init; } = true;

    /// <summary>
    /// The last title draws per language code, oldest first (settings value <c>shareRecentTitles</c>, SHARE 3). Compared
    /// by value once validated.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>> ShareRecentTitles { get; init; } = ShareRecentTitleMap.Empty;

    /// <summary>Last frame of the share window; null opens it at its default size, centered.</summary>
    public WindowFrame? ShareWindow { get; init; }

    /// <summary>Key of the monitor the orb was last placed on.</summary>
    public string? OrbMonitor { get; init; }

    public ImmutableDictionary<string, OrbAnchor> OrbAnchors { get; init; } =
        ImmutableDictionary<string, OrbAnchor>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    /// <summary>Check GitHub for a new version at launch and every 6 hours (UPDATES section 3).</summary>
    public bool AutoCheckUpdates { get; init; } = true;

    /// <summary>Time of the last successful update check.</summary>
    public DateTimeOffset? LastUpdateCheck { get; init; }

    /// <summary>Release tag the user chose to skip; automatic checks never offer it.</summary>
    public string? SkippedVersion { get; init; }

    /// <summary>Release tag a notification was already shown for (one notification per version).</summary>
    public string? NotifiedVersion { get; init; }

    /// <summary>NETWORK 1 master switch: off, nothing is ever requested (updates, prices, rates) and no <c>ssh</c> runs (REMOTE 2.3).</summary>
    public bool NetworkEnabled { get; init; } = true;

    /// <summary>The quota switches and the Claude Code invitation (QUOTAS, DESIGN 5).</summary>
    public QuotaSettings Quota { get; init; } = QuotaSettings.Default;

    /// <summary>Character packs the automatic download skips (settings value <c>charactersSetAside</c>, CHARACTERS 2).</summary>
    public CharacterSetAside CharactersSetAside { get; init; } = CharacterSetAside.Empty;

    /// <summary>The remote hosts (settings value <c>remoteHosts</c>, REMOTE 2.1).</summary>
    public Core.Remote.RemoteHostsDocument RemoteHosts { get; init; } = Core.Remote.RemoteHostsDocument.Empty;

    /// <summary>The local network feed (settings value <c>lan</c>, LAN 2.1).</summary>
    public Core.Lan.LanSettings Lan { get; init; } = Core.Lan.LanSettings.Default;

    /// <summary>Currency, live unit, subscriptions and the price-table sync (DESIGN 9).</summary>
    public CostSettings Cost { get; init; } = CostSettings.Default;

    /// <summary>Network traffic measuring and display (DESIGN 10).</summary>
    public TrafficSettings Traffic { get; init; } = TrafficSettings.Default;

    /// <summary>Live reporting (DESIGN 11, Storage): settings and service identities, never keys.</summary>
    public ReportPreferences Report { get; init; } = ReportPreferences.Default;

    /// <summary>Whether a source's quota is read and shown (QUOTAS 9.1): the source is enabled and its quota switch is on.</summary>
    public bool ShowsQuota(SourceKind source) => IsSourceEnabled(source) && Quota.IsOn(source);

    /// <summary>
    /// The phase 2 routes that may run (QUOTAS 9.1): the source enabled and its switch on; Grok's live request only with
    /// its log's switch; Qoder's shared account while either Qoder source is enabled.
    /// </summary>
    public IReadOnlySet<Core.Quota.Routes.QuotaRoute> QuotaRoutes =>
        Core.Quota.Routes.QuotaRoutes.All.Where(RouteIsOn).ToHashSet();

    public bool RouteIsOn(Core.Quota.Routes.QuotaRoute route) => route switch
    {
        Core.Quota.Routes.QuotaRoute.GrokBuildLive => ShowsQuota(SourceKind.GrokBuild) && Quota.GrokBuildLive,
        Core.Quota.Routes.QuotaRoute.Qoder => Quota.Qoder && (IsSourceEnabled(SourceKind.Qoder) || IsSourceEnabled(SourceKind.QoderCli)),
        _ => ShowsQuota(Core.Quota.Routes.QuotaRoutes.Source(route)),
    };

    /// <summary>
    /// The switches every remote host reads with (REMOTE 11.1): enabled sources only; Claude Code is each host's own
    /// switch, and only while Claude Code is enabled.
    /// </summary>
    public Core.Remote.RemoteQuotaSwitches RemoteQuotaSwitches => new(
        SourceSet.From(Core.Remote.RemoteQuotaConfig.HostSources.Where(s => s != SourceKind.ClaudeCode && ShowsQuota(s))),
        RouteIsOn(Core.Quota.Routes.QuotaRoute.GrokBuildLive),
        IsSourceEnabled(SourceKind.ClaudeCode));

    public bool IsSourceEnabled(SourceKind kind) => kind switch
    {
        SourceKind.Codex => CodexEnabled,
        SourceKind.ClaudeCode => ClaudeCodeEnabled,
        SourceKind.ClaudeDesktop => ClaudeDesktopEnabled,
        SourceKind.DeepSeek => DeepSeekEnabled,
        SourceKind.OpenCode => OpenCodeEnabled,
        SourceKind.Gemini => GeminiEnabled,
        SourceKind.Omp => OmpEnabled,
        SourceKind.Antigravity => AntigravityEnabled,
        SourceKind.WorkBuddy => WorkBuddyEnabled,
        SourceKind.WorkBuddyAi => WorkBuddyAiEnabled,
        SourceKind.ZCode => ZCodeEnabled,
        SourceKind.Kimi => KimiEnabled,
        SourceKind.GrokBuild => GrokBuildEnabled,
        SourceKind.Pi => PiEnabled,
        SourceKind.OpenClaw => OpenClawEnabled,
        SourceKind.Hermes => HermesEnabled,
        SourceKind.Droid => DroidEnabled,
        SourceKind.Devin => DevinEnabled,
        SourceKind.Qoder => QoderEnabled,
        SourceKind.QoderCli => QoderCliEnabled,
        SourceKind.CodeBuddyCode => CodeBuddyCodeEnabled,
        SourceKind.OpenBitFun => OpenBitFunEnabled,
        SourceKind.CommandCode => CommandCodeEnabled,
        SourceKind.QianwenGo => QianwenGoEnabled,
        SourceKind.MinimaxCode => MinimaxCodeEnabled,
        SourceKind.Alma => AlmaEnabled,
        _ => false,
    };

    /// <summary>The sources turned on in Settings → Data Sources.</summary>
    public SourceSet EnabledSourceSet()
    {
        var set = SourceSet.Empty;
        foreach (var kind in AllSources)
        {
            if (IsSourceEnabled(kind))
            {
                set = set.With(kind);
            }
        }

        return set;
    }

    public AppSettings WithSourceEnabled(SourceKind kind, bool enabled) => kind switch
    {
        SourceKind.Codex => this with { CodexEnabled = enabled },
        SourceKind.ClaudeCode => this with { ClaudeCodeEnabled = enabled },
        SourceKind.ClaudeDesktop => this with { ClaudeDesktopEnabled = enabled },
        SourceKind.DeepSeek => this with { DeepSeekEnabled = enabled },
        SourceKind.OpenCode => this with { OpenCodeEnabled = enabled },
        SourceKind.Gemini => this with { GeminiEnabled = enabled },
        SourceKind.Omp => this with { OmpEnabled = enabled },
        SourceKind.Antigravity => this with { AntigravityEnabled = enabled },
        SourceKind.WorkBuddy => this with { WorkBuddyEnabled = enabled },
        SourceKind.WorkBuddyAi => this with { WorkBuddyAiEnabled = enabled },
        SourceKind.ZCode => this with { ZCodeEnabled = enabled },
        SourceKind.Kimi => this with { KimiEnabled = enabled },
        SourceKind.GrokBuild => this with { GrokBuildEnabled = enabled },
        SourceKind.Pi => this with { PiEnabled = enabled },
        SourceKind.OpenClaw => this with { OpenClawEnabled = enabled },
        SourceKind.Hermes => this with { HermesEnabled = enabled },
        SourceKind.Droid => this with { DroidEnabled = enabled },
        SourceKind.Devin => this with { DevinEnabled = enabled },
        SourceKind.Qoder => this with { QoderEnabled = enabled },
        SourceKind.QoderCli => this with { QoderCliEnabled = enabled },
        SourceKind.CodeBuddyCode => this with { CodeBuddyCodeEnabled = enabled },
        SourceKind.OpenBitFun => this with { OpenBitFunEnabled = enabled },
        SourceKind.CommandCode => this with { CommandCodeEnabled = enabled },
        SourceKind.QianwenGo => this with { QianwenGoEnabled = enabled },
        SourceKind.MinimaxCode => this with { MinimaxCodeEnabled = enabled },
        SourceKind.Alma => this with { AlmaEnabled = enabled },
        _ => this,
    };

    public MonitorConfiguration ToMonitorConfiguration()
    {
        var enabled = Enum.GetValues<SourceKind>().Where(IsSourceEnabled).ToHashSet();
        return new MonitorConfiguration(enabled) { Locations = Locations, SkydiveEnabled = SkydiveEnabled };
    }

    /// <summary>The master switch; turning it on while every orb is individually hidden makes them all visible.</summary>
    public AppSettings WithShowOrbs(bool show) => show
        ? this with { ShowOrbs = true, Orbs = OrbEditing.ShowAll(Orbs ?? OrbsDocument.ProcessDefault) }
        : this with { ShowOrbs = false };

    public AppSettings WithOrbAnchor(string monitorKey, OrbAnchor anchor)
    {
        ArgumentException.ThrowIfNullOrEmpty(monitorKey);
        var anchors = OrbAnchors.SetItem(monitorKey, Clamp(anchor));
        if (anchors.Count > MaxStoredMonitors)
        {
            var keep = anchors.Keys.Where(k => !string.Equals(k, monitorKey, StringComparison.OrdinalIgnoreCase))
                .Take(MaxStoredMonitors - 1)
                .Append(monitorKey)
                .ToArray();
            anchors = anchors.Where(kv => keep.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                .ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);
        }

        return this with { OrbMonitor = monitorKey, OrbAnchors = anchors };
    }

    /// <summary>Returns a copy with every value inside its valid range.</summary>
    /// <summary>
    /// Removing a host (REMOTE 2.4): it leaves <see cref="RemoteHosts"/> and every orb and board selection (one left without a
    /// host tracks all hosts). Its history is a separate decision (<c>RemoteHistorySync.DeleteHistory</c>).
    /// </summary>
    public AppSettings WithoutRemoteHost(string hostId) => this with
    {
        RemoteHosts = RemoteHosts.Removing(hostId),
        Orbs = OrbEditing.RemovingHost(Orbs, hostId),
        Boards = BoardEditing.RemovingHost(Boards, hostId),
    };

    public AppSettings Validated() => this with
    {
        Appearance = Enum.IsDefined(Appearance) ? Appearance : AppearanceMode.Auto,
        Language = Enum.IsDefined(Language) ? Language : AppLanguage.System,
        Metric = Enum.IsDefined(Metric) ? Metric : SpeedMetric.Output,
        RedlineOutput = HeatMath.ClampRedline(RedlineOutput),
        RedlineTotal = HeatMath.ClampRedlineTotal(RedlineTotal),
        BarMode = Enum.IsDefined(BarMode) ? BarMode : BarDisplayMode.GlyphAndValue,
        TaskbarOffset = TaskbarPosition.Normalize(TaskbarOffset),
        TaskbarSize = Enum.IsDefined(TaskbarSize) ? TaskbarSize : TaskbarSize.Standard,
        BarQuota = BarQuotaSettings.Valid(BarQuota),
        BarQuotaPercent = Enum.IsDefined(BarQuotaPercent) ? BarQuotaPercent : BarQuotaPercent.Used,
        OrbSize = double.IsFinite(OrbSize) ? Math.Clamp(Math.Round(OrbSize), MinOrbSize, MaxOrbSize) : DefaultOrbSize,
        OrbOpacity = double.IsFinite(OrbOpacity) ? Math.Clamp(OrbOpacity, MinOrbOpacity, MaxOrbOpacity) : MaxOrbOpacity,
        Effects = Enum.IsDefined(Effects) ? Effects : EffectsIntensity.Standard,
        LegacyRoots = (LegacyRoots ?? LegacyLocations.Empty).Cleaned(),
        HistoryWindow = WindowFrame.ValidHistory(HistoryWindow),
        HistoryModeKind = HistoryModeKind == ExecutionModeKind.Speed ? ExecutionModeKind.Speed : ExecutionModeKind.Effort,
        HistoryPerfSort = HistoryPerfSort ?? History.Perf.PerfSort.Default,
        ShareKind = Enum.IsDefined(ShareKind) ? ShareKind : ShareKind.Week,
        ShareRecentTitles = ShareRecentTitleMap.Clean(ShareRecentTitles),
        ShareWindow = WindowFrame.ValidShare(ShareWindow),
        ChartSeconds = ChartMath.NormalizeRange(ChartSeconds),
        HeroLastTitle = VehicleArt.NormalizeKey(HeroLastTitle),
        TitleThemes = (TitleThemes ?? TitleThemesDocument.Default).Validated(),
        OrbMonitor = string.IsNullOrWhiteSpace(OrbMonitor) || OrbMonitor.Length > 256 ? null : OrbMonitor,
        OrbAnchors = CleanAnchors(OrbAnchors),
        Orbs = (Orbs ?? OrbsDocument.ProcessDefault).Validated(),
        Boards = (Boards ?? BoardsDocument.Empty).Validated(),
        OrbNames = Enum.IsDefined(OrbNames) ? OrbNames : OrbNamesMode.Auto,
        LastUpdateCheck = CleanTimestamp(LastUpdateCheck),
        SkippedVersion = CleanTag(SkippedVersion),
        NotifiedVersion = CleanTag(NotifiedVersion),
        Cost = (Cost ?? CostSettings.Default).Validated(),
        Traffic = (Traffic ?? TrafficSettings.Default).Validated(),
        Report = (Report ?? ReportPreferences.Default).Validated(),
    };

    internal static string? CleanTag(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) && SemanticVersion.TryParse(tag, out _) ? tag.Trim() : null;

    internal static DateTimeOffset? CleanTimestamp(DateTimeOffset? value) =>
        value is { } v && v.Year is >= 2000 and <= 9000 ? v.ToUniversalTime() : null;

    private static ImmutableDictionary<string, OrbAnchor> CleanAnchors(ImmutableDictionary<string, OrbAnchor> anchors)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, OrbAnchor>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, anchor) in anchors.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (builder.Count >= MaxStoredMonitors)
            {
                break;
            }

            if (!string.IsNullOrWhiteSpace(key) && key.Length <= 256 && !builder.ContainsKey(key))
            {
                builder[key] = Clamp(anchor);
            }
        }

        // Unchanged anchors keep their instance, so equal settings stay equal (SettingsService skips no-op updates).
        return ReferenceEquals(anchors.KeyComparer, builder.KeyComparer) && builder.Count == anchors.Count
            && builder.All(kv => anchors.TryGetValue(kv.Key, out var old) && old == kv.Value)
            ? anchors
            : builder.ToImmutable();
    }

    internal static string? CleanPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (trimmed.Length > MaxPathLength || trimmed.IndexOf('\0') >= 0)
        {
            return null;
        }

        return Path.IsPathFullyQualified(trimmed) ? trimmed : null;
    }

    private static OrbAnchor Clamp(OrbAnchor anchor) => new(
        double.IsFinite(anchor.X) ? Math.Clamp(anchor.X, 0, 1) : 1,
        double.IsFinite(anchor.Y) ? Math.Clamp(anchor.Y, 0, 1) : 1);
}

/// <summary>
/// The recent title draws of the share window by language code (settings value <c>shareRecentTitles</c>): only the app
/// languages, non-negative indices, the last <see cref="MaxPerLanguage"/> of each. Equal when the lists are.
/// </summary>
internal sealed class ShareRecentTitleMap : IReadOnlyDictionary<string, IReadOnlyList<int>>, IEquatable<ShareRecentTitleMap>
{
    public const int MaxPerLanguage = 2048;

    private readonly SortedDictionary<string, IReadOnlyList<int>> _lists;

    private ShareRecentTitleMap(SortedDictionary<string, IReadOnlyList<int>> lists)
    {
        _lists = lists;
    }

    public static ShareRecentTitleMap Empty { get; } = new(new SortedDictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal));

    public int Count => _lists.Count;

    public IEnumerable<string> Keys => _lists.Keys;

    public IEnumerable<IReadOnlyList<int>> Values => _lists.Values;

    public IReadOnlyList<int> this[string key] => _lists[key];

    public static ShareRecentTitleMap Clean(IReadOnlyDictionary<string, IReadOnlyList<int>>? lists)
    {
        if (lists is null || lists.Count == 0)
        {
            return Empty;
        }

        var cleaned = new SortedDictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        foreach (var language in LanguageCodes.All)
        {
            if (lists.TryGetValue(language, out var list) && list is not null)
            {
                var kept = list.Where(i => i >= 0).ToArray();
                if (kept.Length > 0)
                {
                    cleaned[language] = kept.Length > MaxPerLanguage ? kept[^MaxPerLanguage..] : kept;
                }
            }
        }

        return cleaned.Count == 0 ? Empty : new ShareRecentTitleMap(cleaned);
    }

    public bool ContainsKey(string key) => _lists.ContainsKey(key);

    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out IReadOnlyList<int> value) =>
        _lists.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<string, IReadOnlyList<int>>> GetEnumerator() => _lists.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(ShareRecentTitleMap? other) =>
        other is not null && _lists.Count == other._lists.Count
        && _lists.All(kv => other._lists.TryGetValue(kv.Key, out var list) && list.SequenceEqual(kv.Value));

    public override bool Equals(object? obj) => Equals(obj as ShareRecentTitleMap);

    public override int GetHashCode() => _lists.Aggregate(_lists.Count, (hash, kv) => HashCode.Combine(hash, kv.Key, kv.Value.Count));
}
