using System.Collections.Immutable;
using AgentSpeed.Core;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Estimate;
using AgentSpeed.Core.Quota.Network;
using AgentSpeed.Core.Quota.Routes;
using AgentSpeed.Core.Remote;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Quota;

/// <summary>
/// The quotas as the surfaces show them: each switched-on source's snapshot, the sources whose app runs and is signed
/// in (the 額度 card, QUOTAS 6), and the Claude CLI bridge's status. Immutable.
/// </summary>
public sealed record QuotaState
{
    public static QuotaState Empty { get; } = new();

    /// <summary>The latest snapshot of each source whose quota switch is on (windows may be empty).</summary>
    public ImmutableDictionary<SourceKind, QuotaSnapshot> Snapshots { get; init; } = ImmutableDictionary<SourceKind, QuotaSnapshot>.Empty;

    /// <summary>The sources whose app runs and is signed in.</summary>
    public ImmutableHashSet<SourceKind> Active { get; init; } = [];

    public ClaudeCliBridgeStatus CliStatus { get; init; } = ClaudeCliBridgeStatus.Off;

    /// <summary>When the quota file was written last (Settings' <c>settings.quota.cli.ok</c>).</summary>
    public DateTimeOffset? CliFileTime { get; init; }

    /// <summary>Each phase 2 route's status line (QUOTAS 9; DESIGN 5, <i>額度, phase 2</i>), while its switch is on.</summary>
    public ImmutableDictionary<QuotaRoute, QuotaRouteStatus> RouteStatuses { get; init; } = ImmutableDictionary<QuotaRoute, QuotaRouteStatus>.Empty;

    /// <summary>A ZCode key is in the secret store (never the key itself).</summary>
    public bool ZcodeKeySaved { get; init; }

    /// <summary>Every remote host's quota lines and bridge state (REMOTE 11.1), by host id.</summary>
    public ImmutableDictionary<string, HostQuotaState> Hosts { get; init; } = ImmutableDictionary<string, HostQuotaState>.Empty;

    /// <summary>Each shown window's estimate (QUOTAS 10.7, 10.8): this computer's sources and every host's, by window.</summary>
    public ImmutableDictionary<QuotaEstimateKey, QuotaWindowEstimate> Estimates { get; init; } = ImmutableDictionary<QuotaEstimateKey, QuotaWindowEstimate>.Empty;

    /// <summary>The estimate of a source's window on this computer (<paramref name="hostId"/> null) or on a host.</summary>
    public QuotaWindowEstimate? EstimateOf(SourceKind source, QuotaWindow window, string? hostId = null) =>
        Estimates.GetValueOrDefault(new QuotaEstimateKey(hostId, source, EstimateNames.WindowId(window)));

    public QuotaRouteStatus? StatusOf(QuotaRoute route) => RouteStatuses.TryGetValue(route, out var status) ? status : null;

    public HostQuotaState HostOf(string hostId) => Hosts.GetValueOrDefault(hostId) ?? HostQuotaState.Empty;

    public QuotaSnapshot? Of(SourceKind source) => Snapshots.GetValueOrDefault(source);

    /// <summary>The source's quota has a window to show.</summary>
    public bool HasWindows(SourceKind source) => Of(source) is { HasWindows: true };

    /// <summary>A quota observed within the last 24 hours lists its source on the dashboard (DESIGN 4).</summary>
    public bool ListsSource(SourceKind source, long nowMs) => Of(source) is { HasWindows: true } s && nowMs - s.ObservedMs <= 24 * 3_600_000L;

    /// <summary>
    /// The 額度 card's sources among <paramref name="sources"/>, in source order: active with at least one window. Qoder's
    /// one account shows once, under the first Qoder source that runs.
    /// </summary>
    public IReadOnlyList<QuotaSnapshot> CardSources(IEnumerable<SourceKind> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var shown = new List<QuotaSnapshot>();
        foreach (var source in sources.Distinct().Order().Where(s => Active.Contains(s) && HasWindows(s)))
        {
            if (source != SourceKind.QoderCli || shown.All(s => s.Source != SourceKind.Qoder))
            {
                shown.Add(Snapshots[source]);
            }
        }

        return shown;
    }

    /// <summary>
    /// The 額度 card's items for an orb (DESIGN 13 <i>Host quotas</i>): this computer's first while the orb tracks it, then
    /// each tracked, connected host's sources whose agent runs and is signed in there, in settings order.
    /// </summary>
    /// <param name="hosts">The hosts in settings order, with their display names.</param>
    public IReadOnlyList<QuotaCardItem> CardItems(Func<SourceKind, bool> tracked, Func<string, bool> trackedHost,
        IReadOnlyList<(string Id, string Name)> hosts, IReadOnlySet<string> connected)
    {
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(trackedHost);
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(connected);
        var items = new List<QuotaCardItem>();
        if (trackedHost(RemoteHost.LocalId))
        {
            items.AddRange(CardSources(Active.Where(tracked)).Select(s => new QuotaCardItem(s)));
        }

        foreach (var (id, name) in hosts)
        {
            if (!trackedHost(id) || !connected.Contains(id) || !Hosts.TryGetValue(id, out var host))
            {
                continue;
            }

            foreach (var source in Settings.QuotaSettings.Sources)
            {
                if (tracked(source) && host.Reports.TryGetValue(source, out var report) && report.Running && report.SignedIn && report.Snapshot.HasWindows)
                {
                    items.Add(new QuotaCardItem(report.Snapshot, id, name));
                }
            }
        }

        return items;
    }

