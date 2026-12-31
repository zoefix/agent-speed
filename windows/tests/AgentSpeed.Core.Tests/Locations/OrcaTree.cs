using System.Diagnostics;
using System.Text.Json;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;

namespace AgentSpeed.Core.Tests.Locations;

/// <summary>A theory whose tree has a symbolic link to a file; skipped where the user may not create one.</summary>
public sealed class FileLinkTheoryAttribute : TheoryAttribute
{
    public FileLinkTheoryAttribute()
    {
        if (!OrcaTree.CanLinkFiles)
        {
            Skip = "Needs the right to create symbolic links to files (Windows: developer mode)";
        }
    }
}

/// <summary>
/// The folders, links and rollouts of codex-homes-expected.json in a scratch folder (METRICS 4.2): <c>home</c> is the user's folder,
/// <c>data</c> Electron's app data folder. A folder link is a junction on Windows.
/// </summary>
internal sealed class OrcaTree : IDisposable
{
    public const string Store = "home/.codex/sessions";
    public const string Accounts = "data/orca/codex-accounts";

    private static readonly Lazy<bool> FileLinks = new(TryLinkFile);

    private readonly TempDirectory _temp = new();
    private readonly Dictionary<string, ulong> _files = new(LocationPaths.Comparer);
    private ulong _lastFile;

    public OrcaTree() => Folder("home");

    public static bool CanLinkFiles => FileLinks.Value;

    /// <summary>Tells the tree's files apart: null asks the file system, which only Windows can; elsewhere the steps say which names are one file.</summary>
    public Func<string, FileIdentity?>? Identity => OperatingSystem.IsWindows()
        ? null
        : path => _files.TryGetValue(path, out var file) ? new FileIdentity(0, 1, file) : null;

    public void Dispose() => _temp.Dispose();

    public string At(string relative) => _temp.Combine(relative.Split('/'));

    public string Relative(string path) => Path.GetRelativePath(_temp.Path, path).Replace(Path.DirectorySeparatorChar, '/');

    public string DefaultRoot(string? codexHome = null) => codexHome is null ? At(Store) : Path.Combine(At(codexHome), "sessions");

    /// <summary>The homes as Orca's rules for Linux find them, which any system can check.</summary>
    public OrcaCodexHomes Homes(string? codexHome = null) => OrcaCodexHomes.Find(
        name => name == "XDG_CONFIG_HOME" ? At("data") : null, windows: false, macOS: false, At("home"), DefaultRoot(codexHome));

    public SourceLocations Locations(string? codexHome = null) =>
        new(DefaultRoot(codexHome), string.Empty, string.Empty, string.Empty, []) { OrcaHomes = Homes(codexHome) };

    /// <summary>Applies a case's steps in order.</summary>
    public void Build(JsonElement steps)
    {
        foreach (var step in steps.EnumerateArray())
        {
            var (kind, path) = (step[0].GetString(), step[1].GetString()!);
            switch (kind)
            {
                case "file":
                    Write(path, [.. step[2].EnumerateArray().Select(line => line.GetString()!)]);
                    if (step.GetArrayLength() > 3)
                    {
                        File.SetLastWriteTimeUtc(At(path), DateTime.UtcNow.AddMinutes(-10).AddSeconds(step[3].GetInt32()));
                    }

                    break;
                case "folder":
                    Folder(path);
                    break;
                case "link":
                    Link(path, step[2].GetString()!);
                    break;
                case "hardlink":
                    HardLink(path, step[2].GetString()!);
                    break;
                case "remove":
                    Remove(path);
                    break;
                default:
                    throw new InvalidDataException(kind);
            }
        }
    }

    public string Folder(string path) => Directory.CreateDirectory(At(path)).FullName;

    public string Write(string path, params string[] lines)
    {
        var full = Prepared(path);
        File.WriteAllText(full, string.Concat(lines.Select(line => line + "\n")));
        _files[full] = ++_lastFile;
        return full;
    }

    public void Remove(string path)
    {
        File.Delete(At(path));
        _files.Remove(At(path));
    }

    public void HardLink(string path, string target)
    {
        var full = Prepared(path);
        if (OperatingSystem.IsWindows())
        {
            Run("cmd.exe", "/d", "/c", "mklink", "/H", full, At(target));
        }
        else
        {
            Run("/bin/ln", At(target), full);
        }

        _files[full] = _files[At(target)];
    }

    public void Link(string path, string target)
    {
        var full = Prepared(path);
        if (File.Exists(At(target)))
        {
            File.CreateSymbolicLink(full, At(target));
        }
        else if (OperatingSystem.IsWindows())
        {
            Run("cmd.exe", "/d", "/c", "mklink", "/J", full, At(target));
        }
        else
        {
            Directory.CreateSymbolicLink(full, At(target));
        }
    }

    private string Prepared(string path)
    {
        var full = At(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private static void Run(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, program + ": " + error);
    }

    private static bool TryLinkFile()
    {
        using var temp = new TempDirectory();
        try
        {
            File.CreateSymbolicLink(temp.Combine("link"), temp.WriteFile("target", string.Empty));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
