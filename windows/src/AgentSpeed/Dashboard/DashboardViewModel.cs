using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AgentSpeed.Controls;
using AgentSpeed.Core;
using AgentSpeed.Dashboard.Quota;
using AgentSpeed.Core.Intelligence;
using AgentSpeed.Core.Perf;
using AgentSpeed.Modes;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.Heat;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Modes;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Perf;
using AgentSpeed.Presentation.Quota;
using AgentSpeed.Presentation.Titles;
using AgentSpeed.Perf;
using AgentSpeed.Theme;

namespace AgentSpeed.Dashboard;

internal sealed class SourceRow : ObservableObject
{
    private string _name = string.Empty;
    private string _liveText = "0";
    private string _todayText = string.Empty;
    private string _status = string.Empty;
    private bool _dimmed;
    private bool _showSettingsLink;
    private bool _isListed;
    private string _accessibleName = string.Empty;
    private LiveValueKind _liveKind = LiveValueKind.Dash;
    private string _liveAccessibleName = string.Empty;
    private bool _hasQuota;
    private bool _showsCliInvitation;

    private SkydiveText? _skydive;
    public SkydiveText? Skydive { get => _skydive; set => Set(ref _skydive, value); }

    public SourceRow(SourceKind kind)
    {
        Kind = kind;
        DotBrush = MediaColors.Frozen(HeatPalette.SourceColor(kind).ToColor());
    }

    public SourceKind Kind { get; }

    public Brush DotBrush { get; }

    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>The last measurable speed; kept while a dash shows so the digits can fade out.</summary>
    public string LiveText { get => _liveText; set => Set(ref _liveText, value); }

    public LiveValueKind LiveKind { get => _liveKind; set => Set(ref _liveKind, value); }

    public string LiveAccessibleName { get => _liveAccessibleName; set => Set(ref _liveAccessibleName, value); }

    public string TodayText { get => _todayText; set => Set(ref _todayText, value); }

    public string Status { get => _status; set => Set(ref _status, value); }

    public bool IsDimmed { get => _dimmed; set => Set(ref _dimmed, value); }

    public bool ShowSettingsLink
    {
        get => _showSettingsLink;
        set
        {
            if (Set(ref _showSettingsLink, value))
            {
                OnPropertyChanged(nameof(ShowChevron));
            }
        }
    }

    /// <summary>The trailing chevron appears on hover unless the settings link takes the trailing edge.</summary>
    public bool ShowChevron => !_showSettingsLink;

    /// <summary>Name, today's output and live speed (or the status) for screen readers.</summary>
    public string AccessibleName { get => _accessibleName; set => Set(ref _accessibleName, value); }

    /// <summary>Only detected sources are listed on the dashboard.</summary>
    public bool IsListed { get => _isListed; set => Set(ref _isListed, value); }

    /// <summary>One line per window of the source's quota (DESIGN 4, Quota lines), in QUOTAS 2 order.</summary>
    public ObservableCollection<QuotaLineRow> QuotaLines { get; } = [];

    public bool HasQuota { get => _hasQuota; set => Set(ref _hasQuota, value); }

    /// <summary>The Claude Code invitation (DESIGN 4): the bridge is off and the invitation was not dismissed.</summary>
    public bool ShowsCliInvitation { get => _showsCliInvitation; set => Set(ref _showsCliInvitation, value); }

    /// <summary>Quota lines or the invitation sit under the row's line.</summary>
    public bool HasBelow => _hasQuota || _showsCliInvitation;

    public void SetBelow(bool quota, bool invitation)
    {
        HasQuota = quota;
        ShowsCliInvitation = invitation;
        OnPropertyChanged(nameof(HasBelow));
    }
}

internal sealed class AgentRow : ObservableObject, IPerfCardRow
{
    private string _project = string.Empty;
    private string _detail = string.Empty;
    private string _detailSuffix = string.Empty;
    private AgentPhase _phase = AgentPhase.Idle;
    private Color _color = Colors.Gray;
    private string _liveText = string.Empty;
    private Thickness _indent;
    private TreeGuides _guides;
    private string _accessibleName = string.Empty;
    private LiveValueKind _liveKind = LiveValueKind.Dash;
    private string _liveAccessibleName = string.Empty;

    public string Project { get => _project; set => Set(ref _project, value); }

    public string Detail { get => _detail; set => Set(ref _detail, value); }

    /// <summary>A remote agent's host after its detail (DESIGN 13); empty for this computer's agents.</summary>
    public string HostName
    {
        get => _hostName;
        set
        {
            if (Set(ref _hostName, value))
            {
                OnPropertyChanged(nameof(HasHost));
            }
        }
    }

    public bool HasHost => _hostName.Length > 0;

    /// <summary>The agent's traffic today (<c> · ↓ 2.10 MB</c>, DESIGN 10): it stays whole while the detail truncates.</summary>
    public string DetailSuffix { get => _detailSuffix; set => Set(ref _detailSuffix, value); }

