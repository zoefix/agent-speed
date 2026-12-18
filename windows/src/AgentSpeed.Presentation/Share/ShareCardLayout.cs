using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Layout;

namespace AgentSpeed.Presentation.Share;

/// <summary>One line of card text: its left edge, baseline and the scale its style is drawn at.</summary>
public readonly record struct ShareTextLine(ShareTextStyle Style, string Text, double X, double Baseline, double Width, double Scale = 1)
{
    public double Right => X + Width;
}

public sealed record ShareRowLayout(PointD Dot, Rgba Tint, ShareTextLine Name, ShareTextLine Value, RectD Track, double Fill, ShareTextLine? Amount);

public sealed record ShareStatLayout(ShareTextLine Value, ShareTextLine Label);

/// <summary>Where everything on a card goes (SHARE 6), in the card's 540 × 675 points.</summary>
public sealed record ShareCardGeometry
{
    public required RectD Pill { get; init; }

    public required ShareTextLine Kind { get; init; }

    public required ShareTextLine Range { get; init; }

    public ShareTextLine? Empty { get; init; }

    public ShareTextLine? HeroEyebrow { get; init; }

    public ShareTextLine? Number { get; init; }

    /// <summary>The number's line box, for its top-to-bottom gradient.</summary>
    public RectD NumberBox { get; init; }

    public ShareTextLine? Unit { get; init; }

    public ShareTextLine? Exact { get; init; }

    public ShareTextLine? Cost { get; init; }

    /// <summary>The champion block (its accent bar runs the full height); empty without a champion.</summary>
    public RectD Champion { get; init; }

    public ShareTextLine? ChampionEyebrow { get; init; }

    public PointD ChampionDot { get; init; }

    public ShareTextLine? ChampionName { get; init; }

    public IReadOnlyList<ShareTextLine> TitleLines { get; init; } = [];

    /// <summary>The span the title's left-to-right gradient runs over.</summary>
    public RectD TitleBox { get; init; }

    public IReadOnlyList<ShareTextLine> MottoLines { get; init; } = [];

    public ShareTextLine? RowsEyebrow { get; init; }

    public IReadOnlyList<ShareRowLayout> Rows { get; init; } = [];

    public IReadOnlyList<ShareStatLayout> Stats { get; init; } = [];

    public IReadOnlyList<RectD> Dividers { get; init; } = [];

    public ShareTextLine? Caption { get; init; }

    public required RectD Hairline { get; init; }

    public required RectD Icon { get; init; }

    public required ShareTextLine Footer { get; init; }

    public required ShareTextLine Address { get; init; }
}

/// <summary>
/// Lays a card out the way the macOS reference stacks it (SwiftUI's column of header, hero, champion, rows and stats in
/// a 635 pt frame, the stats ending 76 pt above the bottom): it keeps the most rows (four, three, two) that fit at natural size; the fixed blocks take their size,
/// the stats and then the hero are offered what is left (the hero's figure shrinks, to 55 %, only when even two rows do
/// not fit), and the slack is shared by the three gaps (at least 18 / 14 / 14).
/// </summary>
public static class ShareCardLayout
{
    public const double Width = 540;
    public const double Height = 675;
    public const double Inset = 18;
    public const double Margin = 44;
    public const double ColumnWidth = 236;
    public const double ColumnTop = 40;
    public const double PanelRadius = 28;
    public const double FigureFloor = 590;
    public const double FigureMaxHeight = 452;
    public const double FigureMaxWidth = 220;
    public const double FigureRightEdge = 514;
    public const double FigureCenterX = 400;
    public const double BarWidth = ColumnWidth - 78;