    /// <summary>A host's quota lines in Dashboard → Hosts: every source with windows observed within a day, in source order.</summary>
    public IReadOnlyList<QuotaSnapshot> HostSnapshots(string hostId, long nowMs) =>
        Hosts.TryGetValue(hostId, out var host)
            ? [.. Settings.QuotaSettings.Sources.Select(s => host.Reports.GetValueOrDefault(s)?.Snapshot)
                .OfType<QuotaSnapshot>().Where(s => s.HasWindows && nowMs - s.ObservedMs <= 24 * 3_600_000L)]
            : [];

    public bool Equals(QuotaState? other) =>
        other is not null && CliStatus == other.CliStatus && CliFileTime == other.CliFileTime && Active.SetEquals(other.Active)
        && ZcodeKeySaved == other.ZcodeKeySaved
        && Snapshots.Count == other.Snapshots.Count && Snapshots.All(p => other.Snapshots.TryGetValue(p.Key, out var o) && p.Value.Equals(o))
        && RouteStatuses.Count == other.RouteStatuses.Count && RouteStatuses.All(p => other.RouteStatuses.TryGetValue(p.Key, out var o) && p.Value == o)
        && Hosts.Count == other.Hosts.Count && Hosts.All(p => other.Hosts.TryGetValue(p.Key, out var o) && p.Value.Equals(o))
        && Estimates.Count == other.Estimates.Count && Estimates.All(p => other.Estimates.TryGetValue(p.Key, out var o) && p.Value == o);

    public override int GetHashCode() => HashCode.Combine(CliStatus, Snapshots.Count, Active.Count, Hosts.Count);
}

/// <summary>A window of a source on this computer (<see cref="HostId"/> null) or on a remote host; <see cref="WindowId"/> is <c>kind:name:minutes</c>.</summary>
public readonly record struct QuotaEstimateKey(string? HostId, SourceKind Source, string WindowId);

/// <summary>One remote host's quotas (REMOTE 11.1): each source's last <c>quota</c> line and the Claude Code bridge's state.</summary>
public sealed record HostQuotaState
{
    public static HostQuotaState Empty { get; } = new();

    public ImmutableDictionary<SourceKind, RemoteQuotaReport> Reports { get; init; } = ImmutableDictionary<SourceKind, RemoteQuotaReport>.Empty;

    public RemoteQuotaBridge? Bridge { get; init; }

    public bool Equals(HostQuotaState? other) =>
        other is not null && Equals(Bridge, other.Bridge) && Reports.Count == other.Reports.Count
        && Reports.All(p => other.Reports.TryGetValue(p.Key, out var o) && p.Value.Equals(o));

    public override int GetHashCode() => HashCode.Combine(Reports.Count, Bridge);
}

/// <summary>A source of the 額度 card: this computer's (no host) or a remote host's, whose header reads <c>&lt;source&gt; · &lt;host&gt;</c>.</summary>
public sealed record QuotaCardItem(QuotaSnapshot Snapshot, string? HostId = null, string? HostName = null)
{
    public SourceKind Source => Snapshot.Source;

    /// <summary>Distinct for the same source on several hosts.</summary>
    public string Key => HostId is null ? Source.ToString() : Source + "@" + HostId;
}

/// <summary>How a bar's fill reads (DESIGN 4, 2a.6): the source color, amber from 80 %, red from 95 % (the percent too).</summary>
public enum QuotaTone
{
    Normal,
    Warning,
    Critical,
}

