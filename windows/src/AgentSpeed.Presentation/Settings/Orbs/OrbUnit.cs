using AgentSpeed.Presentation.Orb;

namespace AgentSpeed.Presentation.Settings.Orbs;

/// <summary>
/// The unit an orb shows (DESIGN 2b <c>unit</c>, 9): token speed or the API-equivalent cost per second. Heat, tiers
/// and titles always follow tokens.
/// </summary>
public enum OrbUnit
{
    Tokens,
    Cost,
}

public static class OrbUnits
{
    public static string Key(OrbUnit unit) => unit == OrbUnit.Cost ? "cost" : "tokens";

    /// <summary>Unknown values (a newer version's) read as <see cref="OrbUnit.Tokens"/>.</summary>
    public static OrbUnit Parse(string? key) => key == "cost" ? OrbUnit.Cost : OrbUnit.Tokens;

    public static OrbUnit Toggled(this OrbUnit unit) => unit == OrbUnit.Tokens ? OrbUnit.Cost : OrbUnit.Tokens;

    /// <summary>
    /// Whether the orb's readout shows money: a <c>character</c> orb keeps tok/s whatever its stored unit, since its cost
    /// has a card of its own, and clicking it does not switch units (DESIGN 2a.6).
    /// </summary>
    public static bool ShowsMoney(this OrbDefinition orb) => orb.Unit == OrbUnit.Cost && orb.Style != OrbStyle.Character;

    /// <summary>Whether the orb's unit can be switched by a click or the accessibility action (DESIGN 9 Switching, 2a.6).</summary>
    public static bool SwitchesUnit(this OrbDefinition orb) => orb.Style != OrbStyle.Character;
}
