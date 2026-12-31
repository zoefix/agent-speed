using System.Diagnostics;

namespace AgentSpeed.Core.Tests.Locations;

/// <summary>A test with a symbolic link to a file; skipped where the user may not create one.</summary>
public sealed class FileLinkFactAttribute : FactAttribute
{
    public FileLinkFactAttribute()
    {
        if (!Links.CanLinkFiles)
        {
            Skip = Links.NoFileLinks;
        }
    }
}

/// <summary>A theory whose tree has a symbolic link to a file; skipped where the user may not create one.</summary>
public sealed class FileLinkTheoryAttribute : TheoryAttribute
{
    public FileLinkTheoryAttribute()
    {
        if (!Links.CanLinkFiles)
        {
            Skip = Links.NoFileLinks;
        }
    }
}

/// <summary>Links between test files that need no special right: a folder link is a junction on Windows.</summary>
internal static class Links
{
    public const string NoFileLinks = "Needs the right to create symbolic links to files (Windows: developer mode)";

    private static readonly Lazy<bool> Files = new(TryLinkFile);

    public static bool CanLinkFiles => Files.Value;

    public static void ToFolder(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            Run("cmd.exe", "/d", "/c", "mklink", "/J", link, target);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }

    public static void Hard(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            Run("cmd.exe", "/d", "/c", "mklink", "/H", link, target);
        }
        else
        {
            Run("/bin/ln", target, link);
        }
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
