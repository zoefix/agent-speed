using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Share;

namespace AgentSpeed.Presentation.Tests.Share;

/// <summary>
/// The card's stack against the macOS reference (SHARE 6): block heights and gaps as SwiftUI lays out the same content
/// (measured from the reference's own view code), row sets that drop to three and two rows, and the footer.
/// </summary>
public sealed class ShareCardLayoutTests
{
    /// <summary>Latin at 0.6 em, CJK at 1 em, tracking between characters.</summary>
    private sealed class FakeMeasure : IShareTextMeasure
    {
        public double Width(ShareTextStyle style, string text, double scale = 1)
        {
            var spec = ShareTextStyles.Spec(style);
            var width = text.Sum(c => c >= 0x2E80 ? 1.0 : 0.6) * spec.Size * scale;
            return width + spec.Tracking * scale * Math.Max(0, text.Length - 1);
        }
    }

    private static readonly Rgba Claude = Rgba.FromHex("#B39DFF");

    private static ShareCardContent.Row Row(string name, string value) => new(name, Claude, value, "US$1.00", 0.3);

    private static ShareCardContent Content(int rows = 4, bool cost = true, ShareTitle? title = null, bool noTitle = false)
    {
        var all = new[] { Row("Claude Desktop", "1.87億"), Row("Codex", "1.43億"), Row("DSH", "8,730萬"), Row("其他 6 個", "2.65億") }.Take(rows).ToArray();
        return new ShareCardContent
        {
            Kind = "週報", Range = "2026/12/13 – 12/19", IsEmpty = false, EmptyText = "", HeroEyebrow = "TOKEN 總量",
            Hero = new ShareCompact("6.82", "億"), Exact = "共 682,010,849 個 token", Cost = cost ? "API 等值 US$378.72" : null,
            Champion = new ShareCardContent.ChampionBlock("本週 MVP", "Claude Desktop", Claude,
                noTitle ? null : title ?? new ShareTitle("大道至簡", "能刪的都刪了，剩下的就是道")),
            RowsTitle = "各 AGENT 用量", RowSets = [all, all.Take(3).ToArray(), all.Take(2).ToArray()],
            Stats = [new("請求", "13,303"), new("活躍天數", "6/6"), new("平均速度", "70 tok/s")],
            Footer = "由 Agent Speed 量測", Address = ShareCardText.Address, Tint = Claude,
        };
    }

    private static ShareCardGeometry Layout(ShareCardContent content) => ShareCardLayout.Compute(content, "Claude 娘", new FakeMeasure());

    // Header 23, hero after 22 (eyebrow 13, figure 2 + 91, exact 14, cost 10 + 18), stats 35 ending 76 above the bottom.
    [Theory]
    [InlineData(4, true, 21, 4)]
    [InlineData(3, true, 34.333, 3)]
    [InlineData(2, true, 47.667, 2)]
    [InlineData(1, true, 61, 1)]
    [InlineData(4, false, 30.333, 4)]
    public void GapsShareTheSlackLikeTheReference(int rows, bool cost, double gap, int shown)
    {
        var g = Layout(Content(rows, cost));
        var heroBottom = 63 + 22 + 13 + 2 + 91 + 14 + (cost ? 28 : 0);
        Assert.Equal(95, g.HeroEyebrow!.Value.Baseline);
        Assert.Equal(175, g.Number!.Value.Baseline);
        Assert.Equal(1, g.Number!.Value.Scale);
        Assert.Equal(heroBottom + gap, g.Champion.Y, 2);
        Assert.Equal(95, g.Champion.Height);
        Assert.Equal(shown, g.Rows.Count);
        var rowsTop = g.Champion.Y + 95 + gap;
        Assert.Equal(rowsTop + 10, g.RowsEyebrow!.Value.Baseline, 2);
        Assert.Equal(rowsTop + 13 + 8 + 12, g.Rows[0].Name.Baseline, 2);
        Assert.Equal(564 + 15, g.Stats[0].Value.Baseline, 2);
        Assert.Equal(564 + 32, g.Stats[0].Label.Baseline, 2);
    }

