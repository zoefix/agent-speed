using System.Text.Json;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Share;

/// <summary>The title pools of <c>spec/assets/share-titles.json</c> (SHARE 3), one per app language.</summary>
public sealed class ShareTitlePool
{
    public const string Format = "agent-speed-share-titles";
    public const int Version = 1;
    public const string ResourceName = "AgentSpeed.ShareTitles.json";

    private static readonly Lazy<ShareTitlePool> SharedPool = new(LoadBundled);

    private readonly Dictionary<string, IReadOnlyList<ShareTitle>> _titles;

    /// <summary>Pools by language code; codes that are not an app language are ignored.</summary>
    public ShareTitlePool(IReadOnlyDictionary<string, IReadOnlyList<ShareTitle>> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);
        _titles = new Dictionary<string, IReadOnlyList<ShareTitle>>(StringComparer.Ordinal);
        foreach (var (language, pool) in titles)
        {
            if (LanguageCodes.All.Contains(language) && pool is not null)
            {
                _titles[language] = pool.ToArray();
            }
        }
    }

    /// <summary>The embedded pools; empty when the resource does not load.</summary>
    public static ShareTitlePool Bundled => SharedPool.Value;

    /// <summary>The languages that have their own pool.</summary>
    public IReadOnlyCollection<string> Languages => _titles.Keys;

    /// <exception cref="JsonException">The text is not JSON.</exception>
    /// <exception cref="FormatException">It is not a version 1 <c>agent-speed-share-titles</c> file.</exception>
    public static ShareTitlePool Load(ReadOnlySpan<byte> utf8)
    {
        if (utf8.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            utf8 = utf8[3..];
        }

        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 8 });
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format
            || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number != Version
            || !root.TryGetProperty("titles", out var titles) || titles.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"Not a version {Version} {Format} file.");
        }

        var pools = new Dictionary<string, IReadOnlyList<ShareTitle>>(StringComparer.Ordinal);
        foreach (var language in titles.EnumerateObject())
        {
            if (!LanguageCodes.All.Contains(language.Name) || language.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var pool = new List<ShareTitle>();
            foreach (var pair in language.Value.EnumerateArray())
            {
                if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2
                    && pair[0].ValueKind == JsonValueKind.String && pair[1].ValueKind == JsonValueKind.String
                    && pair[0].GetString() is { Length: > 0 } title && pair[1].GetString() is { Length: > 0 } motto)
                {
                    pool.Add(new ShareTitle(title, motto));
                }
            }

            pools[language.Name] = pool;
        }

        return new ShareTitlePool(pools);
    }

    /// <summary>The pool of <paramref name="languageCode"/>; a language without one uses English.</summary>
    public IReadOnlyList<ShareTitle> Pool(string languageCode)
    {
        if (languageCode is not null && _titles.TryGetValue(languageCode, out var pool) && pool.Count > 0)
        {
            return pool;
        }

        return _titles.TryGetValue(LanguageCodes.En, out var english) ? english : [];
    }

    private static ShareTitlePool LoadBundled()
    {
        try
        {
            using var stream = typeof(ShareTitlePool).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
            {
                return new ShareTitlePool(new Dictionary<string, IReadOnlyList<ShareTitle>>());
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Load(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or IOException)
        {
            return new ShareTitlePool(new Dictionary<string, IReadOnlyList<ShareTitle>>());
        }
    }
}

/// <summary>
/// Draws titles at random without repeating a recent one (SHARE 3): the last draws of each language are kept per user,
/// up to half the pool, so a title comes back only after most of the others have shown. The app persists them under the
/// language code (settings value <c>shareRecentTitles</c>).
/// </summary>
public sealed class ShareTitleDeck
{
    private readonly ShareTitlePool _pool;
    private readonly Func<string, IReadOnlyList<int>> _loadRecent;
    private readonly Action<string, IReadOnlyList<int>> _saveRecent;
    private readonly Random _random;

    public ShareTitleDeck(ShareTitlePool pool, Func<string, IReadOnlyList<int>> loadRecent, Action<string, IReadOnlyList<int>> saveRecent,
        Random? random = null)
    {
        _pool = pool ?? throw new ArgumentNullException(nameof(pool));
        _loadRecent = loadRecent ?? throw new ArgumentNullException(nameof(loadRecent));
        _saveRecent = saveRecent ?? throw new ArgumentNullException(nameof(saveRecent));
        _random = random ?? Random.Shared;
    }

    /// <summary>A title of <paramref name="languageCode"/>'s pool that is not among its last ⌊pool ÷ 2⌋ draws; null without titles.</summary>
    public ShareTitle? Draw(string languageCode)
    {
        ArgumentNullException.ThrowIfNull(languageCode);
        var titles = _pool.Pool(languageCode);
        if (titles.Count == 0)
        {
            return null;
        }

        var recent = (_loadRecent(languageCode) ?? []).Where(i => i >= 0 && i < titles.Count).ToList();
        var memory = titles.Count / 2;
        var blocked = recent.Skip(Math.Max(0, recent.Count - memory)).ToHashSet();
        var open = Enumerable.Range(0, titles.Count).Where(i => !blocked.Contains(i)).ToArray();
        var index = open.Length > 0 ? open[_random.Next(open.Length)] : _random.Next(titles.Count);
        recent.Add(index);
        var keep = Math.Max(memory, 1);
        _saveRecent(languageCode, recent.Skip(Math.Max(0, recent.Count - keep)).ToArray());
        return titles[index];
    }
}