    private const double ColumnRight = Margin + ColumnWidth;
    private const double ColumnHeight = Height - ColumnTop;
    private const double StatsBottomPadding = 76;
    private const double HeroTopPadding = 22;
    private const double Gap1 = 18;
    private const double Gap2 = 14;
    private const double Gap3 = 14;
    private const double RowTopPadding = 8;
    private const double NumberTopPadding = 2;
    private const double CostTopPadding = 10;
    private const double ChampionIndent = 2.5 + 12;
    private const double RowHeight = RowTopPadding + 15 + 5 + 12;
    private const double MottoLineSpacing = 2;
    private const double StatsInner = 19 + 3 + 13;
    private const double FooterBottom = Height - 34;
    private const double IconSize = 17;
    private const double MinNumberScale = 0.55;

    /// <summary>The number's baseline in its line box for line heights 51…91, as the reference's shrinking figure sets it.</summary>
    private static readonly int[] NumberBaselines =
    [
        42, 43, 44, 44, 45, 46, 47, 48, 48, 49, 50, 51, 52, 53, 53, 54, 55, 56, 57, 57, 58, 59, 60, 61, 62, 62, 63, 64, 65, 66, 66,
        67, 68, 69, 70, 71, 71, 72, 73, 74, 75,
    ];

    /// <param name="caption">The character's name under the figure, when one is shown.</param>
    public static ShareCardGeometry Compute(ShareCardContent content, string? caption, IShareTextMeasure measure)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(measure);
        var kindWidth = measure.Width(ShareTextStyle.Pill, content.Kind);
        var pill = new RectD(Margin, ColumnTop, kindWidth + 20, 15 + 8);
        var kind = new ShareTextLine(ShareTextStyle.Pill, content.Kind, Margin + 10, ColumnTop + 4 + 12, kindWidth);
        var range = Line(ShareTextStyle.Range, content.Range, pill.Right + 10, ColumnTop + 4 + 12, measure);
        var headerBottom = pill.Y + pill.Height;
        var footer = Footer(content, caption, measure);
        if (content.IsEmpty)
        {
            return footer with
            {
                Pill = pill, Kind = kind, Range = range,
                Empty = Line(ShareTextStyle.Empty, content.EmptyText, Margin, headerBottom + 150 + 25, measure),
            };
        }

        // Natural heights of the fixed blocks.
        var (titleLines, titleScale) = TitleLines(content.Champion?.Title?.Title, measure);
        var mottoLines = content.Champion?.Title is { } t
            ? ShareTextFit.Wrap(t.Motto, ColumnWidth - ChampionIndent, s => measure.Width(ShareTextStyle.Motto, s), 2)
            : [];
        var titleLineHeight = Math.Round(28 * titleScale);
        var championHeight = content.Champion is null ? 0
            : 13 + 7 + 18 + (content.Champion.Title is null ? 0
                : 8 + titleLineHeight * titleLines.Count + 6 + 15 * mottoLines.Count + MottoLineSpacing * Math.Max(0, mottoLines.Count - 1));
        var costHeight = content.Cost is null ? 0 : CostTopPadding + 18;
        var heroFixed = HeroTopPadding + 13 + NumberTopPadding + 14 + costHeight;

        // The number's own width limit: it shrinks to fit the column beside its unit.
        var unitWidth = content.Hero.Unit.Length > 0 ? measure.Width(ShareTextStyle.Unit, content.Hero.Unit) + 5 : 0;
        var numberWidth = measure.Width(ShareTextStyle.Number, content.Hero.Number);
        var widthScale = numberWidth + unitWidth > ColumnWidth
            ? Math.Max(MinNumberScale, Fit(s => measure.Width(ShareTextStyle.Number, content.Hero.Number, s) + unitWidth, ColumnWidth))
            : 1;
        var numberIdeal = widthScale >= 1 ? 91 : Math.Round(91.86 * widthScale);
        var numberMin = Math.Min(numberIdeal, 51);

        // The most rows whose card fits at its natural size (SwiftUI's ViewThatFits over four, three and two rows); the
        // last set when none does.
        var available = ColumnHeight - (headerBottom - ColumnTop);
        var shown = content.RowSets.Count > 0 ? content.RowSets[^1] : content.Rows;
        foreach (var set in content.RowSets)
        {
            if (heroFixed + numberIdeal + Gap1 + Gap2 + Gap3 + championHeight + 13 + RowHeight * set.Count + StatsInner + StatsBottomPadding <= available)
            {
                shown = set;
                break;
            }
        }

