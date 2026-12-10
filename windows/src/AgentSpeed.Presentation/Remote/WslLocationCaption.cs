using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Remote;
using AgentSpeed.Presentation.Localization;

namespace AgentSpeed.Presentation.Remote;

/// <summary>
/// The caption of a location on a WSL share (DESIGN 13, <i>Location caption</i>): a user location under
/// <c>\\wsl$\&lt;distro&gt;\</c> or <c>\\wsl.localhost\&lt;distro&gt;\</c> suggests adding that distro as a host, where its live speed
/// can be read (REMOTE 12). The automatic entry never shows it.
/// </summary>
public static class WslLocationCaption
{
    public const string Key = "win.settings.sources.wslHint";

    /// <summary>The distro a user location lies in; null for the automatic entry and any other path.</summary>
    public static string? Distro(DataLocation location) => location.IsAutomatic ? null : RemoteWsl.DistroOfPath(location.Path);

    public static string? Text(DataLocation location, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(loc);
        return Distro(location) is { } distro ? loc.Format(Key, distro) : null;
    }
}
