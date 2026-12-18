using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareNumbersTests
{
    [Theory]
    [InlineData(682_010_849, LanguageCodes.ZhHant, "6.82", "億")]
    [InlineData(87_300_000, LanguageCodes.ZhHans, "8,730", "万")]
    [InlineData(99_995_000, LanguageCodes.Ja, "1.00", "億")]
    [InlineData(1_284_503_221, LanguageCodes.En, "1.28", "B")]
    [InlineData(999_600, LanguageCodes.En, "1.00", "M")]
    [InlineData(9_949, LanguageCodes.ZhHant, "9,949", "")]
    [InlineData(9_999, LanguageCodes.ZhHant, "1.00", "萬")]
    [InlineData(0, LanguageCodes.En, "0", "")]
    [InlineData(-5, LanguageCodes.En, "0", "")]
    [InlineData(994, LanguageCodes.En, "994", "")]
    [InlineData(999, LanguageCodes.En, "1.00", "K")]
    [InlineData(1_000, LanguageCodes.En, "1.00", "K")]
    [InlineData(99_960, LanguageCodes.En, "100", "K")]
    [InlineData(994_000, LanguageCodes.En, "994", "K")]
    [InlineData(999_499, LanguageCodes.En, "1.00", "M")]
    [InlineData(12_840, LanguageCodes.En, "12.8", "K")]
    [InlineData(1_500_000_000_000, LanguageCodes.ZhHans, "1.50", "万亿")]
    [InlineData(999_999_999_999, LanguageCodes.Ja, "1.00", "兆")]
    [InlineData(123_456_789_012_345, LanguageCodes.En, "123", "T")]
    [InlineData(long.MaxValue, LanguageCodes.En, "9,223,372", "T")]
    [InlineData(12_345, "fr", "12.3", "K")]
    public void CompactNumbersUseTheReadersUnits(long value, string language, string number, string unit) =>
        Assert.Equal(new ShareCompact(number, unit), ShareNumbers.Compact(value, language));

    [Fact]
    public void GroupedNumbersUseCommas()
    {
        Assert.Equal("1,284,503,221", ShareNumbers.Grouped(1_284_503_221));
        Assert.Equal("0", ShareNumbers.Grouped(0));
        Assert.Equal("999", ShareNumbers.Grouped(999));
    }
}
