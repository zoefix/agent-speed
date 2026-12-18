using System.Text.Json;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Share;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareSettingsTests
{
    [Fact]
    public void TheDefaultsOpenTheWeekWithAmounts()
    {
        var d = AppSettings.Default;
        Assert.Equal(ShareKind.Week, d.ShareKind);
        Assert.True(d.ShareShowsCost);
        Assert.Empty(d.ShareRecentTitles);
        Assert.Null(d.ShareWindow);
        var empty = SettingsSerializer.Deserialize("{}");
        Assert.Equal((d.ShareKind, d.ShareShowsCost, d.ShareRecentTitles, d.ShareWindow),
            (empty.ShareKind, empty.ShareShowsCost, empty.ShareRecentTitles, empty.ShareWindow));
        var back = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(d));
        Assert.Equal(d, back with { OrbAnchors = d.OrbAnchors });
    }

    [Fact]
    public void ShareSettingsRoundTrip()
    {
        var settings = AppSettings.Default with
        {
            ShareKind = ShareKind.Career,
            ShareShowsCost = false,
            ShareRecentTitles = new Dictionary<string, IReadOnlyList<int>> { [LanguageCodes.ZhHant] = [3, 1, 4], [LanguageCodes.En] = [0] },
            ShareWindow = new WindowFrame(-1200.5, 80.25, 760, 860, Maximized: false),
        };
        var json = SettingsSerializer.Serialize(settings);
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            Assert.Equal("career", root.GetProperty("shareKind").GetString());
            Assert.False(root.GetProperty("shareShowsCost").GetBoolean());
            Assert.Equal([3, 1, 4], root.GetProperty("shareRecentTitles").GetProperty("zh-Hant").EnumerateArray().Select(e => e.GetInt32()));
            Assert.Equal(760, root.GetProperty("shareWindow").GetProperty("width").GetDouble());
        }

        var back = SettingsSerializer.Deserialize(json);
        Assert.Equal(settings.Validated(), back with { OrbAnchors = settings.OrbAnchors });
        Assert.Equal(ShareKind.Career, back.ShareKind);
        Assert.False(back.ShareShowsCost);
        Assert.Equal([3, 1, 4], back.ShareRecentTitles[LanguageCodes.ZhHant]);
        Assert.Equal(new WindowFrame(-1200.5, 80.25, 760, 860, false), back.ShareWindow);
        Assert.Equal(json, SettingsSerializer.Serialize(back));
    }

    [Fact]
    public void RecentTitlesCompareByValue()
    {
        var a = (AppSettings.Default with { ShareRecentTitles = new Dictionary<string, IReadOnlyList<int>> { [LanguageCodes.Ja] = [1, 2] } }).Validated();
        var b = (AppSettings.Default with { ShareRecentTitles = new Dictionary<string, IReadOnlyList<int>> { [LanguageCodes.Ja] = new List<int> { 1, 2 } } }).Validated();
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, (a with { ShareRecentTitles = new Dictionary<string, IReadOnlyList<int>> { [LanguageCodes.Ja] = [2, 1] } }).Validated());
    }

    [Fact]
    public void ReadingKeepsOnlyAppLanguagesAndUsableIndices()
    {
        var many = string.Join(",", Enumerable.Range(0, 3000));
        var json = $$"""
            {
              "shareKind": "fortnight",
              "shareShowsCost": "no",
              "shareRecentTitles": { "en": [5, -1, 2.5, "7", 9, 3000000000], "xx": [1], "ja": "1", "zh-Hans": [{{many}}], "zh-Hant": [] },
              "shareWindow": { "left": 0, "top": 0, "width": 120, "height": 900 }
            }
            """;
        var settings = SettingsSerializer.Deserialize(json);
        Assert.Equal(ShareKind.Week, settings.ShareKind);
        Assert.True(settings.ShareShowsCost);
        Assert.Equal([LanguageCodes.En, LanguageCodes.ZhHans], settings.ShareRecentTitles.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([5, 9], settings.ShareRecentTitles[LanguageCodes.En]);
        var hans = settings.ShareRecentTitles[LanguageCodes.ZhHans];
        Assert.Equal(2048, hans.Count);
        Assert.Equal(3000 - 2048, hans[0]);
        Assert.Equal(2999, hans[^1]);
        Assert.Null(settings.ShareWindow);

        Assert.Equal(ShareKind.Day, SettingsSerializer.Deserialize("""{ "shareKind": "day" }""").ShareKind);
        Assert.Null(SettingsSerializer.Deserialize("""{ "shareWindow": { "left": 0, "top": 0, "width": "wide", "height": 900 } }""").ShareWindow);
    }

    [Fact]
    public void AnUnknownKindIsTheWeek() =>
        Assert.Equal(ShareKind.Week, (AppSettings.Default with { ShareKind = (ShareKind)42 }).Validated().ShareKind);
}
