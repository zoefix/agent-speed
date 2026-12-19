using AgentSpeed.Core;
using AgentSpeed.Presentation.Cost;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Formatting;

/// <summary>Keep the command rate and units separate from every token or money readout.</summary>
public sealed record SkydiveText(string Rate, string Today, bool Active)
{
    public static string Duration(long seconds) =>
        FormattableString.Invariant($"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}");

    public static string Estimate(SkydiveDay day, AppSettings settings, Localizer loc, CostDisplay? cost, long? allocatedMicroUsd = null)
    {
        var credits = settings.SkydivePricing.Credits(day.ActiveSeconds);
        var text = loc.Format("win.skydive.credits", credits.ToString("N1", loc.Culture));
        if (settings.SkydiveUsdPerThousand > 0 && cost is not null)
        {
            var microUsd = allocatedMicroUsd ?? settings.SkydivePricing.MicroUsd(day.ActiveSeconds);
            text = cost.AmountText(microUsd) + " · " + text;
        }
        return text;
    }

    public string Spoken => $"Skydive · {Rate} · {Today}";

    public static string CompactRate(SkydiveActivity activity) => FormattableString.Invariant($"{activity.CommandsPerSecond:0.0} cmd/s");

    public static SkydiveText From(SkydiveActivity activity, Localizer loc) => new(
        loc.Format("win.skydive.rate", activity.CommandsPerSecond.ToString("0.0", loc.Culture)),
        loc.Format("win.skydive.today", activity.CommandsToday), activity.Active);
}
