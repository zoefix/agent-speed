using System.Windows.Threading;
using AgentSpeed.Core;
using AgentSpeed.Core.Remote;
using AgentSpeed.History;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Services;

namespace AgentSpeed.Windows.Tests;

public sealed class SkydiveWorkflowTests
{
    [Fact]
    public void LiveRepricingAndHostChangesAlwaysStartFromTheRawAmounts()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                VerifyLiveAndHistory();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("Skydive workflow failed.", failure);
        }
    }

    private static void VerifyLiveAndHistory()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var day = new SkydiveDay(today, 36, 71, 118, 60, 7);
        var activity = new SkydiveActivity(36, 0, false) { Today = day };
        var settings = AppSettings.Default;
        var tokens = new TokenTotals(3, 1000, Output: 240);
        var source = new SourceStatus(SourceKind.Codex, true, "", true, 1, default, tokens, 0) { TodayCost = new(5000000) };
        var hub = new SpeedHub();
        using var speed = new SpeedModel(hub, Dispatcher.CurrentDispatcher);
        speed.ConfigureSkydive(true, settings.SkydivePricing);
        hub.PublishLive(SpeedSnapshot.Empty with { Skydive = activity, Sources = [source], TodayCost = source.TodayCost });
        Assert.Equal(7000000, speed.Snapshot.TodayCost.CostMicroUsd);
        speed.ConfigureSkydive(true, new SkydivePricing(true, 40));
        Assert.Equal(25000000, speed.Snapshot.TodayCost.CostMicroUsd);
        Assert.Equal(5000000, hub.Snapshot.Sources.Single().TodayCost.CostMicroUsd);
        speed.ConfigureSkydive(false, settings.SkydivePricing);
        Assert.Null(speed.Snapshot.Skydive);
        Assert.Equal(5000000, speed.Snapshot.TodayCost.CostMicroUsd);

        var loc = new Localizer(Localizer.LoadEmbeddedTable());
        var history = new HistoryHub();
        var remote = new DailyUsage(HistoryRanges.FormatDay(today), SourceKind.Codex, tokens, 0, 0, 0, 1, null, [])
            { Host = "other", Cost = source.TodayCost };
        history.Publish(HistoryState.Ready(DateTimeOffset.Now), [remote], [], null, [day]);
        using var model = new HistoryViewModel(history, loc, new CostDisplay(loc), Dispatcher.CurrentDispatcher);
        model.SetSource(SourceKind.Codex);
        model.SetRange(HistoryRangeKind.Today);
        Assert.Equal(7000000, model.Days.Single().Cost.MicroUsd);
        model.SetHost("other");
        Assert.Equal(5000000, model.Days.Single().Cost.MicroUsd);
        Assert.False(model.ShowSkydiveSummary);
        Assert.DoesNotContain(model.SourceOptions, item => item.IsSkydive);
        model.SetHost(RemoteHost.LocalId);
        Assert.Equal(2000000, model.Days.Single().Cost.MicroUsd);
        Assert.True(model.ShowSkydiveSummary);
        Assert.Equal(HistoryChartMetric.Cost, model.Metric);
        Assert.True(Assert.Single(model.Breakdown).OpensSkydive);
        Assert.False(model.ShowTokenPanels);
        model.SelectedSource = model.SourceOptions.Single(item => item.IsSkydive);
        Assert.Equal(6, model.Cards.Count);
        model.SetHost("other");
        Assert.False(model.IsSkydive);
        Assert.True(model.ShowTokenPanels);
        Assert.Equal(5, model.Cards.Count);
        model.SetHost(null);
        model.SetSkydive(settings with { SkydiveEnabled = false }, null);
        Assert.Equal(5000000, model.Days.Single().Cost.MicroUsd);
        Assert.False(model.ShowSkydiveSummary);
    }
}