    public AgentPhase Phase { get => _phase; set => Set(ref _phase, value); }

    public Color Color { get => _color; set => Set(ref _color, value); }

    /// <summary>The last measurable speed; kept while the dash or hourglass shows so the digits can fade out.</summary>
    public string LiveText { get => _liveText; set => Set(ref _liveText, value); }

    public LiveValueKind LiveKind { get => _liveKind; set => Set(ref _liveKind, value); }

    /// <summary>The speed with its unit, or the phase name when no number is shown.</summary>
    public string LiveAccessibleName { get => _liveAccessibleName; set => Set(ref _liveAccessibleName, value); }

    /// <summary>The agent's 性能 in compact form, or <c>–</c> (DESIGN 4, 性能 column; DESIGN 12).</summary>
    public string IntelligenceText { get => _intelligenceText; set => Set(ref _intelligenceText, value); }

    public PerfForm IntelligenceForm { get => _intelligenceForm; set => Set(ref _intelligenceForm, value); }

    /// <summary>The shown score, which plans the cell's motion; null for none.</summary>
    public int? IntelligenceShown { get => _intelligenceShown; set => Set(ref _intelligenceShown, value); }

    /// <summary>A score from 3 to 9 timed requests: the cell draws the provisional mark.</summary>
    public bool IntelligenceProvisional { get => _intelligenceProvisional; set => Set(ref _intelligenceProvisional, value); }

    /// <summary><c>a11y.agent.intel</c> with the score words; empty without a score.</summary>
    public string IntelligenceAccessibleName { get => _intelligenceAccessibleName; set => Set(ref _intelligenceAccessibleName, value); }

    /// <summary>The agent the row shows now (rows are reused as agents re-sort).</summary>
    public object CardKey { get => _cardKey; set => Set(ref _cardKey, value); }

    /// <summary>The row's score card (DESIGN 12): its tooltip, with the row's former tooltip lines as its facts.</summary>
    public PerfCard? Card { get => _card; set => Set(ref _card, value); }

    /// <summary>The card's text, the row's help text for screen readers (DESIGN 12, <i>Accessibility</i>).</summary>
    public string CardDescription { get => _cardDescription; set => Set(ref _cardDescription, value); }

    /// <summary>Left margin for the row's depth in the agent tree.</summary>
    public Thickness Indent { get => _indent; set => Set(ref _indent, value); }

    public TreeGuides Guides { get => _guides; set => Set(ref _guides, value); }

    public string AccessibleName { get => _accessibleName; set => Set(ref _accessibleName, value); }

    /// <summary>The agent's effort and speed (DESIGN 4, Agents).</summary>
    public EffortCapsule Capsule { get => _capsule; set => Set(ref _capsule, value); }

    /// <summary>The agent goes in circles (METRICS 6.10): the row shows the looping mark.</summary>
    public bool IsLooping { get => _isLooping; set => Set(ref _isLooping, value); }

    private EffortCapsule _capsule = new(null, null);
    private bool _isLooping;
    private string _intelligenceText = AgentIntelligenceCell.Dash;
    private int? _intelligenceShown;
    private bool _intelligenceProvisional;
    private object _cardKey = string.Empty;
    private PerfCard? _card;
    private string _cardDescription = string.Empty;
    private PerfForm _intelligenceForm = PerfForm.None;
    private string _intelligenceAccessibleName = string.Empty;
    private string _hostName = string.Empty;
}

/// <summary>One source of today's cost in the ⓘ popup: colour dot, name, amount and a thin share bar.</summary>
internal sealed record TodayCostRow(Brush DotBrush, string Name, string AmountText, double Share, string AccessibleName);

/// <summary>Text and rows for the dashboard, refreshed from snapshots (≤ 4 Hz while visible).</summary>
internal sealed partial class DashboardViewModel : ObservableObject
{
    /// <summary>Fixed agent row height, so the scrolling viewport is exactly a whole number of rows.</summary>
    public const double AgentRowHeight = 40;

    /// <summary>An agent row's width (the panel's 368 DIP less its padding) and its fixed parts (DashboardWindow.xaml).</summary>
    private const double AgentRowWidth = 328;
    private const double PhaseBadgeWidth = 30;
    private const double LiveValueWidth = 56;
    private const double NameGap = 8;

