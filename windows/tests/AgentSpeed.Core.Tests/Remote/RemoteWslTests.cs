using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using AgentSpeed.Core.Remote;

namespace AgentSpeed.Core.Tests.Remote;

/// <summary>REMOTE 12: a WSL distro as a host, with a fake <c>wsl.exe</c> instead of a real distro.</summary>
public sealed class RemoteWslTests
{
    private const string Distro = "Ubuntu-26.04";
    private const string HostId = RelayLines.HostId;
    private const string OtherId = "8C0D6B0A-1111-4222-8333-944455556667";

    private static byte[] Utf16(string text, bool bom = false) => [.. bom ? new byte[] { 0xFF, 0xFE } : [], .. Encoding.Unicode.GetBytes(text)];

    // ---- Listing output (REMOTE 12.3) ----

    [Fact]
    public void ListingsDecodeAsUtf16WithOrWithoutAByteOrderMarkAndAsUtf8()
    {
        Assert.Equal([Distro, "Debian"], RemoteWsl.ParseDistros(Utf16("Ubuntu-26.04\r\nDebian\r\n")));
        Assert.Equal([Distro, "Debian"], RemoteWsl.ParseDistros(Utf16("Ubuntu-26.04\r\nDebian\r\n", bom: true)));
        Assert.Equal([Distro, "kali-linux"], RemoteWsl.ParseDistros(Encoding.UTF8.GetBytes("Ubuntu-26.04\nkali-linux\n")));
        Assert.Equal(["Debian"], RemoteWsl.ParseDistros([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("Debian\r\n")]));
        Assert.Equal(["Ubunt"], RemoteWsl.ParseDistros(Utf16("Ubuntu")[..^1]));
        Assert.Empty(RemoteWsl.ParseDistros([]));
    }

    [Fact]
    public void ListingsSkipMessagesEmptyLinesAndTheDefaultMarker()
    {
        Assert.Empty(RemoteWsl.ParseDistros(Utf16("There are no running distributions.\r\n")));
        Assert.Empty(RemoteWsl.ParseDistros(Utf16("Windows Subsystem for Linux has no installed distributions.\r\n\r\nUse 'wsl.exe --install'.\r\n")));
        Assert.Empty(RemoteWsl.ParseDistros(Utf16("没有正在运行的分发。\r\n")));
        Assert.Equal(["Ubuntu", "Debian"], RemoteWsl.ParseDistros(Utf16("\r\n\r\n* Ubuntu\r\n  Debian  \r\n\0\0")));
        Assert.Equal(["Ubuntu"], RemoteWsl.ParseDistros(Utf16("Ubuntu\r\nubuntu\r\nMy Distro\r\n-x\r\n")));
        Assert.Equal(["Ubuntu-24.04"], RemoteWsl.ParseDistros(Encoding.UTF8.GetBytes("Ubuntu-24.04\0\n")));
    }

    [Fact]
    public void ThePickerLeavesOutDockerAndRancherDistros() =>
        Assert.Equal([Distro, "Debian"], RemoteWsl.Offered([Distro, "docker-desktop", "docker-desktop-data", "Rancher-Desktop", "rancher-desktop-data", "Debian"]));

    [Fact]
    public void DistroNamesFollowTheRule()
    {
        foreach (var name in new[] { Distro, "Ubuntu", "kali-linux", "OracleLinux_9_1", "openSUSE-Leap-15.6", new string('a', 64) })
        {
            Assert.True(RemoteWsl.IsValidDistro(name), name);
        }

        Assert.Equal(RemoteFieldIssue.Empty, RemoteWsl.DistroIssue(""));
        Assert.Equal(RemoteFieldIssue.Empty, RemoteWsl.DistroIssue(null));
        Assert.Equal(RemoteFieldIssue.TooLong, RemoteWsl.DistroIssue(new string('a', 65)));
        Assert.Equal(RemoteFieldIssue.LeadingDash, RemoteWsl.DistroIssue("-u"));
        foreach (var name in new[] { "My Distro", "a;b", "a/b", "a\\b", "$(id)", "Übuntu", "a\"b", "a'b" })
        {
            Assert.Equal(RemoteFieldIssue.ForbiddenCharacter, RemoteWsl.DistroIssue(name));
        }
    }