    [Fact]
    public void ATwoLineTitleAndMottoLeaveRoomForThreeRows()
    {
        var g = Layout(Content(title: new ShareTitle("星夜列車調度員星夜列車調度", "每班並行任務，都準點駛進對應月台每班並行任務，都準點駛進對應月台")));
        Assert.Equal(2, g.TitleLines.Count);
        Assert.Equal(2, g.MottoLines.Count);
        Assert.Equal(140, g.Champion.Height);
        Assert.Equal(3, g.Rows.Count);
        Assert.Equal(233 + 19.333, g.Champion.Y, 2);
        Assert.Equal(175, g.Number!.Value.Baseline);
        Assert.Equal(564 + 15, g.Stats[0].Value.Baseline, 2);
    }

    [Fact]
    public void WithoutATitleTheChampionIsItsNameOnly()
    {
        var g = Layout(Content(rows: 1, noTitle: true));
        Assert.Equal(38, g.Champion.Height);
        Assert.Empty(g.TitleLines);
        Assert.Equal(233 + 80, g.Champion.Y, 2);
    }

    [Fact]
    public void RowsKeepOneBarLengthAndTheValueOnTheRight()
    {
        var g = Layout(Content());
        Assert.All(g.Rows, r => Assert.Equal(ShareCardLayout.BarWidth, r.Track.Width));
        Assert.All(g.Rows, r => Assert.Equal(280, r.Value.Right, 6));
        Assert.All(g.Rows, r => Assert.Equal(280, r.Amount!.Value.Right, 6));
        Assert.Equal(57, g.Rows[0].Name.X);
        var hidden = Layout(Content(cost: false) with
        {
            RowSets = [[new ShareCardContent.Row("Codex", Claude, "1.43億", null, 0.5)]],
        });
        Assert.Equal(ShareCardLayout.ColumnWidth, hidden.Rows[0].Track.Width);
        Assert.Null(hidden.Rows[0].Amount);
        Assert.Equal(ShareCardLayout.ColumnWidth * 0.5, hidden.Rows[0].Fill, 6);
    }

    [Fact]
    public void TheHeaderAndFooterSitWhereTheReferencePutsThem()
    {
        var g = Layout(Content());
        Assert.Equal(new(44, 40, 24 + 20, 23), g.Pill);
        Assert.Equal(56, g.Kind.Baseline);
        Assert.Equal(g.Pill.Right + 10, g.Range.X);
        Assert.Equal(636, g.Footer.Baseline);
        Assert.Equal(69, g.Footer.X);
        Assert.Equal(496, g.Address.Right, 6);
        Assert.Equal(610, g.Hairline.Y);
        Assert.Equal(599, g.Caption!.Value.Baseline);
        Assert.Equal(496, g.Caption!.Value.Right, 6);
        Assert.Equal(new(44, 624, 17, 17), g.Icon);
    }

    [Fact]
    public void AFigureTooWideForTheColumnShrinks()
    {
        var g = Layout(Content() with { Hero = new ShareCompact("888,888", "") });
        Assert.True(g.Number!.Value.Scale < 1);
        Assert.True(g.Number!.Value.Width <= ShareCardLayout.ColumnWidth + 1e-6);
    }

    [Fact]
    public void TheFigureStandsOnTheFloorRightOfCenter()
    {
        var tall = ShareCardLayout.Figure(500, 1500);
        Assert.Equal(590, tall.Y + tall.Height, 6);
        Assert.Equal(452, tall.Height, 6);
        Assert.Equal(400, tall.X + tall.Width / 2, 6);
        var wide = ShareCardLayout.Figure(1000, 1000);
        Assert.Equal(220, wide.Width, 6);
        Assert.True(wide.X + wide.Width <= ShareCardLayout.FigureRightEdge);
    }

    [Fact]
    public void TextFitsWrapCjkAndWordsAndTruncate()
    {
        static double Width(string s) => s.Length * 10.0;
        Assert.Equal(["abcd", "efgh"], ShareTextFit.Wrap("abcdefgh", 40, Width));
        Assert.Equal(["one", "two", "three"], ShareTextFit.Wrap("one two three", 55, Width));
        Assert.Equal(["一二三", "四五"], ShareTextFit.Wrap("一二三四五", 30, Width));
        Assert.Equal("ab…", ShareTextFit.Tail("abcdef", 30, Width));
        Assert.Equal("a…f", ShareTextFit.Middle("abcdef", 30, Width));
        Assert.Equal(["一二", "三…"], ShareTextFit.Wrap("一二三四五六", 20, Width, maxLines: 2));
        // A closing comma never starts a line: it stays with the character before it.
        Assert.Equal(["一二", "三，四"], ShareTextFit.Wrap("一二三，四", 30, Width));
    }
}