        var rowsHeight = 13 + RowHeight * shown.Count;

        // The stack: header, champion and rows are fixed; the stats, then the hero are offered half and then the rest of
        // what the gaps' minimums leave; the gaps share the slack.
        var remaining = available - championHeight - rowsHeight - (Gap1 + Gap2 + Gap3);
        var statsInner = remaining / 2 >= StatsInner + StatsBottomPadding
            ? StatsInner
            : Math.Max(Math.Ceiling(0.7 * 19) + 3 + 13, Math.Floor(remaining / 2 - StatsBottomPadding));
        var heroOffer = remaining - statsInner - StatsBottomPadding;
        var numberHeight = Math.Clamp(Math.Floor(heroOffer - heroFixed), numberMin, numberIdeal);
        var slack = Math.Max(0, remaining - statsInner - StatsBottomPadding - heroFixed - numberHeight);
        var gaps = Gap1 + Gap2 + Gap3 + slack;
        var gap1 = Math.Max(Gap1, gaps / 3);
        var gap2 = Math.Max(Gap2, (gaps - gap1) / 2);
        var gap3 = Math.Max(Gap3, gaps - gap1 - gap2);

        // Hero.
        var heroTop = headerBottom + HeroTopPadding;
        var eyebrow = Line(ShareTextStyle.Eyebrow, content.HeroEyebrow, Margin, heroTop + 10, measure);
        var numberTop = heroTop + 13 + NumberTopPadding;
        var numberScale = numberHeight >= 91 ? Math.Min(1, widthScale) : Math.Max(MinNumberScale, Math.Min(widthScale, numberHeight / 91.86));
        var numberBaseline = numberTop + NumberBaselines[(int)Math.Clamp(numberHeight, 51, 91) - 51];
        var number = Line(ShareTextStyle.Number, content.Hero.Number, Margin, numberBaseline, measure, numberScale);
        ShareTextLine? unit = content.Hero.Unit.Length > 0
            ? Line(ShareTextStyle.Unit, content.Hero.Unit, number.Right + 5, numberBaseline, measure)
            : null;
        var exactTop = numberTop + numberHeight;
        var exact = Line(ShareTextStyle.Exact, content.Exact, Margin, exactTop + 11, measure, maxWidth: ColumnWidth, minScale: 0.8);
        ShareTextLine? cost = content.Cost is { } costText
            ? Line(ShareTextStyle.Cost, costText, Margin, exactTop + 14 + CostTopPadding + 14, measure, maxWidth: ColumnWidth, minScale: 0.8)
            : null;
        var heroBottom = exactTop + 14 + costHeight;

        // Champion.
        var championTop = heroBottom + gap1;
        var geometry = footer with
        {
            Pill = pill, Kind = kind, Range = range, HeroEyebrow = eyebrow, Number = number,
            NumberBox = new RectD(Margin, numberTop, number.Width, numberHeight), Unit = unit, Exact = exact, Cost = cost,
        };
        if (content.Champion is { } champion)
        {
            var x = Margin + ChampionIndent;
            var nameTop = championTop + 13 + 7;
            geometry = geometry with
            {
                Champion = new RectD(Margin, championTop, ColumnWidth, championHeight),
                ChampionEyebrow = Line(ShareTextStyle.Eyebrow, champion.Eyebrow, x, championTop + 10, measure),
                ChampionDot = new PointD(x + 3.5, nameTop + 9),
                ChampionName = Line(ShareTextStyle.ChampionName, champion.Name, x + 7 + 7, nameTop + 14, measure,
                    maxWidth: ColumnRight - (x + 14)),
            };
            if (champion.Title is not null)
            {
                var titleTop = nameTop + 18 + 8;
                var titles = titleLines.Select((text, i) => Line(ShareTextStyle.Title, text, x,
                    titleTop + titleLineHeight * i + Math.Round(23 * titleScale), measure, titleScale)).ToArray();
                var mottoTop = titleTop + titleLineHeight * titleLines.Count + 6;
                geometry = geometry with
                {
                    TitleLines = titles,
                    TitleBox = new RectD(x, titleTop, titles.Length == 0 ? 0 : titles.Max(l => l.Width), titleLineHeight * titles.Length),
                    MottoLines = mottoLines.Select((text, i) =>
                        Line(ShareTextStyle.Motto, text, x, mottoTop + (15 + MottoLineSpacing) * i + 12, measure)).ToArray(),
                };
            }
        }

