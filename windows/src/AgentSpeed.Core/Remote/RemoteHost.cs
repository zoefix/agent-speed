namespace AgentSpeed.Core.Remote;

/// <summary>
/// One remote host of the settings (REMOTE 2.1). <see cref="ExtraJson"/> keeps the members a newer version wrote, so
/// saving never drops them.
/// </summary>
public sealed record RemoteHost
{
    /// <summary>The host id of this computer (REMOTE 2.2); never a remote host's id.</summary>
    public const string LocalId = "local";

    public const string DefaultRelayFolder = "~/.cache/agent-speed";

    private readonly string? _name;
    private readonly string? _relayFolder;

    public RemoteHost(string destination, string? id = null)
    {
        Id = id ?? NewId();
        Destination = destination;
    }

    /// <summary>Upper-case UUID string, never reused.</summary>
    public string Id { get; init; }

    /// <summary>What the user would type after <c>ssh</c>; validated by <see cref="RemoteHostValidation.DestinationIssue"/>.</summary>
    public string Destination { get; init; }

    /// <summary>Custom display name (1–32 characters, trimmed); null = automatic.</summary>
    public string? Name
    {
        get => _name;
        init => _name = RemoteHostValidation.CleanName(value);
    }

    public bool Enabled { get; init; } = true;

    /// <summary>Null = <c>~/.cache/agent-speed</c>.</summary>
    public string? RelayFolder
    {
        get => _relayFolder;
        init => _relayFolder = string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>The host's Claude Code status line bridge (REMOTE 11.3); absent = false. Changing it never reconnects.</summary>
    public bool QuotaClaudeCli { get; init; }

    /// <summary>
    /// The WSL distro this host is (REMOTE 12.1); null for an SSH host. A WSL host's <see cref="Destination"/> is empty and
    /// ignored.
    /// </summary>
    public string? WslDistro { get; init; }

    /// <summary>A WSL distro of this computer, reached with <c>wsl.exe</c> (REMOTE 12).</summary>
    public bool IsWsl => WslDistro is not null;

    /// <summary>Unknown members as one JSON object text; null when there are none.</summary>
    public string? ExtraJson { get; init; }

    /// <summary>A new upper-case UUID, as the settings keep them.</summary>
    public static string NewId() => Guid.NewGuid().ToString("D").ToUpperInvariant();

    /// <summary>A host for the WSL distro <paramref name="distro"/> (REMOTE 12.1).</summary>
    public static RemoteHost Wsl(string distro, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(distro);
        return new RemoteHost(string.Empty, id) { WslDistro = distro };
    }

    /// <summary>The folder on the host, as inserted (unquoted) into the remote commands.</summary>
    public string EffectiveRelayFolder => RemoteHostValidation.NormalizedFolder(RelayFolder ?? DefaultRelayFolder);

    /// <summary>
    /// The destination (or a WSL host's distro, REMOTE 12.1) and <see cref="RelayFolder"/> pass REMOTE 2.1; otherwise the host
    /// shows <c>invalidDestination</c>.
    /// </summary>
    public bool IsConnectable => (WslDistro is { } distro ? RemoteWsl.IsValidDistro(distro) : RemoteHostValidation.DestinationIssue(Destination) is null)
        && (RelayFolder is not { } folder || RemoteHostValidation.FolderIssue(folder) is null);

    /// <summary>The host part of <see cref="Destination"/>: without <c>ssh://</c>, user and port; a WSL host's distro.</summary>
    public string AutomaticName => WslDistro switch
    {
        null => RemoteHostValidation.AutomaticName(Destination),
        "" => "WSL",
        var distro => distro.Length <= RemoteHostValidation.NameLimit ? distro : distro[..RemoteHostValidation.NameLimit],
    };

    /// <summary>What reconnects a running connection when it changes (an edit): everything but the name and the switches.</summary>
    internal (string? Distro, string Destination, string Folder) ConnectionIdentity => (WslDistro, Destination, EffectiveRelayFolder);
}
