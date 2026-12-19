using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AgentSpeed.Presentation.History;

namespace AgentSpeed.History;

/// <summary>Shared column sizing for the activity table and its sort buttons.</summary>
internal sealed class SkydiveColumns : Grid
{
    public SkydiveColumns()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(87) });
        foreach (var weight in new[] { 1.12, 0.86, 1.15, 1.23, 0.95, 0.95, 2.43 })
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
        }
    }
}

internal sealed partial class HistoryWindow
{
    private void OnActivityMetric(object sender, RoutedEventArgs e)
    {
        if (!_syncingMetric && sender is RadioButton { Tag: string tag } && Enum.TryParse<SkydiveMetric>(tag, out var metric))
        {
            _model.SetActivityMetric(metric);
        }
    }

    private void OnActivityScale(object sender, RoutedEventArgs e)
    {
        if (!_syncingMetric)
        {
            _model.SetActivityScale(sender == ActivityMinutes);
        }
    }

    private void OnActivitySort(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<SkydiveColumn>(tag, out var column))
        {
            _model.SortActivity(column);
        }
    }

    private void UpdateActivitySort()
    {
        foreach (var header in ActivityHeaders.Children.OfType<Button>())
        {
            var active = header.Tag as string == _model.ActivitySort.ToString();
            if (header.Content is DockPanel panel && panel.Children[0] is TextBlock glyph)
            {
                glyph.Text = active ? _model.ActivityDescending ? "↓" : "↑" : string.Empty;
                header.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    private void OnActivityClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ActivityRows, source) is ListBoxItem { DataContext: SkydiveRow row })
        {
            OpenActivityDay(row);
        }
    }

    private void OnActivityKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ActivityRows.SelectedItem is SkydiveRow row)
        {
            OpenActivityDay(row);
            e.Handled = true;
        }
    }

    private void OpenActivityDay(SkydiveRow row)
    {
        if (!_model.IsSkydive || _model.Range.IsSingleDay)
        {
            return;
        }

        var date = _model.Range.DayAt(row.Index);
        if (date == _model.Today)
        {
            _model.SetRange(HistoryRangeKind.Today);
        }
        else if (date == _model.Today.AddDays(-1))
        {
            _model.SetRange(HistoryRangeKind.Yesterday);
        }
        else
        {
            _model.ApplyCustom(date, date);
        }
        _scroller.ScrollTo(0, ReduceMotion);
    }

    private void OnActivityEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SkydiveRow row })
        {
            Chart.LinkedIndex = row.Index;
        }
    }

    private void OnActivityLeave(object sender, MouseEventArgs e) => Chart.LinkedIndex = null;

    private void ActivateChartDay(DateOnly day)
    {
        if (!_model.IsSkydive)
        {
            Table.Reveal(day, _scroller);
            return;
        }

        if (Chart.ActiveIndex is { } index && _model.Skydive?.Row(index) is { } row)
        {
            if (!_model.Range.IsSingleDay)
            {
                OpenActivityDay(row);
                return;
            }

            ActivityRows.SelectedItem = row;
            if (ActivityRows.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
            {
                item.BringIntoView();
                item.Focus();
            }
        }
    }

    private TooltipModel ActivityTooltip(int index)
    {
        var page = _model.Skydive!;
        var row = page.Row(index)!;
        var loc = _model.Loc;
        var current = _model.Bars.CurrentIndex(_model.Today, TimeOnly.FromDateTime(DateTime.Now)) == index;
        return new TooltipModel(page.SlotTitle(index), current ? loc["history.inProgress"] : string.Empty,
        [
            new TooltipLine(loc["win.skydive.commands"], row.Commands, Strong: page.Metric == SkydiveMetric.Commands),
            new TooltipLine(loc["win.skydive.results"], row.Results),
            new TooltipLine(loc["win.skydive.reasoning"], row.Reasoning),
            new TooltipLine(loc["win.skydive.activity"], row.Duration, Strong: page.Metric == SkydiveMetric.Activity),
            new TooltipLine(loc["win.skydive.average"], row.Average + " cmd/s"),
            new TooltipLine(loc["win.skydive.peak"], row.Peak + " cmd/s"),
            new TooltipLine(page.CostLabel, row.Estimate, Strong: page.Metric == SkydiveMetric.Cost),
        ], string.Empty, string.Empty, []);
    }
}