/// <summary>
/// One window line of the dashboard's Sources row or the orb's 額度 card, every text ready. While the window has an estimate
/// (QUOTAS 10.7, 10.8) the percent, bar and resets are the live ones and the amount, cap and details follow it.
/// </summary>
/// <param name="Bar">The bar's fill, 0…1.</param>
/// <param name="Pace">The pace mark, 0…1; null while the reset is unknown or passed.</param>
/// <param name="ResetLong">The dashboard's reset text; empty while unknown or passed.</param>
/// <param name="ResetShort">The orb card's reset text; empty while unknown or passed.</param>
/// <param name="Age">` · ` and <c>quota.age</c> while the window's time (QUOTAS 2) is over an hour ago; empty otherwise.</param>
/// <param name="Tooltip"><c>quota.updated</c> with the window's time, then <c>quota.pace</c> on its own line while known.</param>
/// <param name="Spoken">The window as the dashboard row speaks it: with its amount and cap and, while extrapolated, the estimated note.</param>
public sealed record QuotaLine(string Label, int Percent, double Bar, QuotaTone Tone, double? Pace, string ResetLong, string ResetShort, string Age,
    string Tooltip, string Spoken, bool Passed)
{
    public string PercentText => QuotaText.Percent(Percent);

    /// <summary>The percent is extrapolated (QUOTAS 10.7): a leading <c>≈</c>.</summary>
    public bool Estimated { get; init; }

    /// <summary>The dashboard's used amount (DESIGN 4 <i>Amount</i>); empty with no spend and no cap.</summary>
    public string Amount { get; init; } = string.Empty;

    /// <summary><c> / ≈5,742</c> or <c> / ≥737</c> after the amount, in tertiary; empty without a cap.</summary>
    public string AmountCap { get; init; } = string.Empty;

    /// <summary>The window as the 額度 card speaks it: without amounts, with the estimated note while extrapolated.</summary>
    public string CardSpoken { get; init; } = string.Empty;

    /// <summary>The estimate's tooltip lines, in secondary text under a hairline (DESIGN 4 <i>Tooltip</i>); empty without one.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary><c>quota.estimate.note</c>, last in the tooltip in tertiary; empty without an estimate.</summary>
    public string Note { get; init; } = string.Empty;

    public bool HasEstimate => Note.Length > 0;

    public static QuotaTone ToneOf(int percent) => percent >= 95 ? QuotaTone.Critical : percent >= 80 ? QuotaTone.Warning : QuotaTone.Normal;
}

/// <summary>Builds the window lines of a snapshot at a moment (QUOTAS 2, 7, 10.7, 10.8; DESIGN 4).</summary>
public static class QuotaLines
{
    /// <param name="estimates">Where the windows' estimates come from; without them every line shows the vendor's values alone.</param>
    public static IReadOnlyList<QuotaLine> Of(QuotaSnapshot snapshot, long nowMs, Localizer loc, TimeZoneInfo? zone = null,
        QuotaEstimateSource? estimates = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(loc);
        var snapshotAge = Age(snapshot.ObservedMs, nowMs, loc);
        var snapshotUpdated = QuotaText.Updated(snapshot.ObservedMs, nowMs, loc, zone);
        var shown = QuotaWindows.Shown(snapshot, nowMs, QuotaText.Labels(loc));
        var cost = estimates?.Cost;
        var note = loc["quota.estimate.note"];
        var lines = new QuotaLine[shown.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var vendor = shown[i];
            var time = snapshot.TimeOf(vendor.Window);
            var (age, updated) = time == snapshot.ObservedMs
                ? (snapshotAge, snapshotUpdated)
                : (Age(time, nowMs, loc), QuotaText.Updated(time, nowMs, loc, zone));
            var estimate = estimates?.Of(snapshot.Source, vendor, nowMs);
            var w = estimate is null ? vendor : QuotaEstimateText.Live(vendor, estimate);
            var pace = w.ResetsAtMs is not { } next ? null
                : QuotaWindows.Pace(next == w.Window.ResetsAtMs ? w.Window : w.Window with { ResetsAtMs = next }, nowMs);
            var tooltip = pace is { } p ? updated + "\n" + QuotaText.Pace(p, loc) : updated;
            var spoken = QuotaText.Spoken(w, nowMs, loc, zone);
            var (amount, cap) = QuotaEstimateText.Amount(estimate, cost, loc);
            if (i == 0 && snapshot.AvailablePoints is not null)
            {
                amount = QuotaText.Points(snapshot, loc);
                tooltip += "\n" + amount;
                spoken += loc["list.separator"] + amount;
            }

            lines[i] = new QuotaLine(w.Label, w.Percent, w.Bar / 100, QuotaLine.ToneOf(w.Percent), pace,
                w.ResetsAtMs is { } reset ? QuotaText.ResetLong(reset, nowMs, loc, zone) : string.Empty,
                w.ResetsAtMs is { } r ? QuotaText.ResetShort(r, nowMs, loc, zone) : string.Empty,
                age, tooltip, spoken + QuotaEstimateText.SpokenTail(estimate, cost, loc, withAmount: true), vendor.Passed)
            {
                Estimated = estimate?.Estimated == true,
                Amount = amount,
                AmountCap = cap,
                CardSpoken = spoken + QuotaEstimateText.SpokenTail(estimate, cost, loc, withAmount: false),
                Details = estimate is null ? [] : QuotaEstimateText.Details(estimate, cost, loc),
                Note = estimate is null ? string.Empty : note,
            };
        }

        return lines;
    }

    /// <summary>The windows spoken after a row's cost, joined by <c>list.separator</c>; empty without windows.</summary>
    public static string Spoken(IReadOnlyList<QuotaLine> lines, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(loc);
        return string.Join(loc["list.separator"], lines.Select(l => l.Spoken));
    }

    private static string Age(long timeMs, long nowMs, Localizer loc) => QuotaText.Age(timeMs, nowMs, loc) is { } text ? " · " + text : string.Empty;
}
