namespace AgentSpeed.Core.Quota.Estimate;

/// <summary>
/// One counted response for the ledger (QUOTAS 10.3): <paramref name="Model"/> is the price-table id, a null cost is
/// unpriced, <paramref name="Tokens"/> the input + output tokens. <paramref name="Provider"/> is Codex's
/// <c>model_provider</c>; <paramref name="CloudRoute"/> marks a Claude model id in a Bedrock or Vertex form.
/// <paramref name="Host"/> is the remote host the response came from, null on this computer. <paramref name="Requests"/>
/// counts the responses a row of the history's per-minute sums stands for. <paramref name="Counts"/> are the token counts of
/// QUOTAS 10.3, null when recorded without them (unmeasured); <paramref name="PublicModel"/> says <paramref name="Model"/>
/// is an id of the price table rather than a logged name, which is never sent.
/// </summary>
public sealed record EstimateResponse(
    SourceKind Source, string? File, long? StartMs, long EndMs, string Model, long? CostMicroUsd, long Tokens,
    string? Provider = null, bool CloudRoute = false, string? Host = null, long Requests = 1, QuotaTokenCounts? Counts = null,
    bool PublicModel = true);

/// <summary>A Codex token count line with rate limits (QUOTAS 3): its file, time, windows and raw <c>plan_type</c>.</summary>
public sealed record CodexTokenLine(string File, long Ts, IReadOnlyList<QuotaWindow> Windows, string? PlanType)
{
    /// <summary>
    /// The window that stands for the account of a line's <paramref name="windows"/> (QUOTAS 3 <i>Several accounts</i>): the longest,
    /// the first of two equal ones; an account has one such window at a time.
    /// </summary>
    internal static QuotaWindow Longest(IReadOnlyList<QuotaWindow> windows) => windows.MaxBy(w => w.Minutes ?? 0)!;

    /// <summary>Two such windows are one: of the same kind and length, with resets within 2 minutes or both unknown.</summary>
    internal static bool SameWindow(QuotaWindow a, QuotaWindow b) => a.Kind == b.Kind && a.Minutes == b.Minutes
        && (a.ResetsAtMs is { } x && b.ResetsAtMs is { } y ? Math.Abs(x - y) <= EstimateLimits.InstanceJoinMs : a.ResetsAtMs is null && b.ResetsAtMs is null);
}

/// <summary>
/// The account that created a rollout (QUOTAS 10.1 <i>Codex history</i>): its key, and the time of the rollout's first usable token
/// count line, the only one that is certain to be that account's.
/// </summary>
public readonly record struct CodexCreator(string Key, long FirstMs);

/// <summary>An entry of a source's key timeline (QUOTAS 10.1).</summary>
public readonly record struct KeyEntry(long At, string Key, string? Plan, string? Tier);

/// <summary>A Claude CLI profile seen at <paramref name="At"/>: its account key, its organization's Desktop key, plan and tier (cleaned).</summary>
public sealed record ClaudeProfile(long At, string Key, string OrgKey, string? Plan, string? Tier);

/// <summary>A quota snapshot of this computer; a Claude Desktop one carries its organization's Desktop key.</summary>
public sealed record EstimateSnapshot(SourceKind Source, long ObservedMs, IReadOnlyList<QuotaWindow> Windows, string? DesktopOrgKey = null);

/// <summary>A host's quota line (REMOTE 11.1) with the account key, plan and tier it sent (null from older relays).</summary>
public sealed record HostSnapshot(string Host, SourceKind Source, long ObservedMs, IReadOnlyList<QuotaWindow> Windows, string? Account, string? Plan, string? Tier);

/// <summary>Everything the estimate is built from (QUOTAS 10.1–10.4).</summary>
public sealed class EstimateInput
{
    public List<EstimateResponse> Responses { get; } = [];

    public List<CodexTokenLine> CodexLines { get; } = [];

    /// <summary>
    /// Codex has several homes, so several accounts may be at work (QUOTAS 3). With one, all windows of a line link, and neither
    /// <see cref="CodexCreators"/> nor <see cref="CodexHomes"/> counts.
    /// </summary>
    public bool SeveralCodexHomes { get; set; }

    /// <summary>The creator of each rollout that names one, by file.</summary>
    public Dictionary<string, CodexCreator> CodexCreators { get; } = new(StringComparer.Ordinal);

    /// <summary>The sign-ins of Orca's account homes.</summary>
    public CodexHomeKeys CodexHomes { get; set; } = CodexHomeKeys.None;

    /// <summary>Codex sign-in keys as they changed (<c>auth.json</c> <c>tokens.account_id</c>).</summary>
    public List<(long At, string Key)> CodexKeys { get; } = [];

    public List<ClaudeProfile> ClaudeProfiles { get; } = [];

    public List<EstimateSnapshot> Snapshots { get; } = [];

    public List<HostSnapshot> HostSnapshots { get; } = [];

    public EstimateStoreData? Stored { get; set; }
}