    private string _valueText = "0";
    private string _unitText = "tok/s";
    private string _titleText = string.Empty;
    private Brush _titleBrush = Brushes.Gray;
    private string _contextText = string.Empty;
    private bool _isLoading;
    private bool _isNoSources;
    private bool _isRunning = true;
    private double _loadingProgress;
    private bool _hasAgents;
    private bool _hasListedSources;
    private bool _agentsExpanded;
    private bool _holdAllAgents;
    private bool _canToggleAgents;
    private string _agentsToggleText = string.Empty;
    private string _agentsToggleAccessibleName = string.Empty;
    private double _agentsViewportHeight;
    private double _collapsedAgentsHeight;
    private int _collapsedAgentCount;
    private bool _agentsScroll;
    private IReadOnlyList<AgentStatus> _lastAgents = [];
    private SpeedMetric _lastMetric;
    private Localizer? _lastLoc;
    private string _outputText = "0";
    private string _inputText = "0";
    private string _requestsText = "0";
    private string _averageText = "—";
    private string _peakText = "0";
    private string _peakTimeText = string.Empty;
    private string _warningText = string.Empty;
    private bool _hasEstimate;
    private bool _reduceMotion;
    private Brush _quotaTrack = Brushes.Gray;
    private double _quotaTrackOpacity = 0.08;
    private Brush _quotaTick = Brushes.Gray;
    private double _quotaTickOpacity = 0.35;
    private string _heroAccessibleName = string.Empty;

    public DashboardViewModel()
    {
        foreach (var kind in Enum.GetValues<SourceKind>())
        {
            Sources.Add(new SourceRow(kind));
        }
    }

    public ObservableCollection<SourceRow> Sources { get; } = new();

    public ObservableCollection<AgentRow> Agents { get; } = new();

    public string ValueText { get => _valueText; private set => Set(ref _valueText, value); }

    public string UnitText { get => _unitText; private set => Set(ref _unitText, value); }

    public string TitleText { get => _titleText; private set => Set(ref _titleText, value); }

    public Brush TitleBrush { get => _titleBrush; private set => Set(ref _titleBrush, value); }

