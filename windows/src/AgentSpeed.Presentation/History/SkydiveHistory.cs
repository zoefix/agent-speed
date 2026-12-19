using System.Globalization;
using System.Text;
using AgentSpeed.Core;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;

namespace AgentSpeed.Presentation.History;

public enum SkydiveMetric { Commands, Activity, Cost }
public enum SkydiveColumn { Date, Commands, Results, Reasoning, Duration, Average, Peak, Estimate }

public sealed record SkydiveRow(int Index, string Date, string Commands, string Results, string Reasoning, string Duration,
    string Average, string Peak, string Estimate);

/// <summary>The local Skydive series used by the same history cards, axes and hover layer as the token sources.</summary>
public sealed class SkydiveHistory
{
    private readonly SkydivePricing _pricing;
    private readonly SkydiveDay?[] _slots;
    private readonly long[] _charges;
    private readonly Localizer _loc;
    private readonly DayRange _range;
    private readonly HistoryMoney _money;

    public SkydiveHistory(IReadOnlyList<SkydiveDay> history, DayRange range, AppSettings settings, Localizer loc, CostDisplay cost,
        SkydiveMetric metric = SkydiveMetric.Commands, SkydiveColumn sort = SkydiveColumn.Date, bool descending = true,
        DateOnly? today = null, bool? showMinutes = null)
    {
        _pricing = settings.SkydivePricing;
        _loc = loc;
        _range = range;
        _money = new HistoryMoney(cost);
        Metric = metric;
        var days = history.Where(d => range.Contains(d.Day)).ToArray();
        var total = Sum(days);
        var previousRange = HistoryRanges.Previous(range);
        var prior = Sum(history.Where(d => previousRange.Contains(d.Day)).ToArray());
        var single = range.IsSingleDay ? days.FirstOrDefault() : null;
        var hours = single?.Hours;
        var minutes = single?.MinuteActivity;
        CanChangeScale = hours is { Count: > 0 } && minutes is { Count: > 0 };
        HistoryTimeAxis? timeAxis = hours is { Count: > 0 } ? HistoryTimeAxis.Hours : null;
        if (minutes is { Count: > 0 })
        {
            var first = minutes.Keys.Min() / 5 * 5;
            var end = (minutes.Keys.Max() / 5 + 1) * 5;
            // Show a short session at a useful resolution without inventing activity outside it.
            if (timeAxis is null || (showMinutes ?? end - first <= 120))
            {
                timeAxis = new HistoryTimeAxis(first, 1, end - first);
            }
        }

        IsMinutes = timeAxis?.StepMinutes == 1;
        _slots = new SkydiveDay?[timeAxis?.Count ?? range.DayCount];
        if (timeAxis is { } scale)
        {
            foreach (var (slot, usage) in IsMinutes ? minutes! : hours!)
            {
                _slots[slot - scale.FirstMinute] = usage;
            }
        }
        else
        {
            foreach (var day in days)
            {
                _slots[range.IndexOf(day.Day)] = day;
            }
        }

        var priced = _pricing.UsdPerThousand > 0;
        string Count(long value) => value.ToString("N0", loc.Culture);
        string Rate(double value) => value.ToString("0.00", loc.Culture);
        string Estimate(SkydiveDay day) => SkydiveText.Estimate(day, settings, loc, cost);
        string Credits(SkydiveDay day) => loc.Format("win.skydive.credits", _pricing.Credits(day.ActiveSeconds).ToString("N1", loc.Culture));
        double Cost(SkydiveDay day) => priced ? _money.Value(_pricing.MicroUsd(day.ActiveSeconds)) : (double)_pricing.Credits(day.ActiveSeconds);
        string Busiest(Func<SkydiveDay, double> value)
        {
            var best = Enumerable.Range(0, _slots.Length).Where(i => _slots[i] != null)
                .OrderByDescending(i => value(_slots[i]!)).ThenByDescending(i => i).FirstOrDefault(-1);
            if (best < 0 || value(_slots[best]!) == 0)
            {
                return string.Empty;
            }
            return timeAxis is { } axis ? loc.Format("win.skydive.bestHour", axis.Label(best))
                : HistoryText.BusiestDay(_slots[best]!.Day, today ?? DateOnly.FromDateTime(DateTime.Today), loc);
        }
        SummaryCard Card(SummaryMetric kind, string label, string value, Func<SkydiveDay, double> measure, string subtitle,
            string unit = "", bool compare = false, bool rate = false)
        {
            var change = compare ? HistoryAggregator.Change(measure(total), measure(prior)) : null;
            if (change is { } ratio)
            {
                subtitle = range.IsSingleDay ? HistoryText.VersusPreviousDay(ratio, loc) : HistoryText.VersusPrevious(ratio, loc);
            }
            var spark = _slots.Select(d => d is not null ? measure(d) : rate ? (double?)null : 0).ToArray();
            var full = kind == SummaryMetric.Cost ? Estimate(total) : (unit.Length == 0 ? value : $"{value} {unit}");
            return new SummaryCard(kind, loc["win.skydive." + label], value, unit, full, subtitle, change, spark)
            {
                Note = kind == SummaryMetric.Cost ? loc["win.skydive.hint"] : rate ? loc["win.skydive.method"] : null,
                NeutralChange = kind == SummaryMetric.Cost,
            };
        }

        static double Average(SkydiveDay d) => d.Average;
        static double Peak(SkydiveDay d) => d.Peak;
        static double Commands(SkydiveDay d) => d.Commands;
        static double Active(SkydiveDay d) => d.ActiveSeconds;

        var activity = IsMinutes ? loc.Format("win.skydive.activeMinutes", minutes!.Count)
            : timeAxis.HasValue ? loc.Format("win.skydive.activeHours", hours!.Count) : HistoryText.ActiveDays(days.Length, loc);
        Summary = FormatSummary(total, settings, loc, cost);
        RateNote = (settings.SkydiveFastest ? "Fastest · " : "Default · ")
            + loc.Format("win.skydive.rateNote", _pricing.CreditsPerMinute);
        Cards = [
            Card(SummaryMetric.Output, "commands", Count(total.Commands), Commands, Busiest(Commands), compare: true),
            Card(SummaryMetric.Input, "activity", SkydiveText.Duration(total.ActiveSeconds), Active, activity),
            Card(SummaryMetric.Requests, "results", Count(total.Results), d => d.Results,
                $"{loc["win.skydive.reasoning"]} {Count(total.Reasoning)}"),
            Card(SummaryMetric.Speed, "average", Rate(total.Average), Average, Busiest(Average), "cmd/s", compare: true, rate: true),
            Card(SummaryMetric.Speed, "peak", Rate(total.Peak), Peak, Busiest(Peak), "cmd/s", rate: true),
            Card(SummaryMetric.Cost, priced ? "estimated" : "creditUnit",
                priced ? cost.AmountText(_pricing.MicroUsd(total.ActiveSeconds)) : _pricing.Credits(total.ActiveSeconds).ToString("N1", loc.Culture),
                Cost, priced ? Credits(total) : activity),
        ];

        // Allocate rounding residuals chronologically so sorting/exporting a minute breakdown
        // preserves the exact daily amount in the quota ledger and the Codex history.
        _charges = new long[_slots.Length];
        long elapsed = 0, charged = 0;
        var values = new double[_slots.Length][];
        var speeds = new double?[_slots.Length];
        var present = new bool[_slots.Length];
        var rows = new List<SkydiveRow>();
        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] is not { } d)
            {
                values[i] = [0];
                continue;
            }

            present[i] = true;
            elapsed += d.ActiveSeconds;
            var cumulative = _pricing.MicroUsd(elapsed);
            _charges[i] = timeAxis.HasValue ? cumulative - charged : _pricing.MicroUsd(d.ActiveSeconds);
            charged = cumulative;
            values[i] = [metric switch
            {
                SkydiveMetric.Activity => d.ActiveSeconds,
                SkydiveMetric.Cost => priced ? _money.Value(_charges[i]) : Cost(d),
                _ => d.Commands,
            }];
            speeds[i] = metric == SkydiveMetric.Commands ? d.Average : null;
            rows.Add(new SkydiveRow(i, timeAxis?.Label(i) ?? HistoryRanges.FormatDay(d.Day), Count(d.Commands), Count(d.Results),
                Count(d.Reasoning), SkydiveText.Duration(d.ActiveSeconds), Rate(d.Average), Rate(d.Peak), SkydiveText.Estimate(d, settings, loc, cost, _charges[i])));
        }

        Bars = new HistoryBars(range, [SourceKind.Codex], values, speeds,
            metric == SkydiveMetric.Cost ? HistoryChartMetric.Cost : HistoryChartMetric.Output, present, timeAxis: timeAxis);
        Title = loc[IsMinutes ? "win.skydive.minutely" : timeAxis.HasValue ? "win.skydive.hourly" : "win.skydive.daily"];
        HourNote = !range.IsSingleDay ? loc["win.skydive.hourlyHint"]
            : timeAxis is null ? loc["win.skydive.noHours"] : string.Empty;
        DateLabel = loc[timeAxis.HasValue ? "win.skydive.hour" : "win.skydive.date"];
        CostLabel = loc[priced ? "history.chart.cost" : "win.skydive.creditUnit"];
        ChartName = metric switch
        {
            SkydiveMetric.Activity => loc["win.skydive.activity"],
            SkydiveMetric.Cost => CostLabel,
            _ => loc["win.skydive.commands"],
        };

        double Key(SkydiveRow row)
        {
            var d = _slots[row.Index]!;
            return sort switch
            {
                SkydiveColumn.Commands => d.Commands,
                SkydiveColumn.Results => d.Results,
                SkydiveColumn.Reasoning => d.Reasoning,
                SkydiveColumn.Duration or SkydiveColumn.Estimate => d.ActiveSeconds,
                SkydiveColumn.Average => d.Average,
                SkydiveColumn.Peak => d.Peak,
                _ => row.Index,
            };
        }
        Rows = (descending ? rows.OrderByDescending(Key) : rows.OrderBy(Key)).ThenByDescending(r => r.Index).ToArray();
    }

    public static string? SummaryFor(IReadOnlyList<SkydiveDay> history, DayRange range, AppSettings settings, Localizer loc, CostDisplay cost)
    {
        var days = history.Where(d => range.Contains(d.Day)).ToArray();
        return days.Length == 0 ? null : FormatSummary(Sum(days), settings, loc, cost);
    }

    private static string FormatSummary(SkydiveDay total, AppSettings settings, Localizer loc, CostDisplay cost) =>
        $"Skydive   ·   {loc["win.skydive.commands"]} {total.Commands.ToString("N0", loc.Culture)}   ·   " +
        $"{SkydiveText.Duration(total.ActiveSeconds)}   ·   {SkydiveText.Estimate(total, settings, loc, cost)}";

    private static SkydiveDay Sum(IReadOnlyList<SkydiveDay> days) =>
        new(default, days.Sum(d => d.Commands), days.Sum(d => d.Results), days.Sum(d => d.Reasoning),
            days.Sum(d => d.ActiveSeconds), days.Count == 0 ? 0 : days.Max(d => d.PeakCommands));

    public bool IsMinutes { get; }
    public bool CanChangeScale { get; }
    public string Title { get; }
    public string HourNote { get; }
    public string DateLabel { get; }
    public string CostLabel { get; }
    public string ChartName { get; }
    public string Summary { get; }
    public string RateNote { get; }
    public SkydiveMetric Metric { get; }
    public IReadOnlyList<SummaryCard> Cards { get; }
    public HistoryBars Bars { get; }
    public IReadOnlyList<SkydiveRow> Rows { get; }

    public string Axis(double value, double step) => Metric switch
    {
        SkydiveMetric.Cost when _pricing.UsdPerThousand > 0 => _money.AxisLabel(value, step),
        SkydiveMetric.Activity => SkydiveText.Duration((long)Math.Round(value)),
        _ => value.ToString("#,0.###", _loc.Culture),
    };

    public SkydiveRow? Row(int index) => Rows.FirstOrDefault(r => r.Index == index);
    public string SlotTitle(int index) => Bars.TimeAxis is { } axis
        ? $"{HistoryText.LongDate(_range.Start, _loc)}   {axis.Label(index)} – {axis.Label(index + 1)}"
        : HistoryText.LongDate(_range.DayAt(index), _loc);

    public string Accessible(int index) => Row(index) is { } r
        ? $"{SlotTitle(index)}, {_loc["win.skydive.commands"]} {r.Commands}, {_loc["win.skydive.activity"]} {r.Duration}, " +
          $"{_loc["win.skydive.average"]} {r.Average} cmd/s, {_loc["win.skydive.peak"]} {r.Peak} cmd/s, {r.Estimate}"
        : string.Empty;

    public (string FileName, byte[] Bytes) Export()
    {
        var csv = new StringBuilder(IsMinutes ? "date,local_minute," : Bars.TimeAxis.HasValue ? "date,local_hour," : "date,");
        csv.Append("source,commands,command_results,reasoning_events,estimated_active_seconds,avg_cmd_s,peak_5s_cmd_s,credits_per_minute,estimated_credits,estimated_usd\r\n");
        foreach (var row in Rows)
        {
            var day = _slots[row.Index]!;
            var credits = _pricing.Credits(day.ActiveSeconds);
            var usd = _pricing.UsdPerThousand > 0
                ? (_charges[row.Index] / 1000000m).ToString("0.######", CultureInfo.InvariantCulture) : "";
            var time = Bars.TimeAxis.HasValue ? row.Date + "," : "";
            csv.Append(CultureInfo.InvariantCulture,
                $"{day.Day:yyyy-MM-dd},{time}skydive,{day.Commands},{day.Results},{day.Reasoning},{day.ActiveSeconds},{day.Average:0.####},{day.Peak:0.0},{_pricing.CreditsPerMinute},{credits:0.####},{usd}\r\n");
        }
        var suffix = IsMinutes ? "-minutes" : Bars.TimeAxis.HasValue ? "-hourly" : "";
        return ($"agent-speed-skydive-{_range.Start:yyyy-MM-dd}-{_range.End:yyyy-MM-dd}{suffix}.csv", HistoryCsv.Encode(csv.ToString()));
    }
}
