using System.Windows;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Orb.Gpu;
using AgentSpeed.Presentation.Tuck;
using AgentSpeed.Theme;

namespace AgentSpeed.Tuck;

/// <summary>The look of the edge handles in the current theme.</summary>
internal static class EdgeHandleLooks
{
    public static EdgeHandleLook For(OrbAppearance appearance, bool solid, bool highContrast) => new(appearance, solid, highContrast
        ? new OrbContrastColors(SystemColors.WindowTextColor.ToRgba(), SystemColors.WindowColor.ToRgba(), SystemColors.HighlightColor.ToRgba(),
            SystemColors.GrayTextColor.ToRgba())
        : (OrbContrastColors?)null);
}
