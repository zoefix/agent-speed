namespace AgentSpeed.Core.Remote;

/// <summary>What the add sheet's distro picker found (DESIGN 13): <c>wsl.exe</c> is missing, or the distros it offers.</summary>
public sealed record RemoteWslListing(bool WslMissing, IReadOnlyList<string> Distros)
{
    public static RemoteWslListing Missing { get; } = new(true, []);

    public static RemoteWslListing Of(IReadOnlyList<string> distros) => new(false, distros);
}

/// <summary>
/// One run of <c>wsl.exe --list --quiet</c> for the distro picker (REMOTE 12.3's decoder, DESIGN 13): the installed distros
/// in WSL's order without the internal ones. Starts nothing in WSL. The result arrives once through the completion (on a pool
/// thread); <see cref="Cancel"/> ends the process and drops it.
/// </summary>
public sealed class RemoteWslList
{
    private readonly RemoteQueue _queue = new("remote.wsl.list");
    private readonly RemoteEnvironment _environment;
    private readonly MemoryStream _stdout = new();
    private Action<RemoteWslListing>? _completion;
    private IRemoteProcess? _process;
    private IRemoteScheduledWork? _timer;

    private RemoteWslList(RemoteEnvironment environment, Action<RemoteWslListing> completion)
    {
        _environment = environment;
        _completion = completion;
    }

    public static RemoteWslList Start(Action<RemoteWslListing> completion) => Start(RemoteEnvironment.System(string.Empty), completion);

    internal static RemoteWslList Start(RemoteEnvironment environment, Action<RemoteWslListing> completion)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(completion);
        var list = new RemoteWslList(environment, completion);
        list._queue.Post(list.Launch);
        return list;
    }

    public void Cancel() => _queue.Post(() =>
    {
        _completion = null;
        End();
    });

    private void Launch()
    {
        if (_completion is null)
        {
            return;
        }

        if (!_environment.Transport.IsAvailable(_environment.WslExecutable))
        {
            Finish(RemoteWslListing.Missing);
            return;
        }

        var handlers = new RemoteProcessHandlers(
            data => _queue.Post(() =>
            {
                if (_stdout.Length < RemoteProbeResult.MaxOutputBytes)
                {
                    _stdout.Write(data, 0, (int)Math.Min(data.Length, RemoteProbeResult.MaxOutputBytes - _stdout.Length));
                }
            }),
            _ => { },
            _ => _queue.Post(Exited));
        try
        {
            _process = _environment.Transport.Launch(RemoteLaunch.WslList(_environment, running: false), handlers);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Finish(_environment.Transport.IsAvailable(_environment.WslExecutable) ? RemoteWslListing.Of([]) : RemoteWslListing.Missing);
            return;
        }

        _process.CloseInput();
        _timer = _environment.Scheduling.Schedule(_environment.Scheduling.Now + RemoteWsl.ListLimit, _queue, End);
    }

    private void Exited()
    {
        _process = null;
        _timer?.Cancel();
        _timer = null;
        Finish(RemoteWslListing.Of(RemoteWsl.Offered(RemoteWsl.ParseDistros(_stdout.GetBuffer().AsSpan(0, (int)_stdout.Length)))));
    }

    private void End()
    {
        _timer?.Cancel();
        _timer = null;
        if (_process is not { } process)
        {
            return;
        }

        process.CloseInput();
        process.Terminate();
        _environment.Scheduling.Schedule(_environment.Scheduling.Now + RemoteConnection.KillDelay, _queue, process.Kill);
    }

    private void Finish(RemoteWslListing listing)
    {
        if (_completion is not { } completion)
        {
            return;
        }

        _completion = null;
        completion(listing);
    }
}
