using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentSpeed.Controls;
using AgentSpeed.Core;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Presentation.Characters;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Services;
using AgentSpeed.Share.Card;
using AgentSpeed.Theme;

namespace AgentSpeed.Share;

/// <summary>A career chip: the overview (null source) or one agent's card.</summary>
internal sealed record ShareCareerChip(SourceKind? Source, string Name, Brush? Dot);

/// <summary>
/// State of the share window (SHARE 7): which card, its title draw and character, and the export actions. Lives on the UI
/// thread; rebuilds when the history, language, currency, prices or the installed characters change.
/// </summary>
internal sealed class ShareViewModel : ObservableObject, IDisposable
{
    private static readonly Rgba DefaultAccent = Rgba.FromHex("#8B93FF");

    private readonly HistoryHub _hub;
    private readonly Localizer _loc;
    private readonly CostDisplay _cost;
    private readonly CharacterLibrary? _characters;
    private readonly SettingsService _settings;
    private readonly Func<PriceTable?> _prices;
    private readonly Dispatcher _dispatcher;
    private readonly ShareTitleDeck _deck;
    private readonly Dictionary<(string Language, ShareKind Kind, int Offset, SourceKind? Source), ShareTitle?> _titles = new();
    private readonly Dictionary<string, ShareCharacterArt?> _arts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _composing = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedDownloads = new(StringComparer.Ordinal);
    private readonly HashSet<string> _requestedDownloads = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _noticeTimer;
    private ShareKind _kind;
    private int _offset;
    private SourceKind? _careerSource;
    private bool _showsCost;
    private ShareReport? _report;
    private ShareCardContent? _content;
    private ShareCharacterArt? _art;
    private string? _downloading;
    private bool _preparing;
    private Drawing? _card;
    private string? _notice;
    private SkydiveDay? _liveSkydive;
    private IReadOnlyList<DailyUsage> _usage = [];
    private bool _disposed;

    public ShareViewModel(HistoryHub hub, Localizer loc, CostDisplay cost, CharacterLibrary? characters, SettingsService settings,
        Func<PriceTable?> prices, Dispatcher dispatcher, SkydiveDay? liveSkydive = null)
    {
        _hub = hub;
        _liveSkydive = liveSkydive;
        _loc = loc;
        _cost = cost;
        _characters = characters;
        _settings = settings;
        _prices = prices;
        _dispatcher = dispatcher;
        _kind = settings.Current.ShareKind;
        _showsCost = settings.Current.ShareShowsCost;
        _deck = new ShareTitleDeck(ShareTitlePool.Bundled, LoadRecent, SaveRecent);
        _noticeTimer = new DispatcherTimer(TimeSpan.FromSeconds(2.6), DispatcherPriority.Normal, (_, _) =>
        {
            _noticeTimer!.Stop();
            Notice = null;
        }, dispatcher);
        _noticeTimer.Stop();
        _hub.Changed += OnSourceChanged;
        _loc.LanguageChanged += OnSourceChanged;
        _cost.Changed += OnSourceChanged;
        if (_characters is not null)
        {
            _characters.Changed += OnSourceChanged;
        }

        Rebuild();
    }

    /// <summary>Something the window shows changed (the card, the period, the chips or the busy state).</summary>
    public event EventHandler? Updated;

    public Localizer Localizer => _loc;

    public ShareKind Kind => _kind;

    public int Offset => _offset;

    public SourceKind? CareerSource => _careerSource;

    public bool ShowsCost => _showsCost;

    public ShareReport? Report => _report;

    public ShareCardContent? Content => _content;

    public ShareCharacterArt? Art => _art;

    /// <summary>The card as drawn, 540 × 675 points.</summary>
    public Drawing? Card => _card;

    public ObservableCollection<ShareCareerChip> CareerChips { get; } = [];

