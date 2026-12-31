using System.Windows.Threading;
using AgentSpeed.Core;
using AgentSpeed.History;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Windows.Tests;

/// <summary>DESIGN 4b, item 3: what the window shows while the chart and a single day measure the total tokens.</summary>
public class HistoryTotalViewTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private static readonly DailyUsage[] Records =
    [
        Usage(Today, SourceKind.Codex, input: 1_000_000, output: 9_000),
        Usage(Today, SourceKind.ClaudeCode, input: 2_000_000, output: 4_000),
        Usage(Today.AddDays(-1), SourceKind.Codex, input: 500_000, output: 1_000),
    ];

    [Fact]
    public void TheChartIsNamedAfterTheTotalAndHasNoSpeedKey()
    {
        var (output, total, max) = OnStaThread(() => WithModel(model =>
        {
            var before = (model.ChartName, model.ShowsSpeedKey);
            model.SetMetric(HistoryChartMetric.Total);
            return (before, (model.ChartName, model.ShowsSpeedKey), model.Bars.Max);
        }));
        Assert.Equal(("Daily output", true), output);
        Assert.Equal(("Daily total tokens (input incl. cache + output)", false), total);
        Assert.Equal(3_013_000, max);
    }

    [Fact]
    public void ADayBySourceShowsTheTotalBeforeTheOutput()
    {
        var (total, output) = OnStaThread(() => WithModel(model =>
        {
            model.SetRange(HistoryRangeKind.Today);
            var before = Row(model);
            model.SetMetric(HistoryChartMetric.Total);
            return (Row(model), before);
        }));
        Assert.Equal(("Codex", string.Empty, "9.00k", false, false), output);
        Assert.Equal(("Claude Code", "2.00M", "4.00k", true, false), total);
    }

    [Fact]
    public void ADayByModelKeepsTheOutputAndSaysWhy()
    {
        var row = OnStaThread(() => WithModel(model =>
        {
            model.SetSource(SourceKind.Codex);
            model.SetRange(HistoryRangeKind.Today);
            model.SetMetric(HistoryChartMetric.Total);
            return Row(model);
        }));
        Assert.Equal(("gpt-a", string.Empty, "9.00k", false, true), row);
    }

    private static (string Name, string Total, string Output, bool HasTotal, bool Note) Row(HistoryViewModel model)
    {
        var row = model.Breakdown[0];
        Assert.Equal(model.BreakdownLayout, row.Columns);
        return (row.Name, row.TotalText, row.OutputText, row.Columns.ShowsTotal, model.ShowsModelNote);
    }

    private static DailyUsage Usage(DateOnly day, SourceKind source, long input, long output) =>
        new(HistoryRanges.FormatDay(day), source, new TokenTotals(2, input, Output: output), output, 10_000, 0, 1, null,
            [new ModelUsage(source == SourceKind.Codex ? "gpt-a" : "opus", 2, output, output, 10_000)]);

    private static T WithModel<T>(Func<HistoryViewModel, T> work)
    {
        var loc = new Localizer(Localizer.LoadEmbeddedTable());
        var hub = new HistoryHub();
        hub.Publish(HistoryState.Ready(DateTimeOffset.Now), Records);
        using var model = new HistoryViewModel(hub, loc, new CostDisplay(loc), Dispatcher.CurrentDispatcher);
        return work(model);
    }

    private static T OnStaThread<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return error is null ? result : throw new InvalidOperationException("The history view failed.", error);
    }
}
