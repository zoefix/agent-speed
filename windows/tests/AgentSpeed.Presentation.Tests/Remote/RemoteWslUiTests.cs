using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Remote;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Remote;

namespace AgentSpeed.Presentation.Tests;

/// <summary>DESIGN 13 <i>WSL distros</i>: the statuses' words and dots, the row's label, the add sheet's draft, the master switch and the location caption.</summary>
public class RemoteWslUiTests
{
    private const string A = "8C0D6B0A-1111-4222-8333-00000000000A";
    private const string B = "8C0D6B0A-1111-4222-8333-00000000000B";
    private const string Distro = "Ubuntu-26.04";

    private static readonly Localizer En = new(Localizer.LoadEmbeddedTable(), LanguageCodes.En);
    private static readonly Localizer ZhHant = new(Localizer.LoadEmbeddedTable(), LanguageCodes.ZhHant);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheWslStatusesSaySoInWords()
    {
        Assert.Equal(En["win.remote.status.wslMissing"], RemoteStatusText.Base(RemoteStatus.WslMissing, string.Empty, En));
        Assert.Equal(En["win.remote.status.distroMissing"], RemoteStatusText.Base(RemoteStatus.DistroMissing, string.Empty, En));
        Assert.Equal("Not running — connects when the distro starts", RemoteStatusText.Base(RemoteStatus.DistroStopped, string.Empty, En));
        Assert.Equal("未執行 — 這個發行版啟動後會自動連線", RemoteStatusText.Base(RemoteStatus.DistroStopped, string.Empty, ZhHant));
        Assert.Equal(En["win.remote.word.stopped"], RemoteStatusText.Word(RemoteStatus.DistroStopped, En));
        Assert.Equal(En["remote.word.attention"], RemoteStatusText.Word(RemoteStatus.DistroMissing, En));

        // A stopped distro waits: no count-down and no tooltip about an error.
        var stopped = new RemoteHostStatus(RemoteStatus.DistroStopped, LastErrorAt: Now.AddMinutes(-3));
        Assert.Equal(En["win.remote.status.distroStopped"], RemoteStatusText.Sentence(stopped, string.Empty, 0, Now, En));
        Assert.Null(RemoteStatusText.Tooltip(stopped, Now, En));
        Assert.DoesNotContain("SSH", RemoteStatusText.Base(RemoteStatus.WslMissing, string.Empty, En), StringComparison.Ordinal);
    }

    [Fact]
    public void AStoppedDistroIsHollowAndMissingOnesNeedTheUser()
    {
        Assert.Equal(RemoteDotKind.Idle, RemoteDots.Of(RemoteStatus.DistroStopped));
        Assert.False(RemoteDots.CanRetry(RemoteStatus.DistroStopped));
        Assert.Equal(RemoteDotKind.Attention, RemoteDots.Of(RemoteStatus.DistroMissing));
        Assert.Equal(RemoteDotKind.Attention, RemoteDots.Of(RemoteStatus.WslMissing));
        Assert.True(RemoteDots.CanRetry(RemoteStatus.WslMissing));
    }

    [Fact]
    public void TheNetworkSwitchLeavesAWslHostItsOwnStatus()
    {
        var live = new RemoteHostStatus(RemoteStatus.Connected);
        var wsl = RemoteHost.Wsl(Distro, A);
        Assert.Same(live, RemoteHostStates.Effective(wsl, false, live, false));
        Assert.Equal(RemoteStatusKind.Connecting, RemoteHostStates.Effective(wsl, false, null, false).Status.Kind);
        Assert.Equal(RemoteStatusKind.NetworkOff, RemoteHostStates.Effective(new RemoteHost("devbox", B), false, live, false).Status.Kind);
        Assert.Equal(RemoteStatusKind.Disabled, RemoteHostStates.Effective(wsl with { Enabled = false }, false, live, false).Status.Kind);
        Assert.Equal(RemoteStatusKind.InvalidDestination, RemoteHostStates.Effective(RemoteHost.Wsl("bad name", A), true, live, false).Status.Kind);
    }

    [Fact]
    public void ARowSaysWslAndTheDistroWhenTheNameDiffers()
    {
        var wsl = RemoteHost.Wsl(Distro, A);
        Assert.Equal("WSL", RemoteHostLabel.Secondary(wsl, Distro));
        Assert.Equal("WSL", RemoteHostLabel.Secondary(wsl, Distro.ToLowerInvariant()));
        Assert.Equal("WSL · Ubuntu-26.04", RemoteHostLabel.Secondary(wsl, "Work"));
        Assert.Equal("WSL · Ubuntu-26.04", RemoteHostLabel.Secondary(wsl, Distro + " (2)"));
        Assert.Null(RemoteHostLabel.Secondary(new RemoteHost("devbox", B), "devbox"));
        Assert.Equal("user@devbox", RemoteHostLabel.Secondary(new RemoteHost("user@devbox", B), "devbox"));
    }

    [Fact]
    public void TheDraftBuildsAWslHost()
    {
        var draft = new RemoteHostDraft() with { IsWsl = true, Destination = "ignored host" };
        Assert.False(draft.IsValid);
        Assert.Equal(RemoteFieldIssue.Empty, draft.TargetIssue);
        Assert.Equal(string.Empty, draft.AutomaticName(RemoteHostsDocument.Empty));

        draft = draft with { Distro = Distro, Name = " " };
        Assert.True(draft.IsValid);
        var host = draft.Host(A);
        Assert.Equal(Distro, host.WslDistro);
        Assert.Equal(string.Empty, host.Destination);
        Assert.Null(host.Name);
        Assert.True(host.IsConnectable);
        Assert.Equal(Distro, draft.AutomaticName(RemoteHostsDocument.Empty));
        var taken = new RemoteHostsDocument([RemoteHost.Wsl(Distro, B)]);
        Assert.Equal(Distro + " (2)", draft.AutomaticName(taken));

        var edited = new RemoteHostDraft(host with { Name = "Work", QuotaClaudeCli = true });
        Assert.True(edited.IsWsl);
        Assert.Equal(Distro, edited.Distro);
        Assert.Equal(host with { Name = "Work", QuotaClaudeCli = true }, edited.Host());

        // An SSH draft keeps its own rules and never gets a distro.
        var ssh = new RemoteHostDraft() with { Destination = "devbox", Distro = Distro };
        Assert.True(ssh.IsValid);
        Assert.Null(ssh.Host(A).WslDistro);
    }

    [Theory]
    [InlineData(@"\\wsl.localhost\Ubuntu-26.04\home\u\.gemini\antigravity", "Ubuntu-26.04")]
    [InlineData(@"\\wsl$\Debian\home\u\.codex\sessions", "Debian")]
    [InlineData(@"C:\Users\u\.gemini\antigravity", null)]
    [InlineData(@"\\nas\home\u\.codex", null)]
    public void AUserLocationOnAWslShareSuggestsAddingItsDistro(string path, string? distro)
    {
        var location = DataLocation.At(path);
        Assert.Equal(distro, WslLocationCaption.Distro(location));
        Assert.Equal(distro is null ? null : En.Format(WslLocationCaption.Key, distro), WslLocationCaption.Text(location, En));
        Assert.Null(WslLocationCaption.Text(DataLocation.Automatic, En));
        if (distro is not null)
        {
            Assert.Contains(distro, WslLocationCaption.Text(location, ZhHant), StringComparison.Ordinal);
            Assert.Contains("遠端主機", WslLocationCaption.Text(location, ZhHant), StringComparison.Ordinal);
        }
    }
}
