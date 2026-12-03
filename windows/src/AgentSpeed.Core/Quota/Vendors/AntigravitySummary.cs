using System.Text.Json;

namespace AgentSpeed.Core.Quota.Vendors;

/// <summary>
/// The language server's answers (QUOTAS 9.4): <c>RetrieveUserQuotaSummary</c> groups of buckets, or the IDE server's
/// <c>GetUserStatus</c> model configs.
/// </summary>
public static class AntigravitySummary
{
    /// <summary>A kept window lasts at most this long after it was last seen (QUOTAS 9.4 <i>Missing windows</i>).</summary>
    public const long KeepMs = 24 * 3_600_000L;

    private static readonly string[] WeekWords = ["weekly", "week", "7d"];
    private static readonly string[] FiveHourWords = ["5h", "5-hour", "five-hour", "five hour", "session"];

    /// <summary>A group's model family from its display name.</summary>
    public static string? GroupName(string? display)
    {
        var folded = (display ?? string.Empty).ToLowerInvariant();
        if (folded.Contains("gemini", StringComparison.Ordinal) && folded.Contains("argon", StringComparison.Ordinal))
        {
            return "Gemini Argon";
        }

        if (folded.Contains("gemini", StringComparison.Ordinal))
        {
            return "Gemini";
        }

        if (folded.Contains("claude", StringComparison.Ordinal) || folded.Contains("gpt", StringComparison.Ordinal)
            || folded.Contains("third", StringComparison.Ordinal))
        {
            return "Claude/GPT";
        }

        return string.IsNullOrEmpty(display) ? null : display;
    }

    /// <summary>The window a bucket covers, from its <c>window</c>, <c>bucketId</c> and <c>displayName</c>; null for any other.</summary>
    public static QuotaWindowKind? Kind(JsonElement bucket)
    {
        var text = string.Join(' ', VendorValue.Text(VendorValue.Get(bucket, "window")), VendorValue.Text(VendorValue.Get(bucket, "bucketId")),
            VendorValue.Text(VendorValue.Get(bucket, "displayName"))).ToLowerInvariant().Replace('_', '-');
        if (WeekWords.Any(w => text.Contains(w, StringComparison.Ordinal)))
        {
            return QuotaWindowKind.SevenDay;
        }

        return FiveHourWords.Any(w => text.Contains(w, StringComparison.Ordinal)) ? QuotaWindowKind.FiveHour : null;
    }

    /// <summary><c>remainingFraction</c> as a number, a <c>{case, value}</c> oneof, or under <c>remaining</c>.</summary>
    public static double? Remaining(JsonElement bucket)
    {
        var fraction = VendorValue.Get(bucket, "remainingFraction");
        if (VendorValue.StrictNumber(fraction) is { } value)
        {
            return value;
        }

        if (VendorValue.Object(fraction) is { } oneOf && VendorValue.String(VendorValue.Get(oneOf, "case")) == "remainingFraction"
            && VendorValue.StrictNumber(VendorValue.Get(oneOf, "value")) is { } inner)
        {
            return inner;
        }

        return VendorValue.StrictNumber(VendorValue.Get(VendorValue.Object(bucket, "remaining"), "remainingFraction"));
    }

    /// <summary>A group's name from a bucket's <c>bucketId</c> (lowercased): <c>gemini…</c> → Gemini, <c>3p…</c> → Claude/GPT; else null.</summary>
    public static string? IdName(JsonElement bucket)
    {
        var id = VendorValue.String(VendorValue.Get(bucket, "bucketId"))?.ToLowerInvariant();
        if (id is null)
        {
            return null;
        }

        return id.StartsWith("gemini", StringComparison.Ordinal) ? "Gemini" : id.StartsWith("3p", StringComparison.Ordinal) ? "Claude/GPT" : null;
    }

