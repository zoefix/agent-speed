using System.Windows;
using System.Windows.Threading;
using AgentSpeed.Core;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Presentation.Characters;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Services;
using AgentSpeed.Theme;

namespace AgentSpeed.Share;

/// <summary>
/// Owns the single share window (SHARE 7): opens or focuses it on a kind, remembers its frame and choices, and releases
/// the window when it closes.
/// </summary>
internal sealed class ShareController : IDisposable
{
    private readonly HistoryHub _hub;
    private readonly SettingsService _settings;
    private readonly Localizer _loc;
    private readonly CostDisplay _cost;
    private readonly Func<CharacterLibrary?> _characters;
    private readonly Func<PriceTable?> _prices;
    private readonly Dispatcher _dispatcher;
    private ShareWindow? _window;
    private ShareViewModel? _model;
    private bool _disposed;

    public ShareController(HistoryHub hub, SettingsService settings, Localizer loc, CostDisplay cost, Func<CharacterLibrary?> characters,
        Func<PriceTable?> prices)
    {
        _hub = hub;
        _settings = settings;
        _loc = loc;
        _cost = cost;
        _characters = characters;
        _prices = prices;
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    private SkydiveDay? _liveSkydive;

    public void UpdateSkydive(SkydiveDay? day, bool pricingChanged = false)
    {
        if (_liveSkydive != day || pricingChanged)
        {
            _liveSkydive = day;
            _model?.UpdateSkydive(day);
        }
    }

    public bool IsOpen => _window is not null;

    /// <summary>Motion follows the system setting (DESIGN 14).</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>The open window's content, for the developer capture.</summary>
    public FrameworkElement? CaptureContent => _window?.Content as FrameworkElement;

    /// <summary>Opens the window (or brings it forward) on <paramref name="kind"/>, or on the card it showed last.</summary>
    public void Open(ShareKind? kind)
    {
        if (_disposed)
        {
            return;
        }

        if (_window is null || _model is null)
        {
            var model = new ShareViewModel(_hub, _loc, _cost, _characters(), _settings, _prices, _dispatcher, _liveSkydive);
            if (kind is { } first)
            {
                model.SelectKind(first);
            }

            var window = new ShareWindow(model)
            {
                Language = AppFonts.XmlLanguageFor(_loc.LanguageCode),
                ReduceMotion = ReduceMotion,
            };
            window.Closing += (_, _) => SaveFrame(window);
            window.Closed += (_, _) =>
            {
                model.Dispose();
                if (ReferenceEquals(_window, window))
                {
                    _window = null;
                    _model = null;
                }
            };
            RestoreFrame(window, _settings.Current.ShareWindow);
            _model = model;
            _window = window;
            window.Show();
        }
        else
        {
            if (kind is { } next)
            {
                _model.SelectKind(next);
            }

            if (!_window.IsVisible)
            {
                _window.Show();
            }

            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }
        }

        _characters()?.RefreshForList();
        _window.Activate();
    }

    public void Dispose()
    {
        _disposed = true;
        _window?.Close();
    }

    private static void RestoreFrame(Window window, WindowFrame? saved)
    {
        if (WindowFrame.ValidShare(saved) is not { } frame)
        {
            return;
        }

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        var rect = new Rect(frame.Left, frame.Top, frame.Width, frame.Height);
        if (!screen.Contains(new Point(rect.Left + 40, rect.Top + 20)) || !screen.Contains(new Point(rect.Right - 40, rect.Top + 20)))
        {
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = frame.Left;
        window.Top = frame.Top;
        window.Width = Math.Max(window.MinWidth, frame.Width);
        window.Height = Math.Max(window.MinHeight, frame.Height);
        if (frame.Maximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    private void SaveFrame(Window window)
    {
        var bounds = window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
        if (bounds.IsEmpty || double.IsNaN(bounds.Left))
        {
            return;
        }

        var frame = new WindowFrame(bounds.Left, bounds.Top, bounds.Width, bounds.Height, window.WindowState == WindowState.Maximized);
        _settings.Update(s => s with { ShareWindow = frame });
    }
}