    /// <summary>The character being downloaded for this card (its localized name), or null.</summary>
    public string? Downloading => _downloading;

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (Set(ref _notice, value))
            {
                Updated?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>A character is downloading or being composed: the card is not final yet, so nothing is exported.</summary>
    public bool IsBusy => _downloading is not null || _preparing;

    public bool IsEmpty => _report?.IsEmpty != false;

    public bool CanExport => !IsEmpty && !IsBusy;

    public bool CanGoEarlier => _report is { } report && SharePeriods.HasEarlier(report.Period, FirstDay(null));

    public bool CanGoLater => _kind != ShareKind.Career && _offset < 0;

    /// <summary><c>本週</c>, <c>上週</c>, or the dates of an older period.</summary>
    public string PeriodLabel => _report is { } report ? ShareCardText.PeriodLabel(_kind, _offset, report, _loc, Today) : string.Empty;

    public string FileName => _report is { } report ? ShareFiles.FileName(report, _kind, _careerSource, _loc) : "Agent Speed.png";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private static DayOfWeek FirstWeekday => CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    public void SelectKind(ShareKind kind)
    {
        if (kind == _kind)
        {
            return;
        }

        _kind = kind;
        _offset = 0;
        _careerSource = null;
        _settings.Update(s => s with { ShareKind = kind });
        Rebuild();
    }

    public void Step(int delta)
    {
        if (_kind == ShareKind.Career)
        {
            return;
        }

        var next = Math.Min(0, _offset + delta);
        if (next == _offset || (delta < 0 && !CanGoEarlier))
        {
            return;
        }

        _offset = next;
        Rebuild();
    }

    public void SelectCareer(SourceKind? source)
    {
        if (source == _careerSource)
        {
            return;
        }

        _careerSource = source;
        Rebuild();
    }

    public void SetShowsCost(bool shows)
    {
        if (shows == _showsCost)
        {
            return;
        }

        _showsCost = shows;
        _settings.Update(s => s with { ShareShowsCost = shows });
        Rebuild();
    }

    /// <summary>Draws a new title for the card shown.</summary>
    public void Reroll()
    {
        if (IsEmpty)
        {
            return;
        }

        _titles[CardKey] = _deck.Draw(_loc.LanguageCode);
        Rebuild();
    }

    /// <summary>The card at 2× (1080 × 1350), or null while nothing can be exported.</summary>
    public BitmapSource? RenderImage() => CanExport && _card is not null ? ShareExport.Render(_card) : null;

    public void Copy()
    {
        if (RenderImage() is { } image && ShareExport.Copy(image))
        {
            Show(_loc["share.copied"]);
        }
    }

    public void Save(System.Windows.Window? owner)
    {
        if (RenderImage() is not { } image)
        {
            return;
        }

        if (ShareExport.Save(image, FileName, owner, out var failure))
        {
            Show(_loc["share.saved"]);
        }
        else if (failure is not null)
        {
            NoticeDialog.Show(owner, _loc["share.window.title"], _loc["win.history.export.failed"], failure.Message, _loc["win.common.ok"]);
        }
    }

    public void Share(nint hwnd)
    {
        if (RenderImage() is { } image && ShareExport.WriteForSharing(image, FileName) is { } path)
        {
            ShareSheet.TryShow(hwnd, path, _content?.Kind is { } kind ? $"{_loc["share.window.title"]} · {kind}" : _loc["share.window.title"]);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _noticeTimer.Stop();
        _hub.Changed -= OnSourceChanged;
        _loc.LanguageChanged -= OnSourceChanged;
        _cost.Changed -= OnSourceChanged;
        if (_characters is not null)
        {
            _characters.Changed -= OnSourceChanged;
        }
    }

    /// <summary>What a card's title is remembered by while the window is open: rerolling changes only that card.</summary>
    private (string, ShareKind, int, SourceKind?) CardKey => (_loc.LanguageCode, _kind, _offset, _kind == ShareKind.Career ? _careerSource : null);

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (_dispatcher.CheckAccess())
        {
            Rebuild();
        }
        else
        {
            _dispatcher.BeginInvoke(Rebuild);
        }
    }

    public void UpdateSkydive(SkydiveDay? day)
    {
        _liveSkydive = day;
        Rebuild();
    }

    private DateOnly? FirstDay(SourceKind? source) => ShareReportBuilder.FirstDay(_usage, source);

    private void Rebuild()
    {
        if (_disposed)
        {
            return;
        }

        var today = Today;
        var settings = _settings.Current;
        _usage = settings.SkydiveEnabled
            ? SkydiveUsage.IncludeHistory(_hub.Days, SkydiveUsage.WithLive(_hub.SkydiveDays, _liveSkydive, today), settings.SkydivePricing)
            : _hub.Days;
        var usage = _usage;
        var career = _kind == ShareKind.Career;
        var period = SharePeriods.Period(_kind, _offset, today, FirstWeekday, FirstDay(career ? _careerSource : null));
        var prices = _prices();
        if (career)
        {
            var overall = ShareReportBuilder.Build(usage, period, null, today, prices);
            if (_careerSource is { } source && !overall.Agents.Any(a => a.Source == source))
            {
                _careerSource = null;
                period = SharePeriods.Period(_kind, _offset, today, FirstWeekday, FirstDay(null));
            }

            SyncChips(overall.Agents.Select(a => a.Source).ToArray());
        }
        else if (CareerChips.Count > 0)
        {
            CareerChips.Clear();
        }

        var report = ShareReportBuilder.Build(usage, period, career ? _careerSource : null, today, prices);
        var key = CardKey;
        if (!_titles.ContainsKey(key) && !report.IsEmpty)
        {
            _titles[key] = _deck.Draw(_loc.LanguageCode);
        }

        var content = ShareCardText.Content(report, _titles.GetValueOrDefault(key), _loc, _cost, _showsCost, today);
        ResolveCharacter(report);
        _report = report;
        _content = content;
        _card = ShareCardPainter.Paint(content, _art, AppIconSource.Frame(64), _loc.LanguageCode);
        OnPropertyChanged(nameof(Card));
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void SyncChips(IReadOnlyList<SourceKind> agents)
    {
        var overview = _loc["share.career.overview"];
        var wanted = new List<ShareCareerChip> { new(null, overview, null) };
        wanted.AddRange(agents.Select(source => new ShareCareerChip(source, _loc[DisplayText.SourceKey(source)],
            MediaColors.Frozen(HeatPalette.SourceColor(source).ToColor()))));
        if (wanted.Select(c => (c.Source, c.Name)).SequenceEqual(CareerChips.Select(c => (c.Source, c.Name))))
        {
            return;
        }

        CareerChips.Clear();
        foreach (var chip in wanted)
        {
            CareerChips.Add(chip);
        }
    }

    /// <summary>
    /// The character of the vendor that cost the most (SHARE 4): installed, else downloaded now through the library's
    /// checked installer (size and SHA-256 against the catalog), skipping packs the user set aside and every download
    /// while network features are off.
    /// </summary>
    private void ResolveCharacter(ShareReport report)
    {
        _art = null;
        _downloading = null;
        _preparing = false;
        if (report.IsEmpty || _characters is not { } library)
        {
            return;
        }

        var installed = library.Installed;
        var catalog = library.Catalog;
        var setAside = library.SetAside;
        var downloads = library.Downloads;
        foreach (var vendor in ShareCharacters.VendorOrder(report))
        {
            if (installed.FirstOrDefault(p => p.Manifest.Vendors.Contains(vendor, StringComparer.Ordinal)) is { } pack)
            {
                if (ArtFor(pack, out var pending) is { } art)
                {
                    _art = art;
                    return;
                }

                if (pending)
                {
                    _preparing = true;
                    return;
                }
            }

            if (catalog?.Characters.FirstOrDefault(e => e.Vendors.Contains(vendor, StringComparer.Ordinal)) is not { } entry
                || setAside.Contains(entry.Id) || _failedDownloads.Contains(entry.Id))
            {
                continue;
            }

            var name = entry.Name.For(_loc.LanguageCode);
            if (downloads.ContainsKey(entry.Id))
            {
                _downloading = name;
                return;
            }

            if (_requestedDownloads.Contains(entry.Id))
            {
                // Asked for once, nothing in flight and still not installed: it failed; the next vendor's turn.
                _failedDownloads.Add(entry.Id);
                continue;
            }

            if (!library.NetworkEnabled())
            {
                continue;
            }

            _requestedDownloads.Add(entry.Id);
            _downloading = name;
            _dispatcher.BeginInvoke(() => library.DownloadPack(entry));
            return;
        }
    }

    /// <summary>The pack's art, composed off the UI thread the first time (<paramref name="pending"/> meanwhile).</summary>
    private ShareCharacterArt? ArtFor(InstalledCharacter pack, out bool pending)
    {
        pending = false;
        var key = $"{pack.Id}#{pack.Manifest.PackVersion}#{pack.Folder}";
        var name = pack.Manifest.Name.For(_loc.LanguageCode);
        if (_arts.TryGetValue(key, out var cached))
        {
            return cached is null ? null : cached with { Name = name };
        }

        pending = true;
        if (_composing.Add(key))
        {
            var manifest = pack.Manifest;
            var accent = manifest.AccentRgb is { } rgb ? new Rgba(rgb.R, rgb.G, rgb.B) : DefaultAccent;
            _ = ComposeAsync(pack, key, accent);
        }

        return null;
    }

    private async Task ComposeAsync(InstalledCharacter pack, string key, Rgba accent)
    {
        var art = await ShareCharacterStill.ComposeAsync(pack).ConfigureAwait(true);
        _composing.Remove(key);
        _arts[key] = art is { } a ? new ShareCharacterArt(pack.Id, a.Image, a.Figure, a.Shadow, accent, pack.Manifest.Name.For(_loc.LanguageCode)) : null;
        Rebuild();
    }

    private IReadOnlyList<int> LoadRecent(string language) =>
        _settings.Current.ShareRecentTitles.TryGetValue(language, out var recent) ? recent : [];

    private void SaveRecent(string language, IReadOnlyList<int> recent) => _settings.Update(s =>
    {
        var next = new Dictionary<string, IReadOnlyList<int>>(s.ShareRecentTitles, StringComparer.Ordinal) { [language] = recent.ToArray() };
        return s with { ShareRecentTitles = next };
    });

    private void Show(string text)
    {
        Notice = text;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }
}
