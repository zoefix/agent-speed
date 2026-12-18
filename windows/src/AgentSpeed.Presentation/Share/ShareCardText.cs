using System.Globalization;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Share;

/// <summary>Puts a <see cref="ShareReport"/> into the words a card prints (SHARE 5).</summary>
public static class ShareCardText
{
    public const string Address = "github.com/zoefix/agent-speed";
    public const int MaxRows = 4;

    /// <summary>The row limits of <see cref="ShareCardContent.RowSets"/>, most first (SHARE 5).</summary>
    public static IReadOnlyList<int> RowLimits { get; } = [MaxRows, 3, 2];

    private static readonly Rgba OthersTint = Rgba.FromHex("#8A8F9E");
    private static readonly Rgba DefaultTint = Rgba.FromHex("#8B93FF");

    /// <param name="showsCost">Off hides every amount (<c>share.showCost</c>).</param>
    public static ShareCardContent Content(ShareReport report, ShareTitle? title, Localizer loc, CostDisplay cost, bool showsCost, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(loc);
        ArgumentNullException.ThrowIfNull(cost);
        var champion = report.Champion;
        var isAgentCard = report.Source is not null;
        return new ShareCardContent
        {
            Kind = KindText(report, loc),
            Range = RangeText(report, loc, today),
            IsEmpty = report.IsEmpty,
            EmptyText = loc["share.empty"],
            HeroEyebrow = loc["share.card.tokens"],
            Hero = ShareNumbers.Compact(report.Tokens, loc.LanguageCode),
            Exact = loc.Format("share.card.exact", ShareNumbers.Grouped(report.Tokens)),
            Cost = showsCost && report.CostMicroUsd > 0 ? loc.Format("share.card.cost", cost.AmountText(report.CostMicroUsd)) : null,
            Champion = champion is { } winner
                ? new ShareCardContent.ChampionBlock(
                    loc[isAgentCard ? "share.card.champion.agent" : "share.card.champion." + ShareKinds.Key(report.Period.Kind)],
                    loc[DisplayText.SourceKey(winner)],
                    HeatPalette.SourceColor(winner),
                    title)
                : null,
            RowsTitle = loc[isAgentCard ? "share.card.models" : "share.card.agents"],
            RowSets = RowLimits
                .Select(limit => isAgentCard ? ModelRows(report, limit, loc, cost, showsCost) : AgentRows(report, limit, loc, cost, showsCost))
                .ToArray(),
            Stats = Stats(report, loc, today),
            Footer = loc["share.card.footer"],
            Address = Address,
            Tint = champion is { } tinted ? HeatPalette.SourceColor(tinted) : DefaultTint,
        };
    }

    /// <summary><c>週報</c>, or <c>share.card.career</c> for a career.</summary>
    public static string KindText(ShareReport report, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(loc);
        return report.Period.Kind == ShareKind.Career ? loc["share.card.career"] : loc[ShareKinds.TitleKey(report.Period.Kind)];
    }

    /// <summary>
    /// The period as the card dates it, in the history window's formats: <c>2026/12/18 週五</c>, <c>2026/12/14 – 12/20</c>,
    /// <c>2026年12月</c>, <c>2026</c>, or for a career <c>share.card.since</c> with the first day and the day count.
    /// </summary>
    public static string RangeText(ShareReport report, Localizer loc, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(loc);
        var range = report.Period.Range;
        switch (report.Period.Kind)
        {
            case ShareKind.Day:
                return HistoryText.Date(range.Start, loc) + " " + HistoryText.Weekday(range.Start, loc);
            case ShareKind.Week:
                var end = range.Start.Year == range.End.Year ? HistoryText.MonthDay(range.End, loc) : HistoryText.Date(range.End, loc);
                return HistoryText.Date(range.Start, loc) + " – " + end;
            case ShareKind.Month:
                return HistoryText.Month(range.Start, withYear: true, loc);
            case ShareKind.Year:
                return range.Start.Year.ToString(CultureInfo.InvariantCulture);
            default:
                var first = report.FirstDay ?? range.Start;
                return loc.Format("share.card.since", HistoryText.Date(first, loc), ShareNumbers.Grouped(today.DayNumber - first.DayNumber + 1L));
        }
    }

    /// <summary>The navigator's label: <c>本週</c>, <c>上週</c>, or the dates of an older period (a career's range text).</summary>
    public static string PeriodLabel(ShareKind kind, int offset, ShareReport report, Localizer loc, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(loc);
        if (kind != ShareKind.Career && offset is 0 or -1)
        {
            return loc[$"share.period.{ShareKinds.Key(kind)}.{-offset}"];
        }

        return RangeText(report, loc, today);
    }

