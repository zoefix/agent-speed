using System.Text;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Presentation.Tests.TestSupport;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareTitlesTests
{
    [Fact]
    public void BundledTitlesAreAPoolPerLanguage()
    {
        var pool = ShareTitlePool.Bundled;
        foreach (var language in LanguageCodes.All)
        {
            var titles = pool.Pool(language);
            Assert.True(titles.Count >= 400, $"{language}: {titles.Count}");
            Assert.True(titles.Select(t => t.Title).Distinct(StringComparer.Ordinal).Count() == titles.Count, $"{language} repeats a title");
            Assert.All(titles, t => Assert.False(string.IsNullOrEmpty(t.Motto)));
        }

        Assert.Equal(LanguageCodes.All.Order(StringComparer.Ordinal), pool.Languages.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheEmbeddedTitlesAreTheSpecsFile()
    {
        using var stream = typeof(ShareTitlePool).Assembly.GetManifestResourceStream(ShareTitlePool.ResourceName);
        Assert.NotNull(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        Assert.Equal(File.ReadAllBytes(RepositoryPaths.Spec("assets/share-titles.json")), buffer.ToArray());
    }

    [Fact]
    public void OnlyAVersionOneTitleFileLoads()
    {
        var good = """{"format": "agent-speed-share-titles", "version": 1, "titles": {"en": [["A", "a"], ["B"], ["", "c"], ["D", "d"]], "xx": [["X", "x"]]}}""";
        var pool = ShareTitlePool.Load(Encoding.UTF8.GetBytes(good));
        Assert.Equal([new ShareTitle("A", "a"), new ShareTitle("D", "d")], pool.Pool(LanguageCodes.En));
        Assert.Equal(pool.Pool(LanguageCodes.En), pool.Pool(LanguageCodes.Ja));
        Assert.Equal([LanguageCodes.En], pool.Languages);

        Assert.Throws<FormatException>(() => ShareTitlePool.Load(Encoding.UTF8.GetBytes(good.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal))));
        Assert.Throws<FormatException>(() => ShareTitlePool.Load(Encoding.UTF8.GetBytes(good.Replace("share-titles", "titles", StringComparison.Ordinal))));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ShareTitlePool.Load("{"u8));
    }

    [Fact]
    public void DrawsDoNotRepeatWithinHalfThePool()
    {
        var titles = Enumerable.Range(0, 10).Select(i => new ShareTitle($"t{i}", $"m{i}")).ToArray();
        var pool = new ShareTitlePool(new Dictionary<string, IReadOnlyList<ShareTitle>> { [LanguageCodes.En] = titles });
        var store = new Dictionary<string, IReadOnlyList<int>>();
        var deck = new ShareTitleDeck(pool, language => store.GetValueOrDefault(language) ?? [], (language, recent) => store[language] = recent,
            new Random(7));
        var drawn = new List<string>();
        for (var i = 0; i < 200; i++)
        {
            drawn.Add(deck.Draw(LanguageCodes.En)!.Title);
            var window = drawn.TakeLast(6).ToArray();
            Assert.True(window.Distinct().Count() == window.Length, "a title came back within five draws");
            Assert.True(store[LanguageCodes.En].Count <= 5);
        }

        Assert.Equal(10, drawn.Distinct().Count());

        // A language without a pool borrows English, and remembers its draws under its own code.
        Assert.NotNull(deck.Draw(LanguageCodes.Ja));
        Assert.Single(store[LanguageCodes.Ja]);
    }

    [Fact]
    public void StoredDrawsOutsideThePoolAreIgnoredAndASingleTitleStillDraws()
    {
        var one = new ShareTitlePool(new Dictionary<string, IReadOnlyList<ShareTitle>> { [LanguageCodes.En] = [new ShareTitle("Only", "one")] });
        var store = new Dictionary<string, IReadOnlyList<int>> { [LanguageCodes.En] = [0, 7, -1] };
        var deck = new ShareTitleDeck(one, language => store.GetValueOrDefault(language) ?? [], (language, recent) => store[language] = recent);
        Assert.Equal("Only", deck.Draw(LanguageCodes.En)?.Title);
        Assert.Equal("Only", deck.Draw(LanguageCodes.En)?.Title);
        Assert.Equal([0], store[LanguageCodes.En]);

        var empty = new ShareTitleDeck(new ShareTitlePool(new Dictionary<string, IReadOnlyList<ShareTitle>>()), _ => [], (_, _) => { });
        Assert.Null(empty.Draw(LanguageCodes.ZhHant));
    }
}
