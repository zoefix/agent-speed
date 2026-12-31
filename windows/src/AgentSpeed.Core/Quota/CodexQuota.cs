using System.Text.Json;

namespace AgentSpeed.Core.Quota;

/// <summary>One of <c>rate_limits.primary</c> / <c>.secondary</c> as written, before the line's time is known.</summary>
internal readonly record struct CodexRateSlot(double? UsedPercent, double? WindowMinutes, double? ResetsAt, double? ResetsInSeconds);

/// <summary>The <c>payload.rate_limits</c> object of a Codex <c>token_count</c> line (QUOTAS 3).</summary>
internal sealed class CodexRateLimits
{
    /// <summary><c>limit_id</c> is <c>"codex"</c>, null or absent; other buckets (<c>premium</c>) are ignored.</summary>
    public bool Counts { get; private init; } = true;

    public CodexRateSlot? Primary { get; private init; }

    public CodexRateSlot? Secondary { get; private init; }

    /// <summary><c>plan_type</c> when it is a string (QUOTAS 10.2); cleaned by the estimate.</summary>
    public string? PlanType { get; private init; }

    /// <summary>Reads the value at the reader's current token; null when it is not an object.</summary>
    public static CodexRateLimits? Read(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.TrySkip();
            return null;
        }

        var counts = true;
        CodexRateSlot? primary = null, secondary = null;
        string? plan = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("limit_id"u8))
            {
                reader.Read();
                counts = reader.TokenType == JsonTokenType.Null
                    || (reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("codex"u8));
                reader.TrySkip();
            }
            else if (reader.ValueTextEquals("primary"u8))
            {
                reader.Read();
                primary = ReadSlot(ref reader);
            }
            else if (reader.ValueTextEquals("secondary"u8))
            {
                reader.Read();
                secondary = ReadSlot(ref reader);
            }
            else if (reader.ValueTextEquals("plan_type"u8))
            {
                reader.Read();
                plan = reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length <= 64 ? reader.GetString() : null;
                reader.TrySkip();
            }
            else
            {
                reader.Read();
                reader.TrySkip();
            }
        }

        return new CodexRateLimits { Counts = counts, Primary = primary, Secondary = secondary, PlanType = plan };
    }

    private static CodexRateSlot? ReadSlot(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.TrySkip();
            return null;
        }

        double? used = null, minutes = null, resetsAt = null, resetsIn = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            ref double? target = ref used;
            var known = true;
            if (reader.ValueTextEquals("used_percent"u8))
            {
                target = ref used;
            }
            else if (reader.ValueTextEquals("window_minutes"u8))
            {
                target = ref minutes;
            }
            else if (reader.ValueTextEquals("resets_at"u8))
            {
                target = ref resetsAt;
            }
            else if (reader.ValueTextEquals("resets_in_seconds"u8))
            {
                target = ref resetsIn;
            }
            else
            {
                known = false;
            }

            reader.Read();
            if (known && reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value) && double.IsFinite(value))
            {
                target = value;
            }
            else
            {
                reader.TrySkip();
            }
        }

        return new CodexRateSlot(used, minutes, resetsAt, resetsIn);
    }

    /// <summary>
    /// The windows of a line written at <paramref name="timestampMs"/>: each slot with a numeric percent and a length above
    /// 0 minutes, by length (290–310 → 5 h, 10000–10160 → 7 d, else other); of two of the same kind the first stays.
    /// </summary>
    public IReadOnlyList<QuotaWindow> Windows(long timestampMs)
    {
        if (!Counts)
        {
            return [];
        }

        var found = new List<QuotaWindow>(2);
        foreach (var slot in (ReadOnlySpan<CodexRateSlot?>)[Primary, Secondary])
        {
            if (slot is not { UsedPercent: { } used, WindowMinutes: { } length })
            {
                continue;
            }

            var minutes = (long)Math.Clamp(Math.Truncate(length), int.MinValue, int.MaxValue);
            if (minutes <= 0)
            {
                continue;
            }

            var kind = minutes is >= 290 and <= 310 ? QuotaWindowKind.FiveHour
                : minutes is >= 10000 and <= 10160 ? QuotaWindowKind.SevenDay
                : QuotaWindowKind.Other;
            long? resets = slot.Value.ResetsAt is { } at ? Seconds(at) * 1000
                : slot.Value.ResetsInSeconds is { } inSeconds ? timestampMs + (long)Math.Truncate(inSeconds * 1000)
                : null;
            if (found.Any(w => w.Kind == kind && (kind != QuotaWindowKind.Other || w.Minutes == minutes)))
            {
                continue;
            }

            found.Add(QuotaWindow.Of(kind, used, resets, minutes: kind == QuotaWindowKind.Other ? (int)minutes : null));
        }

        return found;
    }

    private static long Seconds(double value) => (long)Math.Clamp(Math.Truncate(value), -1e15, 1e15);
}

