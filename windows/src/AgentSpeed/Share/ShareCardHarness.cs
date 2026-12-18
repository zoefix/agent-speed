using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentSpeed.App;
using AgentSpeed.Characters;
using AgentSpeed.Core;
using AgentSpeed.Core.Network;
using AgentSpeed.Localization;
using AgentSpeed.Presentation.Characters;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Services;
using AgentSpeed.Theme;

namespace AgentSpeed.Share;

/// <summary>
/// Developer harness <c>AGENT_SPEED_SHARE_CARDS=FOLDER</c>: every kind of share card exported exactly as the window exports
/// it, in each language of <c>AGENT_SPEED_SHARE_LANGUAGES</c> (default <c>zh-Hant,en</c>), from 500 days of sample history,
/// with the characters installed for this user (or <c>AGENT_SPEED_CHARACTERS_ROOT</c>; nothing is downloaded); then the
/// month card for four vendors' characters, and the window itself in dark and light, rendered in-process. Next to each
/// card it writes <c>NAME.json</c> (what the card says) and the character still, so the macOS reference can draw the same
/// card for a side-by-side comparison. Settings stay in memory.
/// </summary>
internal static class ShareCardHarness
{
    public const string Variable = "AGENT_SPEED_SHARE_CARDS";

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var app = new App.App { ThemeMode = ThemeMode.Dark };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/AgentSpeed;component/Theme/Styles.xaml", UriKind.Absolute),
        });
        var code = 1;
        app.Startup += async (_, _) =>
        {
            try
            {
                await RunAsync(app, folder);
                code = 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                File.WriteAllText(Path.Combine(folder, "share-harness-error.txt"), ex.ToString());
            }
            finally
            {
                app.Shutdown(code);
            }
        };
        app.Run();
        return code;
    }

    private static async Task RunAsync(App.App app, string folder)
    {
        var dispatcher = app.Dispatcher;
        var languages = (Environment.GetEnvironmentVariable("AGENT_SPEED_SHARE_LANGUAGES") ?? "zh-Hant,en")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var loc = new Localizer(Localizer.LoadEmbeddedTable(), languages.FirstOrDefault() ?? LanguageCodes.ZhHant);
        LocalizationSource.Instance.Attach(loc);
        AppFonts.Apply(app.Resources, loc.LanguageCode);
        var settings = new SettingsService(dispatcher);
        settings.MakeEphemeral();
        var hub = new HistoryHub(new DispatcherSynchronizationContext(dispatcher));
        var days = PreviewHistory.Days(DateTime.Now, 500);
        hub.Publish(HistoryState.Ready(DateTimeOffset.Now), days);
        var cost = new CostDisplay(loc);
        var root = Environment.GetEnvironmentVariable(CharacterService.RootVariable) is { Length: > 0 } custom && Path.IsPathFullyQualified(custom)
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppPaths.ProductFolder, "Characters");
        var dev = Environment.GetEnvironmentVariable(CharacterStore.DevelopmentVariable);
        using var transport = new HttpClientTransport();
        using var library = new CharacterLibrary(new CharacterStore(root, string.IsNullOrWhiteSpace(dev) ? null : dev, AppPaths.Version),
            transport, new HttpCharacterPackFetcher(AppPaths.Version), AppPaths.Version) { NetworkEnabled = () => false };
        var report = new List<string> { $"characters installed: {library.Installed.Count} ({string.Join(", ", library.Installed.Select(p => p.Id))})" };
        using var model = new ShareViewModel(hub, loc, cost, library, settings, () => Core.Pricing.PriceBook.Bundled, dispatcher);

        foreach (var language in languages)
        {
            loc.LanguageCode = language;
            AppFonts.Apply(app.Resources, language);
            foreach (var kind in ShareKinds.All)
            {
                model.SelectKind(kind);
                await Ready(model, dispatcher);
                Write(model, folder, $"share-{language}-{ShareKinds.Key(kind)}", report);
            }

            if (model.CareerChips.FirstOrDefault(c => c.Source is not null)?.Source is { } agent)
            {
                model.SelectCareer(agent);
                await Ready(model, dispatcher);
                Write(model, folder, $"share-{language}-career-{Core.Reporting.ReportBody.SourceId(agent)}", report);
                model.SelectCareer(null);
            }
        }

        // One vendor at a time, to see each character's light: Codex's sample days relabelled.
        loc.LanguageCode = languages.FirstOrDefault() ?? LanguageCodes.ZhHant;
        var codex = days.Where(d => d.Source == SourceKind.Codex).ToArray();
        foreach (var (source, modelId) in new[] { (SourceKind.Codex, "gpt-6.1-sol"), (SourceKind.Kimi, "kimi-k3"), (SourceKind.DeepSeek, "deepseek-v4"), (SourceKind.Gemini, "gemini-3-pro") })
        {
            var relabelled = codex.Select(d => d with { Source = source, Models = [.. d.Models.Select(m => m with { Model = modelId })] }).ToArray();
            hub.Publish(HistoryState.Ready(DateTimeOffset.Now), relabelled);
            model.SelectKind(ShareKind.Month);
            await Ready(model, dispatcher);
            Write(model, folder, $"share-vendor-{Core.Reporting.ReportBody.SourceId(source)}", report);
        }

        hub.Publish(HistoryState.Ready(DateTimeOffset.Now), days);
        model.SelectKind(ShareKind.Week);
        await Ready(model, dispatcher);
        foreach (var dark in new[] { true, false })
        {
            app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
            var window = new ShareWindow(model)
            {
                Language = AppFonts.XmlLanguageFor(loc.LanguageCode),
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = 760,
                Height = 860,
            };
            window.Show();
            await Settle(dispatcher, 600);
            if (dark && Environment.GetEnvironmentVariable("AGENT_SPEED_SHARE_PROBE") == "1" && model.RenderImage() is { } image
                && ShareExport.WriteForSharing(image, model.FileName) is { } path)
            {
                // The share UI needs an interactive desktop; in a service session this only exercises the plumbing.
                var shown = ShareSheet.TryShow(new System.Windows.Interop.WindowInteropHelper(window).Handle, path, loc["share.window.title"]);
                report.Add($"share sheet: supported {ShareSheet.IsSupported}, shown {shown}");
                await Settle(dispatcher, 1500);
            }

            if (window.Content is FrameworkElement content)
            {
                Save(Capture(content, dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(243, 243, 243)),
                    Path.Combine(folder, $"screen-share-window-{(dark ? "dark" : "light")}.png"));
            }

            if (dark)
            {
                // The career chips, then an empty period (a card that cannot be exported, drawn for review only).
                model.SelectKind(ShareKind.Career);
                await Ready(model, dispatcher);
                await Settle(dispatcher, 400);
                if (window.Content is FrameworkElement career)
                {
                    Save(Capture(career, Color.FromRgb(32, 32, 32)), Path.Combine(folder, "screen-share-window-career-dark.png"));
                }

                hub.Publish(HistoryState.Ready(DateTimeOffset.Now), []);
                model.SelectKind(ShareKind.Week);
                await Ready(model, dispatcher);
                if (model.Card is { } empty)
                {
                    Save(ShareExport.Render(empty), Path.Combine(folder, "share-empty.png"));
                }

                report.Add($"empty card: exportable {model.CanExport}, reroll {!model.IsEmpty}");
                hub.Publish(HistoryState.Ready(DateTimeOffset.Now), days);
                await Ready(model, dispatcher);
            }

            window.Close();
        }

        // The share entries (SHARE 7): the tray's quick menu, an orb's menu, the share submenu and the dashboard's menu.
        var commands = new Commands();
        var current = settings.Current;
        var orb = (current.Orbs ?? Presentation.Settings.Orbs.OrbsDocument.Fresh()).Orbs[0].Id;
        var menus = new (string Name, Presentation.Menus.MenuLevel? Level)[]
        {
            ("menu-quick", Presentation.Menus.QuickMenuModel.Build(current, Presentation.Menus.SourceAvailability.All, loc)),
            ("menu-orb", Presentation.Menus.OrbMenuModel.Build(orb, current with { Orbs = current.Orbs ?? Presentation.Settings.Orbs.OrbsDocument.Fresh() },
                Presentation.Menus.SourceAvailability.All, loc)),
            ("menu-share-kinds", Presentation.Menus.ShareMenuModel.Entry(loc).Submenu),
            ("menu-dashboard-share", Presentation.Menus.ShareMenuModel.Section(loc)),
        };
        foreach (var (name, level) in menus)
        {
            if (level is null)
            {
                report.Add($"{name}: no menu");
                continue;
            }

            var menu = Menus.MenuBuilder.Build(level, commands, loc);
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Absolute;
            menu.HorizontalOffset = 40;
            menu.VerticalOffset = 40;
            menu.IsOpen = true;
            await Settle(dispatcher, 400);
            menu.UpdateLayout();
            if (menu.ActualWidth > 0 && menu.ActualHeight > 0)
            {
                Save(Capture(menu, Color.FromRgb(243, 243, 243)), Path.Combine(folder, name + ".png"));
            }

            menu.IsOpen = false;
        }

        File.WriteAllLines(Path.Combine(folder, "share-harness.txt"), report);
    }

    /// <summary>Menu commands that do nothing: the harness only draws the menus.</summary>
    private sealed class Commands : Menus.IAppCommands
    {
        public void ToggleDashboardFromMenu()
        {
        }

        public void OpenHistory(SourceKind? source = null)
        {
        }

        public void OpenShare(ShareKind? kind = null)
        {
        }

        public void UpdateSettings(Func<Presentation.Settings.AppSettings, Presentation.Settings.AppSettings> change)
        {
        }

        public void OpenSettings(string? page = null)
        {
        }

        public void OpenUpdate()
        {
        }

        public void CheckForUpdates()
        {
        }

        public void Quit()
        {
        }
    }

    /// <summary>Lets the window lay out and render.</summary>
    private static async Task Settle(Dispatcher dispatcher, int milliseconds = 60)
    {
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(milliseconds);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// Lets posted history changes arrive, then waits while a character is composed (it renders off the UI thread), at
    /// most 30 s.
    /// </summary>
    private static async Task Ready(ShareViewModel model, Dispatcher dispatcher)
    {
        await Settle(dispatcher);
        for (var i = 0; i < 300 && model.IsBusy; i++)
        {
            await Task.Delay(100);
        }

        await Settle(dispatcher);
    }

    private static void Write(ShareViewModel model, string folder, string name, List<string> report)
    {
        if (model.RenderImage() is not { } image || model.Content is not { } content)
        {
            report.Add($"{name}: no image (empty: {model.IsEmpty}, busy: {model.IsBusy})");
            return;
        }

        Save(image, Path.Combine(folder, name + ".png"));
        string? still = null;
        if (model.Art is { } art)
        {
            still = $"still-{art.Id}.png";
            var path = Path.Combine(folder, still);
            if (!File.Exists(path))
            {
                Save(art.Image, path);
            }
        }

        File.WriteAllText(Path.Combine(folder, name + ".json"), Describe(content, model.Art, still));
        report.Add($"{name}: {content.Kind} {content.Range} rows {content.Rows.Count} character {model.Art?.Id ?? "-"}");
    }

    /// <summary>The card's words and colors as JSON, for drawing the same card with the macOS reference.</summary>
    private static string Describe(ShareCardContent content, ShareCharacterArt? art, string? still)
    {
        static object Hex(Presentation.Colors.Rgba c) => new { hex = c.WithAlpha(1).ToHex(), alpha = c.A };
        var data = new
        {
            content.Kind, content.Range, content.IsEmpty, content.EmptyText, content.HeroEyebrow,
            hero = new { number = content.Hero.Number, unit = content.Hero.Unit },
            content.Exact, content.Cost,
            champion = content.Champion is { } c
                ? new { c.Eyebrow, c.Name, tint = Hex(c.Tint), title = c.Title is { } t ? new { t.Title, t.Motto } : null }
                : null,
            content.RowsTitle,
            rowSets = content.RowSets.Select(set => set.Select(r => new { r.Name, tint = Hex(r.Tint), r.Value, r.Detail, r.Fraction })),
            stats = content.Stats.Select(s => new { s.Label, s.Value }),
            content.Footer, content.Address, tint = Hex(content.Tint),
            character = art is null ? null : new { art.Id, accent = Hex(art.Accent), art.Name, still },
        };
        return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static BitmapSource Capture(FrameworkElement element, Color backdrop)
    {
        const double scale = 2;
        var width = Math.Max(1, element.ActualWidth);
        var height = Math.Max(1, element.ActualHeight);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(backdrop), null, new Rect(0, 0, width, height));
            var content = new VisualBrush(element)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, width, height),
            };
            context.DrawRectangle(content, null, new Rect(0, 0, width, height));
        }

        var target = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
