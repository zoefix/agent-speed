namespace AgentSpeed.Core.Remote;

/// <summary>
/// How one host's commands start: the system <c>ssh</c> to its destination (REMOTE 4.1), or <c>wsl.exe</c> into its distro
/// (REMOTE 12.2), with the status each transport reports when it is missing and its rules for reading a failure.
/// </summary>
internal sealed class RemoteLaunch
{
    private readonly RemoteHost _host;
    private readonly RemoteEnvironment _environment;

    private RemoteLaunch(RemoteHost host, RemoteEnvironment environment)
    {
        _host = host;
        _environment = environment;
        Executable = host.IsWsl ? environment.WslExecutable : environment.SshExecutable;
    }

    public static RemoteLaunch For(RemoteHost host, RemoteEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(environment);
        return new RemoteLaunch(host, environment);
    }

    public string Executable { get; }

    public bool IsWsl => _host.IsWsl;

    /// <summary><c>sshMissing</c> or <c>wslMissing</c>.</summary>
    public RemoteStatus MissingStatus => IsWsl ? RemoteStatus.WslMissing : RemoteStatus.SshMissing;

    public bool IsAvailable => _environment.Transport.IsAvailable(Executable);

    /// <summary>The process that runs <paramref name="remoteCommand"/> on the host; null when the destination or distro is invalid.</summary>
    public RemoteProcessRequest? Command(string remoteCommand)
    {
        ArgumentNullException.ThrowIfNull(remoteCommand);
        if (_host.WslDistro is { } distro)
        {
            return RemoteWsl.Arguments(distro, remoteCommand) is { } wsl
                ? new RemoteProcessRequest(Executable, wsl, RemoteWsl.Environment(_environment.ProcessEnvironment), OverlappedPipes: false)
                : null;
        }

        var configFile = RemoteSsh.DevelopmentConfigFile(_environment.ProcessEnvironment);
        return RemoteSsh.Arguments(_host.Destination, remoteCommand, configFile) is { } ssh
            ? new RemoteProcessRequest(Executable, ssh, RemoteSsh.Environment(_environment.ProcessEnvironment))
            : null;
    }

    /// <summary>A WSL host's distro listing (REMOTE 12.3): all installed distros, or the running ones.</summary>
    public RemoteProcessRequest List(bool running) => WslList(_environment, running);

    /// <summary><c>wsl.exe --list [--running] --quiet</c> (REMOTE 12.3).</summary>
    public static RemoteProcessRequest WslList(RemoteEnvironment environment, bool running)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return new RemoteProcessRequest(environment.WslExecutable, RemoteWsl.ListArguments(running), RemoteWsl.Environment(environment.ProcessEnvironment),
            OverlappedPipes: false);
    }

    /// <summary>How a command of this transport ended (REMOTE 4.5, 12.5).</summary>
    public RemoteStatus Classify(int exitStatus, ReadOnlySpan<byte> stderr, RemoteStage stage) =>
        IsWsl ? RemoteWsl.Classify(exitStatus, stderr, stage) : RemoteStatusClassifier.Classify(exitStatus, stderr, stage);
}
