using AgentSpeed.Core;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Tests.Share.ShareData;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareFilesTests
{
    [Theory]
    [InlineData("Agent Speed 週報 2026/12/13", "Agent Speed 週報 2026-12-13")]
    [InlineData("../..", "-")]
    [InlineData("", "Agent Speed")]
    [InlineData("  . ", "Agent Speed")]
    [InlineData("a:b?c%d*e|f\"g<h>i\\j", "a-b-c-d-e-f-g-h-i-j")]
    [InlineData("line\nbreak\ttab\u2028end", "line-break-tab-end")]
    [InlineData("zero\u200Bwidth", "zero-width")]
    public void FileNamesAreSafe(string name, string expected) => Assert.Equal(expected, ShareFiles.SafeFileName(name));

    [Fact]
    public void LongNamesKeepWholeCharacters()
    {
        var name = string.Concat(Enumerable.Repeat("😀", 130));
        var safe = ShareFiles.SafeFileName(name);
        Assert.Equal(240, safe.Length);
        Assert.True(char.IsSurrogatePair(safe[^2], safe[^1]));
        Assert.Equal(120, ShareFiles.SafeFileName(new string('a', 300)).Length);
    }

    [Fact]
    public void TheFileNameNamesTheKindOrTheAgentAndTheDay()
    {
        var loc = For(LanguageCodes.ZhHant);
        var week = SharePeriods.Period(ShareKind.Week, 0, Today, DayOfWeek.Sunday, null);
        var report = new ShareReport(week, null);
        Assert.Equal(ShareFiles.SafeFileName(loc.Format("share.file", loc["share.kind.week"], "2026-12-13")) + ".png",
            ShareFiles.FileName(report, ShareKind.Week, null, loc));

        var career = SharePeriods.Period(ShareKind.Career, 0, Today, DayOfWeek.Sunday, D("2025-06-01"));
        Assert.Equal(loc.Format("share.file", loc["source.codex"], "2026-12-18") + ".png",
            ShareFiles.FileName(new ShareReport(career, SourceKind.Codex), ShareKind.Career, SourceKind.Codex, loc));
        Assert.Equal(loc.Format("share.file", loc["share.card.career"], "2026-12-18") + ".png",
            ShareFiles.FileName(new ShareReport(career, null), ShareKind.Career, null, loc));
    }
}