    // ---- Command lines (REMOTE 12.2) ----

    [Fact]
    public void CommandsRunTheSshRemoteCommandsThroughShInsideTheDistro()
    {
        using var relays = new FakeRelayBundle();
        var environment = Environment(new FakeTransport(), relays);
        var launch = RemoteLaunch.For(RemoteHost.Wsl(Distro, HostId), environment);
        Assert.Equal(@"C:\Windows\System32\wsl.exe".Replace('\\', '/'), launch.Executable.Replace('\\', '/'));
        Assert.Equal(RemoteStatus.WslMissing, launch.MissingStatus);

        var probe = RemoteCommand.Probe("~/.cache/agent-speed")!;
        var request = launch.Command(probe)!;
        Assert.Equal(launch.Executable, request.Executable);
        Assert.Equal(["--distribution", Distro, "--exec", "sh", "-c", probe], request.Arguments);
        Assert.False(request.OverlappedPipes);
        Assert.Equal("1", request.Environment["WSL_UTF8"]);
        Assert.Equal("C", request.Environment["LC_ALL"]);

        Assert.Equal(["--list", "--running", "--quiet"], launch.List(running: true).Arguments);
        Assert.Equal(["--list", "--quiet"], launch.List(running: false).Arguments);
        Assert.False(launch.List(running: true).OverlappedPipes);

        var ssh = RemoteLaunch.For(new RemoteHost("devbox", HostId), environment).Command(probe)!;
        Assert.True(ssh.OverlappedPipes);
        Assert.EndsWith("ssh.exe", ssh.Executable, StringComparison.Ordinal);
        Assert.DoesNotContain("WSL_UTF8", ssh.Environment.Keys);

        var invalid = RemoteHost.Wsl("bad name", HostId);
        Assert.False(invalid.IsConnectable);
        Assert.Null(RemoteLaunch.For(invalid, environment).Command(probe));
        Assert.Null(RemoteWsl.Arguments("-x", probe));
    }

