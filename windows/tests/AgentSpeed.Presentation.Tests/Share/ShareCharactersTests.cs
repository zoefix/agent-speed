using AgentSpeed.Core;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Tests.Share.ShareData;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareCharactersTests
{
    [Fact]
    public void VendorsComeByCostThenTheChampionsOwn()
    {
        var day = SharePeriods.Period(ShareKind.Day, 0, Today, DayOfWeek.Sunday, null);
        var report = ShareReportBuilder.Build(
            [
                Usage("2026-12-18", SourceKind.ClaudeCode, output: 900, costUsd: 9, models: [("doubao-seed-1.6", 900, 9)]),
                Usage("2026-12-18", SourceKind.Codex, output: 100, costUsd: 1, models: [("gpt-6.1-sol", 100, 1)]),
            ], day, null, Today, null);
        Assert.Equal(SourceKind.ClaudeCode, report.Champion);
        Assert.Equal(["bytedance", "openai", "anthropic"], ShareCharacters.VendorOrder(report));

        var openai = ShareReportBuilder.Build([Usage("2026-12-18", SourceKind.Codex, output: 100, costUsd: 1, models: [("gpt-6.1-sol", 100, 1)])],
            day, null, Today, null);
        Assert.Equal(["openai"], ShareCharacters.VendorOrder(openai));
        Assert.Empty(ShareCharacters.VendorOrder(new ShareReport(day, null)));
    }
}