    public string ContextText { get => _contextText; private set => Set(ref _contextText, value); }

    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    public bool IsNoSources { get => _isNoSources; private set => Set(ref _isNoSources, value); }

    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }

    public AppSettings SkydiveSettings { get; set; } = AppSettings.Default;
    private string? _skydiveEstimate;
    private string _skydiveCostLabel = string.Empty;
    public string SkydiveCostLabel { get => _skydiveCostLabel; private set => Set(ref _skydiveCostLabel, value); }
    public string? SkydiveEstimate { get => _skydiveEstimate; private set => Set(ref _skydiveEstimate, value); }
    private SkydiveText? _skydive;
    public SkydiveText? Skydive { get => _skydive; private set => Set(ref _skydive, value); }

    public double LoadingProgress { get => _loadingProgress; private set => Set(ref _loadingProgress, value); }

    public bool HasAgents { get => _hasAgents; private set => Set(ref _hasAgents, value); }

    /// <summary>At least one source produced tokens today (DESIGN section 4, item 3).</summary>
    public bool HasListedSources { get => _hasListedSources; private set => Set(ref _hasListedSources, value); }

    /// <summary>The remembered choice to show every agent (DESIGN section 4, item 4).</summary>
    public bool AgentsExpanded
    {
        get => _agentsExpanded;
        set
        {
            if (Set(ref _agentsExpanded, value))
            {
                RefreshAgents();
            }
        }
    }

    /// <summary>Keeps every row while the list animates closed; the collapsed rows replace them when it settles.</summary>
    public bool HoldAllAgents
    {
        get => _holdAllAgents;
        set
        {
            if (Set(ref _holdAllAgents, value))
            {
                RefreshAgents();
            }
        }
    }

    /// <summary>More agents exist than the collapsed list shows, so the disclosure row is offered.</summary>
    public bool CanToggleAgents { get => _canToggleAgents; private set => Set(ref _canToggleAgents, value); }

    /// <summary><c>+4 個 agent</c> while collapsed, <c>收合</c> while expanded.</summary>
    public string AgentsToggleText { get => _agentsToggleText; private set => Set(ref _agentsToggleText, value); }

    public string AgentsToggleAccessibleName
    {
        get => _agentsToggleAccessibleName;
        private set => Set(ref _agentsToggleAccessibleName, value);
    }

    /// <summary>Height of the agents viewport for the rows shown: up to 12 rows, beyond that the list scrolls.</summary>
    public double AgentsViewportHeight { get => _agentsViewportHeight; private set => Set(ref _agentsViewportHeight, value); }

    /// <summary>Height the viewport settles at once collapsed, the target of the closing animation.</summary>
    public double CollapsedAgentsHeight { get => _collapsedAgentsHeight; private set => Set(ref _collapsedAgentsHeight, value); }

    /// <summary>Rows the collapsed list shows; the rows after them are the ones expanding reveals.</summary>
    public int CollapsedAgentCount { get => _collapsedAgentCount; private set => Set(ref _collapsedAgentCount, value); }

    /// <summary>The shown rows exceed the viewport.</summary>
    public bool AgentsScroll { get => _agentsScroll; private set => Set(ref _agentsScroll, value); }

    public string OutputText { get => _outputText; private set => Set(ref _outputText, value); }

    public string InputText { get => _inputText; private set => Set(ref _inputText, value); }

    public string RequestsText { get => _requestsText; private set => Set(ref _requestsText, value); }

    public string AverageText { get => _averageText; private set => Set(ref _averageText, value); }

    public string PeakText { get => _peakText; private set => Set(ref _peakText, value); }

    public string PeakTimeText { get => _peakTimeText; private set => Set(ref _peakTimeText, value); }

    public string WarningText { get => _warningText; private set => Set(ref _warningText, value); }

    public bool HasWarning => !string.IsNullOrEmpty(_warningText);

    public bool HasEstimate { get => _hasEstimate; private set => Set(ref _hasEstimate, value); }

    public bool ReduceMotion { get => _reduceMotion; set => Set(ref _reduceMotion, value); }

    /// <summary>Transparency effects are on: the score card uses the flyout fill (off: a solid one).</summary>
    public bool TransparencyEnabled { get; set; } = true;

    /// <summary>The agent rows changed (every refresh): an open score card takes its row's new content.</summary>
    public event EventHandler? AgentsUpdated;

    /// <summary>The intelligence column's fixed width for the language (DESIGN 4, Intelligence column).</summary>
    public double IntelligenceWidth { get => _intelligenceWidth; private set => Set(ref _intelligenceWidth, value); }

    /// <summary>
    /// The name block's room in a row at <paramref name="indent"/> without a capsule column: the badge, the intelligence
    /// cell and its gap, and the live value come off.
    /// </summary>
    public static double NameRoom(double indent, double intelligenceWidth) =>
        AgentRowWidth - indent - PhaseBadgeWidth - AgentIntelligenceColumn.Footprint(intelligenceWidth) - LiveValueWidth - NameGap;

    /// <summary>The agents' shared capsule column (DESIGN 4, Agents).</summary>
    public EffortCapsuleColumn CapsuleColumn { get => _capsuleColumn; private set => Set(ref _capsuleColumn, value); }

    public CapsuleAppearance CapsuleAppearance { get => _capsuleAppearance; set => Set(ref _capsuleAppearance, value); }

    public string LanguageCode { get => _languageCode; private set => Set(ref _languageCode, value); }

    /// <summary>What a configured capsule says after its word (DESIGN 4, Configured capsule).</summary>
    public string ConfiguredMark { get => _configuredMark; private set => Set(ref _configuredMark, value); }

    public string HeroAccessibleName { get => _heroAccessibleName; private set => Set(ref _heroAccessibleName, value); }

    /// <summary>The General title theme the hero's title reads in (DESIGN 1, Where the theme applies).</summary>
    public TitleTheme TitleTheme { get; set; } = TitleTheme.Vehicles;

    /// <summary>The level of <see cref="TitleText"/>: a new level slides, a new text on the same level crossfades.</summary>
    public int TitleLevelIndex { get => _titleLevel; private set => Set(ref _titleLevel, value); }

    /// <summary>Title changes slide (motion allowed); otherwise they keep the stagger as a fade.</summary>
    public bool TitleSlides { get => _titleSlides; set => Set(ref _titleSlides, value); }

    private EffortCapsuleColumn _capsuleColumn;
    private double _intelligenceWidth = 24;
    private CapsuleAppearance _capsuleAppearance;
    private string _configuredMark = string.Empty;
    private string _languageCode = LanguageCodes.ZhHant;
    private int _titleLevel;
    private bool _titleSlides = true;
    private bool _heroIsMoney;
    private bool _heroAtLeast;
    private bool _heroMuted;
    private string _todayCostText = string.Empty;
    private string _todayCostAccessibleName = string.Empty;
    private IReadOnlyList<TodayCostRow> _todayCostRows = [];
    private string? _todayCostUnpriced;
    private string? _todayCostExcluded;
    private string? _todayCostRateLine;
    private string _currencyCode = "USD";

    /// <summary>Formats every money value (DESIGN 9); null shows no cost.</summary>
    public CostDisplay? Cost { get; set; }

    /// <summary><c>settings.liveUnit</c>: the hero and the source rows show tok/s or money.</summary>
    public LiveUnit LiveUnit { get; set; }

    /// <summary>The hero shows the money unit (its value and unit slide when this changes).</summary>
    public bool HeroIsMoney { get => _heroIsMoney; private set => Set(ref _heroIsMoney, value); }

    /// <summary>Part of the live money value has no known price: a small <c>≥</c> precedes it.</summary>
    public bool HeroAtLeast { get => _heroAtLeast; private set => Set(ref _heroAtLeast, value); }

    /// <summary>Nothing is priced: the hero's <c>–</c> reads in the secondary color.</summary>
    public bool HeroMuted { get => _heroMuted; private set => Set(ref _heroMuted, value); }

    /// <summary>今日費用: today's billable cost (amount format, <c>≥</c> / <c>–</c> as needed).</summary>
    public string TodayCostText { get => _todayCostText; private set => Set(ref _todayCostText, value); }

    public string TodayCostAccessibleName { get => _todayCostAccessibleName; private set => Set(ref _todayCostAccessibleName, value); }

    public IReadOnlyList<TodayCostRow> TodayCostRows { get => _todayCostRows; private set => Set(ref _todayCostRows, value); }

    public string? TodayCostUnpriced { get => _todayCostUnpriced; private set => Set(ref _todayCostUnpriced, value); }

    public string? TodayCostExcluded { get => _todayCostExcluded; private set => Set(ref _todayCostExcluded, value); }

    /// <summary>The display currency; money values crossfade when it changes (DESIGN 9 Currency).</summary>
    public string CurrencyCode { get => _currencyCode; private set => Set(ref _currencyCode, value); }

    /// <summary>The rate line (<c>rates.status</c>) for a non-USD currency.</summary>
    public string? TodayCostRateLine { get => _todayCostRateLine; private set => Set(ref _todayCostRateLine, value); }

    /// <param name="title">The speed title shown under the hero value.</param>
    public void Update(SpeedSnapshot snapshot, double value, SpeedTitle title, double redline, SpeedMetric metric,
        Localizer loc, bool darkTheme)
    {
        var unit = loc["unit.tokS"];
        ValueText = SpeedFormat.Speed(value);
        UnitText = unit;
        TitleLevelIndex = (int)title;
        TitleText = TitleTheme.Label(title, loc);
        var heat = HeatMath.Heat(value, redline);
        var titleColor = title == SpeedTitle.Idle
            ? HeatPalette.Stops[0].Color
            : darkTheme ? HeatPalette.Sample(Math.Max(heat, 0.08)) : OrbTokens.Light.TierLabel(Math.Max(heat, 0.08));
        TitleBrush = MediaColors.Frozen(titleColor.ToColor());
        ContextText = DisplayText.AgentContext(snapshot, loc);
        HeroAccessibleName = DisplayText.Accessibility(value, TitleTheme.Text(title, loc), loc);
        var money = LiveUnit == LiveUnit.Cost ? Cost?.Live(snapshot) : null;
        HeroIsMoney = money is not null;
        HeroAtLeast = money?.AtLeast ?? false;
        HeroMuted = money?.Unknown ?? false;
        if (money is not null)
        {
            // The money unit (DESIGN 9): the billable live cost rate; heat and title keep following tokens.
            ValueText = money.Number;
            UnitText = money.Unit;
            HeroAccessibleName = Cost!.LiveAccessibility(money, TitleTheme.Text(title, loc));
        }

        UpdateTodayCost(snapshot, loc);

        IsLoading = snapshot.State.Kind == MonitorStateKind.Starting;
        LoadingProgress = Math.Clamp(snapshot.State.Progress, 0, 1);
        Skydive = snapshot.Skydive is { } activity ? SkydiveText.From(activity, loc) : null;
        SkydiveCostLabel = loc[Cost?.Billable.Contains(SourceKind.Codex) == true && SkydiveSettings.SkydiveUsdPerThousand > 0
            ? "win.skydive.included" : "win.skydive.cost"];
        SkydiveEstimate = snapshot.Skydive?.Today is { ActiveSeconds: > 0 } day
            ? SkydiveText.Estimate(day, SkydiveSettings, loc, Cost) : null;
        IsNoSources = snapshot.State.Kind == MonitorStateKind.NoSources && Skydive is null;
        IsRunning = snapshot.State.Kind == MonitorStateKind.Running || Skydive is not null;
        HasEstimate = snapshot.LiveEstimatedShare > 0.001 || snapshot.History.Count > 0 && snapshot.History[^1].Estimated.ValueFor(metric) > 0.05;

        UpdateSources(snapshot, metric, loc, unit, darkTheme);
        UpdateHosts(snapshot, metric, loc, unit, darkTheme);
        _lastAgents = snapshot.Agents;
        _lastMetric = metric;
        _lastLoc = loc;
        RefreshAgents();

        var today = snapshot.Today;
        OutputText = SpeedFormat.Tokens(today.Output);
        InputText = SpeedFormat.Tokens(today.Input);
        RequestsText = today.Requests.ToString("N0", loc.Culture);
        AverageText = snapshot.AverageToday is { } average ? $"{SpeedFormat.Speed(average)} {unit}" : "—";
        var peak = snapshot.PeakToday.ValueFor(metric);
        PeakText = $"{SpeedFormat.Speed(peak)} {unit}";
        PeakTimeText = snapshot.PeakTodayAt is { } at && peak > 0
            ? at.ToLocalTime().ToString("t", loc.Culture)
            : string.Empty;

        var warnings = snapshot.Warnings.Select(w => DisplayText.Warning(w, loc)).Where(t => !string.IsNullOrEmpty(t)).ToArray();
        var warning = string.Join(Environment.NewLine, warnings);
        if (Set(ref _warningText, warning, nameof(WarningText)))
        {
            OnPropertyChanged(nameof(HasWarning));
        }
    }

    private void UpdateSources(SpeedSnapshot snapshot, SpeedMetric metric, Localizer loc, string unit, bool dark)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        UpdateQuotaInk(dark);
        foreach (var row in Sources)
        {
            row.Name = loc[DisplayText.SourceKey(row.Kind)];
            row.Skydive = row.Kind == SourceKind.Codex ? Skydive : null;
            var status = snapshot.Sources.FirstOrDefault(s => s.Kind == row.Kind);
            var quotaOn = QuotaSettings.IsOn(row.Kind);
            var quotaListed = quotaOn && Quota.ListsSource(row.Kind, now);
            if (status is null)
            {
                row.LiveKind = LiveValueKind.Dash;
                row.LiveAccessibleName = loc["phase.idle"];
                // Listed for its quota alone (DESIGN 4): today's values at 0, the cost too, like every other row.
                row.TodayText = !quotaListed ? string.Empty
                    : Cost is { } zeroCost ? $"{SpeedFormat.Tokens(0)} · {zeroCost.TallyText(CostTally.Zero, 0)}"
                    : SpeedFormat.Tokens(0);
                row.Status = string.Empty;
                row.IsDimmed = false;
                row.ShowSettingsLink = false;
                row.IsListed = quotaListed;
                var spokenQuota = UpdateQuota(row, quotaOn, now, loc, dark);
                row.AccessibleName = spokenQuota.Length > 0 ? $"{row.Name}, {spokenQuota}" : row.Name;
                continue;
            }

            row.IsListed = SourceDetection.ProducedToday(status) || quotaListed || row.Skydive is not null;

            var live = status.Live.ValueFor(metric);
            if (DisplayText.IsNegligibleSpeed(live))
            {
                row.LiveKind = LiveValueKind.Dash;
                row.LiveAccessibleName = loc["phase.idle"];
            }
            else
            {
                row.LiveText = $"{SpeedFormat.Speed(live)} {unit}";
                row.LiveKind = LiveValueKind.Number;
                row.LiveAccessibleName = row.LiveText;
            }

            var costText = string.Empty;
            var costSpoken = string.Empty;
            if (Cost is { } cost)
            {
                (costText, costSpoken) = SourceCost.Today(status, cost);
                if (LiveUnit == LiveUnit.Cost)
                {
                    if (SourceCost.Live(status, cost) is { } money)
                    {
                        row.LiveText = $"{money.NumberText} {money.Unit}";
                        row.LiveKind = LiveValueKind.Number;
                        row.LiveAccessibleName = money.SpokenAmount;
                    }
                    else
                    {
                        row.LiveKind = LiveValueKind.Dash;
                        row.LiveAccessibleName = loc["phase.idle"];
                    }
                }
            }

            row.TodayText = costText.Length > 0
                ? $"{SpeedFormat.Tokens(status.Today.Output)} · {costText}"
                : SpeedFormat.Tokens(status.Today.Output);
            if (!status.Enabled && row.Skydive is null)
            {
                row.Status = loc["source.disabled"];
                row.IsDimmed = true;
                row.ShowSettingsLink = true;
            }
            else if (!status.Available && row.Skydive is null)
            {
                row.Status = loc["source.notFound"];
                row.IsDimmed = true;
                row.ShowSettingsLink = true;
            }
            else
            {
                row.Status = string.Empty;
                row.IsDimmed = false;
                row.ShowSettingsLink = false;
            }

            var quotaSpoken = UpdateQuota(row, quotaOn, now, loc, dark);
            var quotaPart = quotaSpoken.Length > 0 ? ", " + quotaSpoken : string.Empty;
            row.AccessibleName = row.IsDimmed
                ? $"{row.Name}, {row.Status}"
                : costSpoken.Length > 0
                    ? $"{row.Name}, {loc["today.output"]} {SpeedFormat.Tokens(status.Today.Output)}, {loc["today.cost"]} {costSpoken}{quotaPart}, {row.LiveAccessibleName}"
                    : $"{row.Name}, {loc["today.output"]} {row.TodayText}{quotaPart}, {row.LiveAccessibleName}";
        }

        HasListedSources = Skydive is not null || Sources.Any(r => r.IsListed);
    }

    /// <summary>
    /// The row's quota lines (DESIGN 4, Quota lines) and the Claude Code invitation; returns the windows as spoken after
    /// the row's cost, empty without any.
    /// </summary>
    private string UpdateQuota(SourceRow row, bool quotaOn, long now, Localizer loc, bool dark)
    {
        IReadOnlyList<QuotaLine> lines = quotaOn && Quota.Of(row.Kind) is { HasWindows: true } snapshot
            ? QuotaLines.Of(snapshot, now, loc, null, new QuotaEstimateSource(Quota, Cost))
            : [];
        QuotaLineRow.Sync(row.QuotaLines, lines, row.DotBrush, dark, HighContrast);
        var invitation = row.Kind == SourceKind.ClaudeCode && !QuotaSettings.ClaudeCli && !QuotaSettings.CliInviteDismissed && row.IsListed
            && lines.Count == 0;
        row.SetBelow(lines.Count > 0, invitation);
        return lines.Count > 0 ? QuotaLines.Spoken(lines, loc) : string.Empty;
    }

    /// <summary>The quotas the Sources rows show (QUOTAS); set by the app before an update.</summary>
    public QuotaState Quota { get; set; } = QuotaState.Empty;

    /// <summary>The quota switches and the invitation's state (DESIGN 5).</summary>
    public QuotaSettings QuotaSettings { get; set; } = QuotaSettings.Default;

    /// <summary>Windows high contrast: quota fills and pace marks in the text color.</summary>
    public bool HighContrast { get; set; }

    /// <summary>The widths the Sources section's quota lines share.</summary>
    public QuotaColumns QuotaColumns { get; } = new();

    /// <summary>The bars' track: the label color at 8 % (dark 12 %); high contrast the disabled-text color.</summary>
    public Brush QuotaTrack { get => _quotaTrack; private set => Set(ref _quotaTrack, value); }

    public double QuotaTrackOpacity { get => _quotaTrackOpacity; private set => Set(ref _quotaTrackOpacity, value); }

    /// <summary>The pace mark: the label color at 35 %; high contrast the text color.</summary>
    public Brush QuotaTick { get => _quotaTick; private set => Set(ref _quotaTick, value); }

    public double QuotaTickOpacity { get => _quotaTickOpacity; private set => Set(ref _quotaTickOpacity, value); }

    private void UpdateQuotaInk(bool dark)
    {
        var label = System.Windows.Application.Current?.TryFindResource("TextFillColorPrimaryBrush") as Brush ?? Brushes.Gray;
        QuotaTrack = HighContrast ? System.Windows.SystemColors.GrayTextBrush : label;
        QuotaTrackOpacity = HighContrast ? 1 : dark ? 0.12 : 0.08;
        QuotaTick = HighContrast ? System.Windows.SystemColors.WindowTextBrush : label;
        QuotaTickOpacity = HighContrast ? 1 : 0.35;
    }

    private void UpdateTodayCost(SpeedSnapshot snapshot, Localizer loc)
    {
        if (Cost is not { } cost)
        {
            return;
        }

        CurrencyCode = cost.Currency.Code;
        var summary = TodayCostSummary.From(snapshot, cost);
        TodayCostText = summary.AmountText;
        TodayCostAccessibleName = $"{loc["today.cost"]} ({loc["cost.apiEquivalent"]}) {summary.Spoken}";
        var rows = summary.Parts
            .Select(p =>
            {
                var name = loc[DisplayText.SourceKey(p.Source)];
                return new TodayCostRow(Sources.First(r => r.Kind == p.Source).DotBrush, name, p.AmountText, p.Share,
                    $"{name}, {cost.SpokenTally(p.Cost, p.Requests)}");
            })
            .ToList();
        if (!rows.SequenceEqual(TodayCostRows))
        {
            TodayCostRows = rows;
        }

        TodayCostUnpriced = summary.UnpricedText;
        TodayCostExcluded = summary.ExcludedText;
        TodayCostRateLine = summary.RateLine;
    }

    private void RefreshAgents()
    {
        if (_lastLoc is { } loc)
        {
            UpdateAgents(_lastAgents, _lastMetric, loc);
        }
    }

    private void UpdateAgents(IReadOnlyList<AgentStatus> agents, SpeedMetric metric, Localizer loc)
    {
        var list = AgentList.Arrange(agents);
        var showAll = _agentsExpanded || _holdAllAgents;
        var rows = list.For(showAll).Rows;
        while (Agents.Count > rows.Count)
        {
            Agents.RemoveAt(Agents.Count - 1);
        }

        while (Agents.Count < rows.Count)
        {
            Agents.Add(new AgentRow());
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var agent = rows[i].Agent;
            var row = Agents[i];
            var source = loc[DisplayText.SourceKey(agent.Source)];
            row.Project = string.IsNullOrWhiteSpace(agent.Project) ? source : agent.Project;
            var detail = string.IsNullOrWhiteSpace(agent.Model) ? source : $"{source} · {agent.Model}";
            detail = agent.IsSubagent ? $"{loc["agents.subagent"]} · {detail}" : detail;
            var looping = WorkText.Looping(agent.Work, loc);
            row.IsLooping = looping is not null;

            // The row's former tooltip lines are its score card's facts: the host, effort and speed, a top rung's detail, traffic.
            var facts = new List<string>();
            var hostName = RemoteHostName(agent);
            row.HostName = hostName ?? string.Empty;
            if (hostName is not null)
            {
                facts.Add(loc.Format("remote.card.host", hostName));
            }

            var capsule = EffortCapsule.Of(agent);
            row.Capsule = capsule;
            if (capsule.IsKnown)
            {
                facts.AddRange(capsule.TooltipLines(loc));
            }

            if (AgentTraffic(agent.Id) is { } traffic)
            {
                // DESIGN 10: the agent's attributed download today ends its secondary line; the card's facts have both directions.
                var text = new TrafficText(loc, _trafficBits);
                row.Detail = detail;
                row.DetailSuffix = $" · ↓ {Core.Traffic.TrafficFormat.Total(traffic.Rx)}";
                facts.Add(loc.Format("traffic.agent.tooltip", text.Pair(traffic)));
            }
            else
            {
                row.Detail = detail;
                row.DetailSuffix = string.Empty;
            }

            var intelligence = AgentIntelligenceCell.Of(agent, loc);
            row.IntelligenceText = intelligence.Text;
            row.IntelligenceForm = intelligence.Form;
            row.IntelligenceShown = intelligence.Shown;
            row.IntelligenceProvisional = intelligence.Provisional;
            row.IntelligenceAccessibleName = intelligence.Spoken;
            row.CardKey = agent.Id;
            var card = PerfCard.Build(PerfCardSubject.Of(agent, facts), loc);
            row.Card = card;
            row.CardDescription = card.Description;

            row.Phase = agent.Phase;
            row.Color = HeatPalette.SourceColor(agent.Source).ToColor();
            var live = agent.Live.ValueFor(metric);
            var phase = loc[DisplayText.PhaseKey(agent.Phase)];
            if (DisplayText.IsNegligibleSpeed(live))
            {
                row.LiveKind = agent.Phase == AgentPhase.Tools ? LiveValueKind.Waiting : LiveValueKind.Dash;
                row.LiveAccessibleName = phase;
            }
            else
            {
                row.LiveText = SpeedFormat.Speed(live);
                row.LiveKind = LiveValueKind.Number;
                row.LiveAccessibleName = $"{row.LiveText} {loc["unit.tokS"]}";
            }

            row.Indent = new Thickness(rows[i].Indent * TreeConnectors.LevelWidth, 0, 0, 0);
            row.Guides = rows[i].Guides;
            var detailSpoken = hostName is null ? $"{row.Detail}{row.DetailSuffix}" : $"{row.Detail}, {loc.Format("remote.a11y.onHost", hostName)}{row.DetailSuffix}";
            var accessible = row.LiveKind == LiveValueKind.Number
                ? string.Create(CultureInfo.InvariantCulture, $"{row.Project}, {detailSpoken}, {phase}, {row.LiveAccessibleName}")
                : string.Create(CultureInfo.InvariantCulture, $"{row.Project}, {detailSpoken}, {phase}");
            accessible = intelligence.Spoken.Length > 0 ? $"{accessible}, {intelligence.Spoken}" : accessible;
            accessible = capsule.IsKnown ? $"{accessible}, {capsule.AccessibilityText(loc)}" : accessible;
            row.AccessibleName = looping is null ? accessible : $"{accessible}, {looping}";
        }

        IntelligenceWidth = IntelligenceColumnMeasure.Width(loc.LanguageCode, loc["intel.glyph"]);
        var deepest = rows.Count == 0 ? 0 : rows.Max(r => r.Indent);
        var nameRoom = NameRoom(deepest * TreeConnectors.LevelWidth, IntelligenceWidth);
        ConfiguredMark = loc["mode.configured.mark"];
        CapsuleColumn = EffortCapsuleColumn.For(Agents.Select(r => r.Capsule), nameRoom, CapsuleWordMeasure.For(loc.LanguageCode),
            CapsuleWordMeasure.Mark(ConfiguredMark, loc.LanguageCode));
        LanguageCode = loc.LanguageCode;

        HasAgents = rows.Count > 0;
        CanToggleAgents = list.CanExpand;
        AgentsToggleText = _agentsExpanded ? loc["agents.collapse"] : DisplayText.ExpandAgents(list.Collapsed.Hidden, loc);
        AgentsToggleAccessibleName = _agentsExpanded ? AgentsToggleText : DisplayText.ExpandAgentsAccessibility(list.Total, loc);
        CollapsedAgentCount = list.Collapsed.Rows.Count;
        AgentsViewportHeight = list.ViewportHeightFor(showAll, AgentRowHeight);
        CollapsedAgentsHeight = list.ViewportHeightFor(expanded: false, AgentRowHeight);
        AgentsScroll = showAll && list.ExpandedScrolls;
        AgentsUpdated?.Invoke(this, EventArgs.Empty);
    }
}