    /// <summary>The argument vector after <c>--exec</c>, run as WSL runs it: <c>sh</c> expands the folder's <c>~</c> and the scripts work unchanged.</summary>
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void TheCommandsAfterExecWorkAsWslRunsThem()
    {
        using var home = new TempDirectory();
        using var relays = new FakeRelayBundle();
        var shellEnvironment = new Dictionary<string, string> { ["HOME"] = home.Path, ["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin" };
        var launch = RemoteLaunch.For(RemoteHost.Wsl(Distro, HostId), Environment(new FakeTransport(), relays));
        var relay = Encoding.UTF8.GetBytes("#!/bin/sh\necho \"relay $*\"\n");
        var digest = TestBytes.Sha256(relay);
        var name = "agent-speed-relay-1.7.0-x86_64-" + digest[..12];

        ShellOutcome Run(string command, byte[]? stdin = null)
        {
            var arguments = launch.Command(command)!.Arguments.SkipWhile(a => a != "--exec").Skip(1).ToList();
            Assert.Equal("sh", arguments[0]);
            return ShellRunner.Run("/bin/sh", arguments.Skip(1), stdin, shellEnvironment);
        }

        var uploaded = Run(RemoteCommand.Upload("~/.cache/agent-speed", name, digest)!, relay);
        Assert.True(uploaded.Status == 0, uploaded.Stderr);
        Assert.Equal(digest, RemoteProbeResult.UploadedHash(Encoding.UTF8.GetBytes(uploaded.Stdout)));
        var folder = home.Combine(".cache", "agent-speed");
        Assert.Equal(relay, File.ReadAllBytes(Path.Combine(folder, name)));

        var probed = Run(RemoteCommand.Probe("~/.cache/agent-speed")!);
        Assert.True(RemoteProbeResult.Parse(Encoding.UTF8.GetBytes(probed.Stdout)).HasInstalled(name, digest), probed.Stdout + probed.Stderr);

        var ran = Run(RemoteCommand.Run("~/.cache/agent-speed", name)!);
        Assert.Equal($"relay serve --folder {folder}\n", ran.Stdout);
    }

    // ---- Distro state and the connection (REMOTE 12.3, 12.4) ----

    [Fact]
    public void ARunningDistroIsCheckedThenProbedAndRun()
    {
        var listing = new Listing { Running = [Distro], Installed = [Distro] };
        using var harness = Harness(listing);
        harness.Start();
        var launched = harness.Transport.Launched;
        Assert.Equal(3, launched.Count);
        Assert.Equal(["--list", "--running", "--quiet"], launched[0].Request.Arguments);
        Assert.True(launched[1].IsProbe && launched[2].IsRun);
        Assert.Equal(["--distribution", Distro, "--exec", "sh", "-c"], launched[2].Request.Arguments.Take(5));
        Assert.EndsWith($"agent-speed ~/.cache/agent-speed {harness.Relays.X86.InstalledName}", launched[2].RemoteCommand, StringComparison.Ordinal);
        Assert.Equal([RemoteStatus.Connecting], harness.Events.Statuses());
        var run = harness.Connect();
        Assert.Equal(RemoteStatus.Connected, harness.Events.Statuses()[^1]);
        Assert.Equal(["start", "ping"], run.WrittenTypes);
    }

    [Fact]
    public void TheRelayIsInstalledThroughWslStdin()
    {
        var listing = new Listing { Running = [Distro], Installed = [Distro] };
        using var harness = Harness(listing, installed: false);
        harness.Start();
        var launched = harness.Transport.Launched;
        Assert.Equal([(false, false, false), (true, false, false), (false, true, false), (false, false, true)],
            launched.Select(p => (p.IsProbe, p.IsUpload, p.IsRun)));
        var upload = launched[2];
        Assert.Equal("--distribution", upload.Request.Arguments[0]);
        Assert.False(upload.Request.OverlappedPipes);
        Assert.Equal(File.ReadAllBytes(harness.Relays.X86.Path!), upload.WrittenData);
        Assert.True(upload.IsInputClosed);
        Assert.Contains(RemoteStatus.Installing(1), harness.Events.Statuses());
    }

    [Fact]
    public void AStoppedDistroWaitsWithoutBeingStarted()
    {
        var listing = new Listing { Installed = [Distro, "Debian"], RunningText = "There are no running distributions.\r\n", RunningStatus = -1 };
        using var harness = Harness(listing);
        harness.Start();
        Assert.Equal([["--list", "--running", "--quiet"], ["--list", "--quiet"]], harness.Transport.Launched.Select(p => p.Request.Arguments.ToArray()));
        Assert.Equal([RemoteStatus.DistroStopped], harness.Events.Statuses());
        Assert.Null(harness.Events.LastStatus!.RetryAt);
        Assert.False(RemoteStatus.DistroStopped.NeedsUser || RemoteStatus.DistroStopped.IsRetrying || RemoteStatus.DistroStopped.IsLive);

        harness.Advance(14);
        Assert.Equal(2, harness.Transport.Launched.Count);
        harness.Advance(1);
        Assert.Equal(4, harness.Transport.Launched.Count);
        Assert.DoesNotContain(harness.Transport.Launched, p => p.IsProbe);
        Assert.Equal([RemoteStatus.DistroStopped], harness.Events.Statuses());

        listing.Running = [Distro.ToLowerInvariant()];
        harness.Advance(15);
        Assert.Contains(harness.Transport.Launched, p => p.IsRun);
        Assert.Equal([RemoteStatus.DistroStopped, RemoteStatus.Connecting], harness.Events.Statuses());
    }

    [Fact]
    public void AMissingDistroNeedsTheUser()
    {
        var listing = new Listing { Installed = ["Debian"] };
        using var harness = Harness(listing);
        harness.Start();
        var status = harness.Events.LastStatus!;
        Assert.Equal(RemoteStatus.DistroMissing, status.Status);
        Assert.True(status.Status.NeedsUser);
        Assert.Equal(TimeSpan.FromMinutes(5), status.RetryAt - status.LastErrorAt);
        Assert.DoesNotContain(harness.Transport.Launched, p => p.IsProbe);
    }

    [Fact]
    public void WithoutWslExeNothingStarts()
    {
        using var harness = Harness(new Listing());
        harness.Transport.SetAvailable(false);
        harness.Start();
        Assert.Equal([RemoteStatus.WslMissing], harness.Events.Statuses());
        Assert.True(RemoteStatus.WslMissing.NeedsUser);
        Assert.Empty(harness.Transport.Launched);
    }

    [Fact]
    public void ARunEndingBecauseTheDistroStoppedShowsStoppedNotAFailure()
    {
        var listing = new Listing { Running = [Distro], Installed = [Distro] };
        using var harness = Harness(listing);
        var run = harness.Connect();
        listing.Running = [];
        run.SendStderr("The Windows Subsystem for Linux instance has terminated.\r\n");
        run.Finish(1);
        harness.Settle();
        var statuses = harness.Events.Statuses();
        Assert.Equal(RemoteStatus.DistroStopped, statuses[^1]);
        Assert.DoesNotContain(statuses, s => s.Kind == RemoteStatusKind.Exited);
    }

    [Fact]
    public void ARunEndingWhileTheDistroRunsRetriesWithBackOff()
    {
        var listing = new Listing { Running = [Distro], Installed = [Distro] };
        using var harness = Harness(listing);
        var run = harness.Connect();
        run.Finish(1);
        harness.Settle();
        Assert.Equal(RemoteStatus.Exited(1), harness.Events.Statuses()[^1]);
        Assert.Equal([5.0], harness.RetryDelays);
        var lists = harness.Transport.Launched.Count(p => p.Request.Arguments.Contains("--list"));
        Assert.Equal(2, lists);
    }

    [Fact]
    public void AHangingListingEndsAsUnreachable()
    {
        var listing = new Listing { Running = [Distro], Installed = [Distro] };
        using var harness = Harness(listing);
        var run = harness.Connect();
        listing.Hang = true;
        run.Finish(1);
        harness.Settle();
        var check = harness.Transport.Launched[^1];
        Assert.Equal(["--list", "--running", "--quiet"], check.Request.Arguments);
        harness.Advance(RemoteWsl.ListLimit.TotalSeconds - 1);
        Assert.False(check.WasTerminated);
        Assert.Equal(RemoteStatus.Connected, harness.Events.Statuses()[^1]);
        harness.Advance(1);
        Assert.True(check.WasTerminated);
        Assert.Equal(RemoteStatus.Unreachable, harness.Events.Statuses()[^1]);
        Assert.Equal([5.0], harness.RetryDelays);
    }

    [Theory]
    [InlineData(1, "There is no distribution with the supplied name.\r\nError code: Wsl/Service/WSL_E_DISTRO_NOT_FOUND\r\n", true, RemoteStage.Probe, "distroMissing")]
    [InlineData(1, "<3>WSL (12) ERROR: CreateProcessEntryCommon:574: execvpe(sh) failed: No such file or directory\n", false, RemoteStage.Probe, "unsupportedSystem")]
    [InlineData(126, "", false, RemoteStage.Run, "notExecutable")]
    [InlineData(1, "sh: 1: exec: /home/u/.cache/agent-speed/x: Permission denied\n", false, RemoteStage.Run, "notExecutable")]
    [InlineData(5, "", false, RemoteStage.Upload, "cannotVerify")]
    [InlineData(4, "", false, RemoteStage.Upload, "uploadFailed")]
    [InlineData(255, "", false, RemoteStage.Run, "exited")]
    [InlineData(255, "user@host: Permission denied (publickey).", false, RemoteStage.Probe, "exited")]
    [InlineData(255, "ssh: connect to host h port 22: Connection refused", true, RemoteStage.Probe, "exited")]
    public void WslFailuresMapToStatuses(int exit, string stderr, bool utf16, RemoteStage stage, string code)
    {
        var bytes = utf16 ? Utf16(stderr) : Encoding.UTF8.GetBytes(stderr);
        var status = RemoteWsl.Classify(exit, bytes, stage);
        Assert.Equal(code, status.Code);
        if (code == "unsupportedSystem")
        {
            Assert.Equal(RemoteWsl.NoShell, status.System);
        }
    }

    // ---- Test Connection (DESIGN 13) ----

    [Fact]
    public void TestConnectionLooksAtTheDistroFirstAndNeverStartsIt()
    {
        using var relays = new FakeRelayBundle();
        var listing = new Listing { Installed = [Distro] };
        var transport = new FakeTransport { Script = process => Answer(process, listing, relays) };
        var environment = Environment(transport, relays);
        Assert.Equal(RemoteTestOutcome.Failed(RemoteStatus.DistroStopped), RunTest(RemoteHost.Wsl(Distro, HostId), environment));
        Assert.DoesNotContain(transport.Launched, p => p.IsProbe);

        listing.Running = [Distro];
        Assert.Equal(RemoteTestOutcome.Supported("Linux x86_64", RemoteArch.X86_64), RunTest(RemoteHost.Wsl(Distro, HostId), environment));
        Assert.True(transport.Launched[^1].IsProbe);
        Assert.Equal("--distribution", transport.Launched[^1].Request.Arguments[0]);

        Assert.Equal(RemoteTestOutcome.Failed(RemoteStatus.DistroMissing), RunTest(RemoteHost.Wsl("Debian", HostId), environment));
        Assert.Equal(RemoteTestOutcome.Failed(RemoteStatus.InvalidDestination), RunTest(RemoteHost.Wsl("bad name", HostId), environment));
        transport.SetAvailable(false);
        Assert.Equal(RemoteTestOutcome.Failed(RemoteStatus.WslMissing), RunTest(RemoteHost.Wsl(Distro, HostId), environment));
    }

    // ---- The hub and the network switch (REMOTE 2.3) ----

    [Fact]
    public void TheNetworkSwitchStopsSshHostsButNotWslHosts()
    {
        using var relays = new FakeRelayBundle();
        var listing = new Listing { Running = [Distro], Installed = [Distro] };
        var transport = new FakeTransport { Script = process => Answer(process, listing, relays) };
        var events = new RemoteEventLog();
        var hub = new RemoteHub(Environment(transport, relays), events.Queue, events.Handler);
        try
        {
            hub.Update([RemoteHost.Wsl(Distro, HostId), new RemoteHost("devbox", OtherId)], networkEnabled: false, SourceSet.Of(SourceKind.Codex),
                RemoteHubTests.Prices);
            Assert.True(SpinWait.SpinUntil(() => transport.Runs.Count == 1, TimeSpan.FromSeconds(5)));
            Assert.Equal([HostId], hub.ConnectedHostIds);
            Assert.Equal(RemoteStatus.NetworkOff, events.Statuses(OtherId)[^1]);
            Assert.DoesNotContain(RemoteStatus.NetworkOff, events.Statuses(HostId));
            Assert.Contains("--distribution", transport.Runs[0].Request.Arguments);
        }
        finally
        {
            hub.StopAll();
        }
    }

    // ---- The picker's listing (DESIGN 13) ----

    [Fact]
    public void ThePickerListsTheInstalledDistros()
    {
        using var relays = new FakeRelayBundle();
        var transport = new FakeTransport
        {
            Script = process =>
            {
                process.SendStdout(Utf16("Ubuntu-26.04\r\ndocker-desktop\r\ndocker-desktop-data\r\nDebian\r\n", bom: true));
                process.Finish(0);
            },
        };
        var listing = ListDistros(Environment(transport, relays));
        Assert.Equal(RemoteWslListing.Of([Distro, "Debian"]).Distros, listing.Distros);
        Assert.False(listing.WslMissing);
        var request = Assert.Single(transport.Launched).Request;
        Assert.Equal(["--list", "--quiet"], request.Arguments);
        Assert.True(Assert.Single(transport.Launched).IsInputClosed);

        transport.SetAvailable(false);
        Assert.True(ListDistros(Environment(transport, relays)).WslMissing);
    }

    // ---- Settings (REMOTE 12.1) ----

    [Fact]
    public void WslHostsRoundTripThroughTheSettings()
    {
        var wsl = RemoteHost.Wsl(Distro, HostId) with { Name = "Work", RelayFolder = "/opt/as", QuotaClaudeCli = true, Enabled = false };
        var ssh = new RemoteHost("devbox", OtherId);
        var document = new RemoteHostsDocument([wsl, ssh]);
        var json = RemoteHostsJson.ToJson(document);
        Assert.Equal(document, RemoteHostsJson.Parse(json));
        using (var parsed = JsonDocument.Parse(json))
        {
            var hosts = parsed.RootElement.GetProperty("hosts");
            Assert.Equal(string.Empty, hosts[0].GetProperty("destination").GetString());
            Assert.Equal(Distro, hosts[0].GetProperty("wslDistro").GetString());
            Assert.False(hosts[1].TryGetProperty("wslDistro", out _));
        }

        var read = RemoteHostsJson.Parse($$"""{"version":1,"hosts":[{"id":"{{HostId}}","destination":"","wslDistro":"{{Distro}}","future":7}]}""");
        var host = Assert.Single(read.Hosts);
        Assert.True(host.IsWsl && host.IsConnectable);
        Assert.Equal(Distro, host.AutomaticName);
        Assert.Contains("\"future\":7", RemoteHostsJson.ToJson(read), StringComparison.Ordinal);

        var hostile = RemoteHostsJson.Parse($$"""{"hosts":[{"id":"{{HostId}}","destination":"devbox","wslDistro":"x; rm -rf ~"}]}""").Hosts[0];
        Assert.True(hostile.IsWsl);
        Assert.False(hostile.IsConnectable);
        var plain = RemoteHostsJson.Parse($$"""{"hosts":[{"id":"{{HostId}}","destination":"devbox","wslDistro":null}]}""").Hosts[0];
        Assert.False(plain.IsWsl);
        Assert.True(plain.IsConnectable);
    }

    [Fact]
    public void WslHostsGetTheDistroAsTheirNameAndReconnectWhenItChanges()
    {
        var first = RemoteHost.Wsl(Distro, HostId);
        var second = RemoteHost.Wsl(Distro, OtherId);
        var names = new RemoteHostsDocument([first, second]).DisplayNames();
        Assert.Equal(Distro, names[HostId]);
        Assert.Equal(Distro + " (2)", names[OtherId]);
        Assert.Equal("WSL", RemoteHost.Wsl(string.Empty).AutomaticName);
        Assert.NotEqual(first.ConnectionIdentity, (first with { WslDistro = "Debian" }).ConnectionIdentity);
        Assert.Equal(first.ConnectionIdentity, (first with { Name = "x", QuotaClaudeCli = true }).ConnectionIdentity);
        Assert.NotEqual(first.ConnectionIdentity, new RemoteHost(Distro, HostId).ConnectionIdentity);
    }

    // ---- The location caption's path rule (DESIGN 13) ----

    [Theory]
    [InlineData(@"\\wsl.localhost\Ubuntu-26.04\home\u\.gemini\antigravity", "Ubuntu-26.04")]
    [InlineData(@"\\wsl$\Ubuntu\home\u\.codex", "Ubuntu")]
    [InlineData(@"\\WSL.LOCALHOST\Debian", "Debian")]
    [InlineData("//wsl$/Ubuntu/home/u", "Ubuntu")]
    [InlineData(@"\\wsl$\", null)]
    [InlineData(@"\\wsl.localhostx\Ubuntu\home", null)]
    [InlineData(@"\\server\share\x", null)]
    [InlineData(@"C:\Users\u\.gemini", null)]
    [InlineData("/home/u/.gemini", null)]
    [InlineData("", null)]
    public void WslSharePathsNameTheirDistro(string path, string? distro) => Assert.Equal(distro, RemoteWsl.DistroOfPath(path));

    // ---- Support ----

    private static RemoteEnvironment Environment(FakeTransport transport, FakeRelayBundle relays) =>
        new(transport, relays.Bundle, new ManualScheduling(), static () => TimeZoneInfo.Utc, new Dictionary<string, string> { ["SystemRoot"] = @"C:\Windows" });

    private static ConnectionHarness Harness(Listing listing, bool installed = true) =>
        new(installed: installed, host: RemoteHost.Wsl(Distro, HostId), list: process => listing.Answer(process));

    /// <summary>Answers a listing as wsl.exe would, else the probe as an installed host.</summary>
    private static void Answer(FakeProcess process, Listing listing, FakeRelayBundle relays)
    {
        if (process.Request.Arguments.Contains("--list"))
        {
            listing.Answer(process);
        }
        else if (process.IsProbe)
        {
            process.SendStdout(ConnectionHarness.ProbeOutput(relays, installed: true));
            process.Finish(0);
        }
    }

    private static RemoteTestOutcome RunTest(RemoteHost host, RemoteEnvironment environment)
    {
        using var done = new ManualResetEventSlim();
        RemoteTestOutcome? outcome = null;
        RemoteConnectionTest.Start(host, environment, o =>
        {
            outcome = o;
            done.Set();
        });
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        return outcome!;
    }

    private static RemoteWslListing ListDistros(RemoteEnvironment environment)
    {
        using var done = new ManualResetEventSlim();
        RemoteWslListing? listing = null;
        RemoteWslList.Start(environment, l =>
        {
            listing = l;
            done.Set();
        });
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        return listing!;
    }

    /// <summary>What the fake <c>wsl.exe --list</c> prints, in UTF-16LE as the inbox wsl.exe does.</summary>
    private sealed class Listing
    {
        private readonly Lock _lock = new();
        private List<string> _running = [];

        public List<string> Running
        {
            get
            {
                lock (_lock)
                {
                    return [.. _running];
                }
            }

            set
            {
                lock (_lock)
                {
                    _running = value;
                }
            }
        }

        public List<string> Installed { get; init; } = [];

        /// <summary>Printed instead of the names when none runs.</summary>
        public string RunningText { get; init; } = string.Empty;

        public int RunningStatus { get; init; }

        /// <summary>The listing never ends (a hung WSL service).</summary>
        public bool Hang { get; set; }

        public void Answer(FakeProcess process)
        {
            if (Hang)
            {
                return;
            }

            var running = process.Request.Arguments.Contains("--running");
            var names = running ? Running : Installed;
            var text = names.Count == 0 && running ? RunningText : string.Concat(names.Select(n => n + "\r\n"));
            process.SendStdout(Utf16(text));
            process.Finish(names.Count == 0 ? RunningStatus : 0);
        }
    }
}
