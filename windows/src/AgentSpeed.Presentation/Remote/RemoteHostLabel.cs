using AgentSpeed.Core.Remote;

namespace AgentSpeed.Presentation.Remote;

/// <summary>
/// What a host row shows after its name (DESIGN 13): an SSH host's destination unless it reads as the name; a WSL host
/// <c>WSL</c>, with its distro when the name is not the distro.
/// </summary>
public static class RemoteHostLabel
{
    public const string Wsl = "WSL";

    /// <summary>The secondary text; null when there is nothing to add to the name.</summary>
    public static string? Secondary(RemoteHost host, string name)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(name);
        if (host.WslDistro is { } distro)
        {
            return string.Equals(name, distro, StringComparison.OrdinalIgnoreCase) || distro.Length == 0 ? Wsl : Wsl + " · " + distro;
        }

        return string.Equals(name, host.Destination, StringComparison.Ordinal) ? null : host.Destination;
    }
}