        // Rows.
        var rowsTop = championTop + championHeight + gap2;
        var hasDetail = shown.Any(r => r.Detail is not null);
        var track = hasDetail ? BarWidth : ColumnWidth;
        var rows = new List<ShareRowLayout>(shown.Count);
        for (var i = 0; i < shown.Count; i++)
        {
            var row = shown[i];
            var top = rowsTop + 13 + RowHeight * i + RowTopPadding;
            var valueWidth = measure.Width(ShareTextStyle.RowValue, row.Value);
            var value = new ShareTextLine(ShareTextStyle.RowValue, row.Value, ColumnRight - valueWidth, top + 12, valueWidth);
            var nameX = Margin + 6 + 7;
            var nameRoom = value.X - 8 - nameX;
            var name = ShareTextFit.Middle(row.Name, nameRoom, s => measure.Width(ShareTextStyle.RowName, s));
            var barTop = top + 15 + 5;
            ShareTextLine? amount = null;
            if (row.Detail is { } detail)
            {
                var room = ColumnWidth - track;
                var scale = Math.Max(0.8, Math.Min(1, room / Math.Max(1, measure.Width(ShareTextStyle.Amount, detail))));
                var width = measure.Width(ShareTextStyle.Amount, detail, scale);
                amount = new ShareTextLine(ShareTextStyle.Amount, detail, ColumnRight - width, barTop - 0.5 + 10, width, scale);
            }

            rows.Add(new ShareRowLayout(
                new PointD(Margin + 3, top + 7.5),
                row.Tint,
                new ShareTextLine(ShareTextStyle.RowName, name, nameX, top + 12, measure.Width(ShareTextStyle.RowName, name)),
                value,
                new RectD(Margin, barTop + 4.5, track, 3),
                Math.Max(3, track * Math.Clamp(row.Fraction, 0, 1)),
                amount));
        }

        // Stats.
        var statsTop = rowsTop + rowsHeight + gap3;
        var valueScale = statsInner >= StatsInner ? 1 : Math.Max(0.7, (statsInner - 16) / 19);
        var valueHeight = statsInner - 16;
        var stats = new List<ShareStatLayout>(content.Stats.Count);
        var dividers = new List<RectD>();
        var cursor = Margin;
        for (var i = 0; i < content.Stats.Count; i++)
        {
            if (i > 0)
            {
                dividers.Add(new RectD(cursor + 12, statsTop, 1, 30));
                cursor += 25;
            }

            var stat = content.Stats[i];
            var value = Line(ShareTextStyle.StatValue, stat.Value, cursor, statsTop + Math.Ceiling(15 * valueHeight / 19), measure, valueScale);
            var label = Line(ShareTextStyle.StatLabel, stat.Label, cursor, statsTop + valueHeight + 3 + 10, measure);
            stats.Add(new ShareStatLayout(value, label));
            cursor += Math.Max(value.Width, label.Width);
        }