/// <summary>
/// The Codex limits across every Codex location (QUOTAS 3): fed by the Codex parsers of this computer's files, read by the app. With one
/// home the newest line is shown. With several, lines whose longest windows are one instance are one account's; the account whose turn
/// began last is shown, and never windows of two. A token count with no usable window replaces nothing. Thread-safe.
/// </summary>
public sealed class CodexQuotaCollector
{
    private readonly Lock _gate = new();
    private readonly List<Group> _groups = [];
    private CodexHomes _homes = CodexHomes.One;
    private QuotaSnapshot? _newest;

    /// <summary>
    /// Every token count line with a window as it is read, with its rollout's creator, for the quota estimate (QUOTAS 10.4); on the
    /// reading thread.
    /// </summary>
    public Action<Estimate.CodexTokenLine, Estimate.CodexCreator?>? LineRead { get; set; }

    /// <summary>What the monitor finds out about Codex's homes, for the quota estimate; on its thread, only when it changed.</summary>
    public Action<CodexHomes>? HomesChanged { get; set; }

    /// <summary>
    /// The snapshot shown at <paramref name="nowMs"/>: with one home the newest line. With several the newest line of one group: those
    /// that have not started over come first, then the one with the latest turn, then the newest line. A group no line named for 8 days
    /// is dropped unless it is the newest.
    /// </summary>
    public QuotaSnapshot? Shown(long nowMs)
    {
        lock (_gate)
        {
            if (!_homes.Several || _newest is null)
            {
                return _newest;
            }

            Drop(Math.Min(_newest.ObservedMs, nowMs - Estimate.EstimateLimits.KeepMs));
            return _groups.OrderBy(g => HasStartedOver(g, nowMs)).ThenBy(g => g.ActivityMs is null).ThenByDescending(g => g.ActivityMs)
                .ThenByDescending(g => g.Snapshot.ObservedMs).First().Snapshot;
        }
    }

    /// <summary>Takes the homes as the monitor finds them now.</summary>
    internal void Follow(CodexHomes homes)
    {
        lock (_gate)
        {
            if (_homes.SameAs(homes))
            {
                return;
            }

            _homes = homes;
        }

        HomesChanged?.Invoke(homes);
    }

    /// <param name="turnMs">The start of the turn the line is in; null for a sub-agent's line, which is no activity of its account.</param>
    internal void Observe(Estimate.CodexTokenLine line, long? turnMs, Estimate.CodexCreator? creator)
    {
        LineRead?.Invoke(line, creator);
        var longest = Estimate.CodexTokenLine.Longest(line.Windows);
        var snapshot = new QuotaSnapshot(SourceKind.Codex, line.Ts, line.Windows);
        lock (_gate)
        {
            if (_newest is null || line.Ts > _newest.ObservedMs)
            {
                _newest = snapshot;
                Drop(line.Ts - Estimate.EstimateLimits.KeepMs);
            }

            if (_groups.Find(g => Estimate.CodexTokenLine.SameWindow(g.First, longest)) is not { } group)
            {
                _groups.Add(group = new Group(longest, snapshot));
            }
            else if (line.Ts > group.Snapshot.ObservedMs)
            {
                group.Snapshot = snapshot;
            }

            if (turnMs is { } turn)
            {
                group.ActivityMs = Math.Max(group.ActivityMs ?? turn, turn);
            }
        }
    }

    private void Drop(long beforeMs) => _groups.RemoveAll(g => g.Snapshot.ObservedMs < beforeMs);

    /// <summary>
    /// The group's longest window was reset: its time has passed, or, since the vendor sometimes resets a week early, one of the same
    /// length began after the group's newest line or at most 2 minutes before it (a response under way still writes the old values).
    /// </summary>
    private bool HasStartedOver(Group group, long nowMs) => group.First.ResetsAtMs is { } reset
        && (nowMs >= reset || _groups.Exists(other => other != group && other.First.Kind == group.First.Kind && other.First.Minutes == group.First.Minutes
            && other.First.ResetsAtMs is { } next
            && next - (other.First.Minutes ?? 0) * Estimate.EstimateLimits.Minute + Estimate.EstimateLimits.InstanceJoinMs >= group.Snapshot.ObservedMs));

    /// <summary>The lines of one account: its newest snapshot and the latest turn of its main sessions.</summary>
    /// <param name="first">The longest window of the group's first line, which every other line's is compared with.</param>
    private sealed class Group(QuotaWindow first, QuotaSnapshot snapshot)
    {
        public QuotaWindow First { get; } = first;

        public QuotaSnapshot Snapshot { get; set; } = snapshot;

        public long? ActivityMs { get; set; }
    }
}
