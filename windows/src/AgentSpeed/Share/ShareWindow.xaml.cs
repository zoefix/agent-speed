using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Theme;

namespace AgentSpeed.Share;

/// <summary>
/// The share window (SHARE 7): pick a report or a career card, see it exactly as it will be shared, and send it on with
/// one click. Ctrl+C copies, Ctrl+S saves, Ctrl+R draws a new title, ← → step through periods.
/// </summary>
internal sealed partial class ShareWindow : Window
{
    private readonly ShareViewModel _model;
    private bool _syncing;

    public ShareWindow(ShareViewModel model)
    {
        InitializeComponent();
        _model = model;
        if (AppIconSource.Frame(32) is { } icon)
        {
            Icon = icon;
        }

        CareerChips.ItemsSource = model.CareerChips;
        model.Updated += (_, _) => Sync();
        ShowCostCheck.IsChecked = model.ShowsCost;
        PreviewKeyDown += OnPreviewKeyDown;
        CareerScroller.PreviewMouseWheel += OnCareerWheel;
        Sync();
    }

    /// <summary>The notice appears and fades without motion (DESIGN 14).</summary>
    public bool ReduceMotion { get; set; }

    private void Sync()
    {
        _syncing = true;
        try
        {
            var kindButton = _model.Kind switch
            {
                ShareKind.Day => KindDay,
                ShareKind.Month => KindMonth,
                ShareKind.Year => KindYear,
                ShareKind.Career => KindCareer,
                _ => KindWeek,
            };
            kindButton.IsChecked = true;

            var career = _model.Kind == ShareKind.Career;
            Navigator.Visibility = career ? Visibility.Collapsed : Visibility.Visible;
            CareerScroller.Visibility = career ? Visibility.Visible : Visibility.Collapsed;
            PeriodText.Text = _model.PeriodLabel;
            EarlierButton.IsEnabled = _model.CanGoEarlier;
            LaterButton.IsEnabled = _model.CanGoLater;
            if (career)
            {
                Dispatcher.BeginInvoke(SyncChips, System.Windows.Threading.DispatcherPriority.Loaded);
            }

            CardView.Card = _model.Card;
            var content = _model.Content;
            AutomationProperties.SetName(CardView, _model.Localizer.Format("share.a11y.card", content?.Kind ?? string.Empty));
            AutomationProperties.SetHelpText(CardView, Spoken(content));

            RerollButton.IsEnabled = !_model.IsEmpty;
            SaveButton.IsEnabled = _model.CanExport;
            ShareButton.IsEnabled = _model.CanExport && ShareSheet.IsSupported;
            CopyButton.IsEnabled = _model.CanExport;
            ShowCostCheck.IsChecked = _model.ShowsCost;
            SyncNotice();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncChips()
    {
        _syncing = true;
        try
        {
            foreach (var item in CareerChips.Items)
            {
                if (CareerChips.ItemContainerGenerator.ContainerFromItem(item) is ContentPresenter presenter
                    && FindChip(presenter) is { } chip && item is ShareCareerChip value)
                {
                    chip.IsChecked = value.Source == _model.CareerSource;
                }
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private static RadioButton? FindChip(DependencyObject parent)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is RadioButton radio)
            {
                return radio;
            }

            if (FindChip(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>The download capsule while a character arrives, else the last confirmation for a moment.</summary>
    private void SyncNotice()
    {
        string? text = null;
        var downloading = _model.Downloading is { } name;
        if (downloading)
        {
            text = _model.Localizer.Format("share.character.loading", _model.Downloading);
        }
        else if (_model.Notice is { } notice)
        {
            text = notice;
        }

        NoticeSpinner.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        NoticeGlyph.Visibility = downloading ? Visibility.Collapsed : Visibility.Visible;
        if (text is not null)
        {
            NoticeText.Text = text;
        }

        var target = text is null ? 0.0 : 1.0;
        var margin = new Thickness(0, 0, 0, Math.Max(18, (Stage.ActualHeight - CardView.ActualHeight) / 2 + 18));
        NoticeChip.Margin = margin;
        if (ReduceMotion)
        {
            NoticeChip.BeginAnimation(OpacityProperty, null);
            NoticeChip.Opacity = target;
            return;
        }

        if (Math.Abs(NoticeChip.Opacity - target) > 0.01)
        {
            NoticeChip.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
    }

    private void OnKindChecked(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not RadioButton { Tag: string tag } || !Enum.TryParse<ShareKind>(tag, out var kind))
        {
            return;
        }

        _model.SelectKind(kind);
    }

    private void OnCareerChecked(object sender, RoutedEventArgs e)
    {
        if (!_syncing && sender is RadioButton { Tag: ShareCareerChip chip })
        {
            _model.SelectCareer(chip.Source);
        }
    }

    /// <summary>A mouse wheel scrolls the career chips sideways when they do not fit.</summary>
    private void OnCareerWheel(object sender, MouseWheelEventArgs e)
    {
        if (CareerScroller.ScrollableWidth <= 0)
        {
            return;
        }

        CareerScroller.ScrollToHorizontalOffset(CareerScroller.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    private void OnEarlier(object sender, RoutedEventArgs e) => _model.Step(-1);

    private void OnLater(object sender, RoutedEventArgs e) => _model.Step(1);

    private void OnReroll(object sender, RoutedEventArgs e) => _model.Reroll();

    private void OnShowCostChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncing)
        {
            _model.SetShowsCost(ShowCostCheck.IsChecked == true);
        }
    }

    private void OnCopy(object sender, RoutedEventArgs e) => _model.Copy();

    private void OnSave(object sender, RoutedEventArgs e) => _model.Save(this);

    private void OnShare(object sender, RoutedEventArgs e) => _model.Share(new WindowInteropHelper(this).Handle);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.C when _model.CanExport && Keyboard.FocusedElement is not TextBox:
                    _model.Copy();
                    e.Handled = true;
                    break;
                case Key.S when _model.CanExport:
                    _model.Save(this);
                    e.Handled = true;
                    break;
                case Key.R when !_model.IsEmpty:
                    _model.Reroll();
                    e.Handled = true;
                    break;
            }
        }
        else if (modifiers == ModifierKeys.None && _model.Kind != ShareKind.Career && e.Key is Key.Left or Key.Right)
        {
            _model.Step(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
    }

    /// <summary>What the card says, for screen readers.</summary>
    private static string Spoken(ShareCardContent? content)
    {
        if (content is null)
        {
            return string.Empty;
        }

        var parts = new List<string> { content.Range };
        if (content.IsEmpty)
        {
            parts.Add(content.EmptyText);
        }
        else
        {
            parts.Add($"{content.HeroEyebrow} {content.Hero.Number}{content.Hero.Unit}");
            if (content.Cost is { } cost)
            {
                parts.Add(cost);
            }

            if (content.Champion is { } champion)
            {
                parts.Add(string.Join(' ', new[] { champion.Eyebrow, champion.Name, champion.Title?.Title, champion.Title?.Motto }.Where(s => s is not null)));
            }

            parts.AddRange(content.Rows.Select(r => $"{r.Name} {r.Value}"));
            parts.AddRange(content.Stats.Select(s => $"{s.Label} {s.Value}"));
        }

        return string.Join("，", parts);
    }
}