        return geometry with { RowsEyebrow = Line(ShareTextStyle.Eyebrow, content.RowsTitle, Margin, rowsTop + 10, measure), Rows = rows, Stats = stats, Dividers = dividers };
    }

    /// <summary>The character's box: fitted into 220 × 452, feet on the floor, centered at 400 unless it would pass 514.</summary>
    public static RectD Figure(double imageWidth, double imageHeight)
    {
        var aspect = imageWidth / Math.Max(imageHeight, 1);
        var height = Math.Min(FigureMaxHeight, FigureMaxWidth / Math.Max(aspect, 0.01));
        var width = height * aspect;
        var centerX = Math.Min(FigureCenterX, FigureRightEdge - width / 2);
        return new RectD(centerX - width / 2, FigureFloor - height, width, height);
    }

    private static ShareCardGeometry Footer(ShareCardContent content, string? caption, IShareTextMeasure measure)
    {
        var rowTop = FooterBottom - IconSize;
        var textBaseline = rowTop + (IconSize - 13) / 2 + 10;
        var hairlineY = rowTop - 13 - 1;
        ShareTextLine? captionLine = null;
        if (!string.IsNullOrEmpty(caption))
        {
            var room = Width - 2 * Margin;
            var natural = measure.Width(ShareTextStyle.Caption, caption);
            var scale = natural > room ? Math.Max(0.7, room / natural) : 1;
            var text = scale * natural > room ? ShareTextFit.Tail(caption, room / scale, s => measure.Width(ShareTextStyle.Caption, s)) : caption;
            var width = measure.Width(ShareTextStyle.Caption, text, scale);
            captionLine = new ShareTextLine(ShareTextStyle.Caption, text, Width - Margin - width, hairlineY - 9 - 10 + 8, width, scale);
        }

        var addressWidth = measure.Width(ShareTextStyle.Address, content.Address);
        return new ShareCardGeometry
        {
            Pill = default, Kind = default, Range = default,
            Caption = captionLine,
            Hairline = new RectD(Margin, hairlineY, Width - 2 * Margin, 1),
            Icon = new RectD(Margin, rowTop, IconSize, IconSize),
            Footer = Line(ShareTextStyle.Footer, content.Footer, Margin + IconSize + 8, textBaseline, measure),
            Address = new ShareTextLine(ShareTextStyle.Address, content.Address, Width - Margin - addressWidth, textBaseline, addressWidth),
        };
    }

    /// <summary>The title in at most two lines, shrunk (to 70 %) when two lines at full size do not hold it.</summary>
    private static (IReadOnlyList<string> Lines, double Scale) TitleLines(string? title, IShareTextMeasure measure)
    {
        if (string.IsNullOrEmpty(title))
        {
            return ([], 1);
        }

        const double room = ColumnWidth - ChampionIndent;
        for (var scale = 1.0; scale >= 0.7 - 1e-9; scale -= 0.025)
        {
            var s = scale;
            var lines = ShareTextFit.Wrap(title, room, text => measure.Width(ShareTextStyle.Title, text, s));
            if (lines.Count <= 2)
            {
                return (lines, s);
            }
        }

        return (ShareTextFit.Wrap(title, room, text => measure.Width(ShareTextStyle.Title, text, 0.7), 2), 0.7);
    }

    private static ShareTextLine Line(ShareTextStyle style, string text, double x, double baseline, IShareTextMeasure measure,
        double scale = 1, double maxWidth = double.PositiveInfinity, double minScale = 1)
    {
        var width = measure.Width(style, text, scale);
        if (width > maxWidth)
        {
            var natural = measure.Width(style, text);
            var fitted = Math.Max(minScale, maxWidth / Math.Max(natural, 1));
            if (fitted * natural <= maxWidth)
            {
                return new ShareTextLine(style, text, x, baseline, measure.Width(style, text, fitted), fitted);
            }

            text = ShareTextFit.Tail(text, maxWidth / fitted, s => measure.Width(style, s));
            return new ShareTextLine(style, text, x, baseline, measure.Width(style, text, fitted), fitted);
        }

        return new ShareTextLine(style, text, x, baseline, width, scale);
    }

    /// <summary>The largest scale in [0.55, 1] at which <paramref name="width"/> stays within <paramref name="room"/>.</summary>
    private static double Fit(Func<double, double> width, double room)
    {
        double low = MinNumberScale, high = 1;
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) / 2;
            if (width(mid) <= room)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }
}