    /// <summary>
    /// <c>groups[].buckets</c>, a group with a blank name naming each bucket from its id; then the root's <c>buckets</c>, named
    /// from their ids (others skipped), each unless its window (name and kind) is already there.
    /// </summary>
    public static IReadOnlyList<QuotaWindow> SummaryWindows(JsonElement body)
    {
        var root = VendorValue.Object(body, "response") ?? VendorValue.Object(body);
        var windows = new List<QuotaWindow>();
        foreach (var group in VendorValue.Items(VendorValue.Get(root, "groups")))
        {
            if (group.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var display = VendorValue.String(VendorValue.Get(group, "displayName"));
            var blank = string.IsNullOrWhiteSpace(display);
            var name = blank ? null : GroupName(display);
            foreach (var bucket in VendorValue.Items(VendorValue.Get(group, "buckets")))
            {
                if (BucketWindow(bucket, blank ? IdName(bucket) : name) is { } window)
                {
                    windows.Add(window);
                }
            }
        }

        foreach (var bucket in VendorValue.Items(VendorValue.Get(root, "buckets")))
        {
            if (bucket.ValueKind == JsonValueKind.Object && IdName(bucket) is { } name && BucketWindow(bucket, name) is { } window
                && !windows.Any(w => w.Name == name && w.Kind == window.Kind))
            {
                windows.Add(window);
            }
        }

        return windows;
    }

    private static QuotaWindow? BucketWindow(JsonElement bucket, string? name)
    {
        if (bucket.ValueKind != JsonValueKind.Object || VendorValue.IsTrue(VendorValue.Get(bucket, "disabled"))
            || Kind(bucket) is not { } kind || Remaining(bucket) is not { } remaining)
        {
            return null;
        }

        return QuotaWindow.Of(kind, (1 - remaining) * 100, VendorValue.TimeMs(VendorValue.Get(bucket, "resetTime")), name);
    }

    /// <summary>
    /// QUOTAS 9.4 <i>Missing windows</i>: the windows of an answer observed at <paramref name="observedMs"/>, with each window of
    /// <paramref name="previous"/> (null when the sign-in state changed) that it lacks by name and kind, kept with its own time
    /// until its reset passes or <see cref="KeepMs"/> after that time. A kept window joins its group, else goes right after
    /// the nearest group before it in <paramref name="previous"/> that the result has, else first.
    /// </summary>
    public static IReadOnlyList<QuotaWindow> Keep(QuotaSnapshot? previous, IReadOnlyList<QuotaWindow> windows, long observedMs)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (previous is null || windows.Count == 0)
        {
            return windows;
        }

        var output = QuotaWindows.Ordered(windows).ToList();
        var after = 0;
        foreach (var window in QuotaWindows.Ordered(previous.Windows))
        {
            if (!windows.Any(w => w.Name == window.Name && w.Kind == window.Kind))
            {
                var time = previous.TimeOf(window);
                if ((window.ResetsAtMs is { } resets && observedMs >= resets) || observedMs - time >= KeepMs)
                {
                    continue;
                }

                var last = output.FindLastIndex(w => w.Name == window.Name);
                output.Insert(last >= 0 ? last + 1 : after, window with { ObservedMs = time });
            }

            after = output.FindLastIndex(w => w.Name == window.Name) + 1;
        }

        return QuotaWindows.Ordered(output);
    }

    public static IReadOnlyList<QuotaWindow> StatusWindows(JsonElement body)
    {
        var data = VendorValue.Object(VendorValue.Object(body, "userStatus"), "cascadeModelConfigData");
        var windows = new List<QuotaWindow>();
        foreach (var config in VendorValue.Items(VendorValue.Get(data, "clientModelConfigs")))
        {
            if (VendorValue.Object(config, "quotaInfo") is not { } info || VendorValue.StrictNumber(VendorValue.Get(info, "remainingFraction")) is not { } remaining)
            {
                continue;
            }

            windows.Add(QuotaWindow.Of(QuotaWindowKind.FiveHour, (1 - remaining) * 100, VendorValue.TimeMs(VendorValue.Get(info, "resetTime")),
                VendorValue.Name(VendorValue.Get(config, "label"))));
        }

        return windows;
    }
}
