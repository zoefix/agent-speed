using System.Text;

namespace AgentSpeed.Core.Remote;

/// <summary>
/// A WSL distro as a host (REMOTE 12): <c>wsl.exe</c> and its argument vectors, the distro name rule, the decoder of its
/// listings and messages (UTF-16LE or UTF-8), how its failures read, and the WSL share paths of the location caption.
/// </summary>
public static class RemoteWsl
{
    public const int DistroLimit = 64;

    /// <summary>A listing still running after this is ended (REMOTE 12.3).</summary>
    public static readonly TimeSpan ListLimit = TimeSpan.FromSeconds(30);

    /// <summary>How often a stopped distro is looked at again (REMOTE 12.3 step 2).</summary>
    public static readonly TimeSpan StoppedInterval = TimeSpan.FromSeconds(15);

    /// <summary>The system text of <c>unsupportedSystem</c> when WSL could not start <c>sh</c> (REMOTE 12.5).</summary>
    public const string NoShell = "no sh";

    /// <summary>Docker Desktop's and Rancher Desktop's own distros: no user agents (the <c>-data</c> ones cannot run a command).</summary>
    private static readonly string[] InternalDistros = ["docker-desktop", "docker-desktop-data", "rancher-desktop", "rancher-desktop-data"];

    private static readonly string[] SharePrefixes = [@"\\wsl$\", @"\\wsl.localhost\"];

    /// <summary><c>%SystemRoot%\System32\wsl.exe</c>.</summary>
    public static string Executable(IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var root = environment.TryGetValue("SystemRoot", out var value) && Path.IsPathFullyQualified(value)
            ? value
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows);
        return Path.Combine(root.Length > 0 ? root : @"C:\Windows", "System32", "wsl.exe");
    }

    /// <summary>1–64 characters of <c>[A-Za-z0-9._-]</c>, not starting with <c>-</c> (REMOTE 12.1).</summary>
    public static RemoteFieldIssue? DistroIssue(string? distro)
    {
        if (string.IsNullOrEmpty(distro))
        {
            return RemoteFieldIssue.Empty;
        }

        if (distro.Length > DistroLimit)
        {
            return RemoteFieldIssue.TooLong;
        }

        if (!distro.All(RemoteHostValidation.IsNameChar))
        {
            return RemoteFieldIssue.ForbiddenCharacter;
        }

        return distro[0] == '-' ? RemoteFieldIssue.LeadingDash : null;
    }

    public static bool IsValidDistro(string? distro) => DistroIssue(distro) is null;

    /// <summary>The internal distros of Docker Desktop and Rancher Desktop, which the picker leaves out.</summary>
    public static bool IsInternal(string distro) => InternalDistros.Contains(distro, StringComparer.OrdinalIgnoreCase);

    /// <summary>Distro names compare without case, as WSL compares them.</summary>
    public static bool Lists(IEnumerable<string> names, string distro) => names.Contains(distro, StringComparer.OrdinalIgnoreCase);

    /// <summary><c>--distribution &lt;distro&gt; --exec sh -c &lt;remote command&gt;</c>; null for an invalid distro.</summary>
    public static IReadOnlyList<string>? Arguments(string distro, string remoteCommand)
    {
        ArgumentNullException.ThrowIfNull(remoteCommand);
        return IsValidDistro(distro) ? ["--distribution", distro, "--exec", "sh", "-c", remoteCommand] : null;
    }

    /// <summary><c>--list --quiet</c>, with <c>--running</c> for the running distros only.</summary>
    public static IReadOnlyList<string> ListArguments(bool running) => running ? ["--list", "--running", "--quiet"] : ["--list", "--quiet"];

    /// <summary>The SSH environment (REMOTE 4.1) plus <c>WSL_UTF8=1</c>, so wsl.exe prints its own messages in UTF-8 where it can.</summary>
    public static Dictionary<string, string> Environment(IReadOnlyDictionary<string, string> baseEnvironment)
    {
        var environment = RemoteSsh.Environment(baseEnvironment);
        environment["WSL_UTF8"] = "1";
        return environment;
    }