    /// <summary>Every agent by tokens, at most <paramref name="limit"/> rows; with more, <c>limit − 1</c> and <c>share.card.others</c>.</summary>
    private static IReadOnlyList<ShareCardContent.Row> AgentRows(ShareReport report, int limit, Localizer loc, CostDisplay cost, bool showsCost)
    {
        var top = report.Tokens;
        var agents = report.Agents;
        var rows = agents.Take(agents.Count > limit ? limit - 1 : limit)
            .Select(a => Row(loc[DisplayText.SourceKey(a.Source)], HeatPalette.SourceColor(a.Source), a.Tokens, top,
                showsCost ? a.CostMicroUsd : 0, loc, cost))
            .ToList();
        if (agents.Count > limit)
        {
            var rest = agents.Skip(limit - 1).ToArray();
            rows.Add(Row(loc.Format("share.card.others", rest.Length), OthersTint, Sum(rest.Select(a => a.Tokens)), top,
                showsCost ? Sum(rest.Select(a => a.CostMicroUsd)) : 0, loc, cost));
        }

        return rows;
    }

    /// <summary>Every model by output, like <see cref="AgentRows"/>, in the agent's color fading row by row.</summary>
    private static IReadOnlyList<ShareCardContent.Row> ModelRows(ShareReport report, int limit, Localizer loc, CostDisplay cost, bool showsCost)
    {
        var models = report.Models.OrderByDescending(m => m.Output).ThenByDescending(m => m.CostMicroUsd).ToArray();
        var top = Sum(models.Select(m => m.Output));
        var tint = report.Source is { } source ? HeatPalette.SourceColor(source) : OthersTint;
        var rows = models.Take(models.Length > limit ? limit - 1 : limit)
            .Select((m, i) => Row(m.Name.Length == 0 ? loc["share.card.unknownModel"] : m.Name, tint.WithAlpha(Math.Clamp(1 - i * 0.18, 0.25, 1)),
                m.Output, top, showsCost ? m.CostMicroUsd : 0, loc, cost))
            .ToList();
        if (models.Length > limit)
        {
            var rest = models.Skip(limit - 1).ToArray();
            rows.Add(Row(loc.Format("share.card.others", rest.Length), OthersTint, Sum(rest.Select(m => m.Output)), top,
                showsCost ? Sum(rest.Select(m => m.CostMicroUsd)) : 0, loc, cost));
        }

        return rows;
    }

    private static ShareCardContent.Row Row(string name, Rgba tint, long tokens, long top, long costMicroUsd, Localizer loc, CostDisplay cost)
    {
        var compact = ShareNumbers.Compact(tokens, loc.LanguageCode);
        return new ShareCardContent.Row(
            name,
            tint,
            compact.Number + compact.Unit,
            costMicroUsd > 0 ? cost.AmountText(costMicroUsd) : null,
            top > 0 ? Math.Min(1, Math.Max(0.015, tokens / (double)top)) : 0);
    }

    private static IReadOnlyList<ShareCardContent.Stat> Stats(ShareReport report, Localizer loc, DateOnly today)
    {
        var requests = new ShareCardContent.Stat(loc["share.stat.requests"], ShareNumbers.Grouped(report.Requests));
        List<ShareCardContent.Stat> stats;
        switch (report.Period.Kind)
        {
            case ShareKind.Day:
                var output = ShareNumbers.Compact(report.Output, loc.LanguageCode);
                stats = [requests, new(loc["share.stat.output"], output.Number + output.Unit)];
                break;
            case ShareKind.Career:
                stats = [new(loc["share.stat.activeDays"], ShareNumbers.Grouped(report.ActiveDays)), requests];
                break;
            default:
                var days = report.Period.Counted(today)?.DayCount ?? 0;
                stats = [requests, new(loc["share.stat.activeDays"], string.Create(CultureInfo.InvariantCulture, $"{report.ActiveDays}/{days}"))];
                break;
        }

        if (report.AverageSpeed is { } speed && double.IsFinite(speed))
        {
            var rounded = Math.Round(speed, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
            stats.Add(new ShareCardContent.Stat(loc["share.stat.speed"], rounded + " " + loc["unit.tokS"]));
        }

        return stats;
    }

    private static long Sum(IEnumerable<long> values)
    {
        long sum = 0;
        foreach (var value in values)
        {
            sum = value > 0 && sum > long.MaxValue - value ? long.MaxValue : sum + value;
        }

        return sum;
    }
}