    /// <summary>
    /// wsl.exe's output as text: UTF-16LE when it starts with <c>FF FE</c> or has a zero byte at an odd offset among its first
    /// 64 bytes, else UTF-8; at most 64 KiB, NUL characters dropped.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> output)
    {
        var bytes = output[..Math.Min(output.Length, RemoteProbeResult.MaxOutputBytes)];
        string text;
        if (IsUtf16(bytes))
        {
            var start = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? 2 : 0;
            var body = bytes[start..];
            text = Encoding.Unicode.GetString(body[..(body.Length & ~1)]);
        }
        else
        {
            text = Encoding.UTF8.GetString(bytes);
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }
        }

        return text.Replace("\0", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// The distro names of a <c>--list --quiet</c> output (REMOTE 12.3): lines trimmed, empty ones and lines that are not a valid
    /// name skipped (messages such as "There are no running distributions."), a leading <c>* </c> removed, each name once.
    /// </summary>
    public static IReadOnlyList<string> ParseDistros(ReadOnlySpan<byte> output)
    {
        var names = new List<string>();
        foreach (var raw in Decode(output).Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("* ", StringComparison.Ordinal))
            {
                line = line[2..].Trim();
            }

            if (IsValidDistro(line) && !Lists(names, line))
            {
                names.Add(line);
            }
        }

        return names;
    }

    /// <summary>The distros the add sheet offers: the installed ones in WSL's order without the internal ones (DESIGN 13).</summary>
    public static IReadOnlyList<string> Offered(IEnumerable<string> installed) => [.. installed.Where(name => !IsInternal(name))];

    /// <summary>
    /// How a WSL command ended (REMOTE 12.5): a distro WSL does not know, a distro without <c>sh</c>, then the script's own
    /// exits of 4.2 and 4.3; anything else is <c>exited</c>. SSH's exit 255 rules do not apply.
    /// </summary>
    public static RemoteStatus Classify(int exitStatus, ReadOnlySpan<byte> stderr, RemoteStage stage)
    {
        var text = Decode(stderr.Length > RemoteStatusClassifier.MaxStderrBytes ? stderr[^RemoteStatusClassifier.MaxStderrBytes..] : stderr);
        if (text.Contains("WSL_E_DISTRO_NOT_FOUND", StringComparison.Ordinal))
        {
            return RemoteStatus.DistroMissing;
        }

        if (text.Contains("execvpe", StringComparison.Ordinal))
        {
            return RemoteStatus.UnsupportedSystem(NoShell);
        }

        return stage switch
        {
            RemoteStage.Run when exitStatus == 126 || text.Contains("Permission denied", StringComparison.Ordinal)
                || text.Contains("cannot execute", StringComparison.Ordinal) => RemoteStatus.NotExecutable,
            RemoteStage.Upload when exitStatus == RemoteCommand.NoHashToolStatus => RemoteStatus.CannotVerify,
            RemoteStage.Upload when exitStatus != 0 => RemoteStatus.UploadFailed,
            _ => RemoteStatus.Exited(exitStatus),
        };
    }

    /// <summary>
    /// The distro of a path on a WSL share (<c>\\wsl$\&lt;distro&gt;\…</c> or <c>\\wsl.localhost\&lt;distro&gt;\…</c>, either slash,
    /// any case), for the location caption (DESIGN 13); null for any other path.
    /// </summary>
    public static string? DistroOfPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var normalized = path.Replace('/', '\\');
        foreach (var prefix in SharePrefixes)
        {
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = normalized[prefix.Length..];
            var end = rest.IndexOf('\\', StringComparison.Ordinal);
            var distro = end < 0 ? rest : rest[..end];
            return distro.Length > 0 ? distro : null;
        }

        return null;
    }

    private static bool IsUtf16(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return true;
        }

        var probe = Math.Min(bytes.Length, 64);
        for (var i = 1; i < probe; i += 2)
        {
            if (bytes[i] == 0)
            {
                return true;
            }
        }

        return false;
    }
}
