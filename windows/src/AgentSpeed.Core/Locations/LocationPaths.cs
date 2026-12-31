namespace AgentSpeed.Core.Locations;

/// <summary>Path rules of the location lists (METRICS 2.1): normalization, resolution and "named once".</summary>
internal static class LocationPaths
{
    /// <summary>Longest path a list keeps; anything longer is not a location this app can read.</summary>
    public const int MaxPathLength = 4096;

    private const int MaxLinkDepth = 16;

    private const string ProjectsFolder = "projects";

    private static readonly char[] Separators = ['/', '\\'];

    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static StringComparison Comparison { get; } = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>An absolute path without <c>.</c> or <c>..</c> segments and without a trailing separator; null otherwise.</summary>
    public static string? Standardized(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPathLength || path.Contains('\0', StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>A root as compared: full and without a trailing separator; empty for an empty or invalid path.</summary>
    public static string Normalized(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// The real path: every existing component that is a symbolic link or junction replaced by its target, so two paths that
    /// name the same folder compare equal; components that do not exist are kept as written.
    /// </summary>
    public static string Resolved(string? path) => Resolve(Normalized(path), 0);

    /// <summary>A regular file, never a symbolic link or junction (the folders above it may be links).</summary>
    public static bool IsRegularFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Normalized paths in order, each once.</summary>
    public static List<string> Unique(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(Comparer);
        return [.. paths.Select(Normalized).Where(p => p.Length > 0 && seen.Add(p))];
    }

    /// <summary>Empty or white space only, white space as Python's <c>str.isspace()</c> (METRICS 4.9 <i>Blank</i>).</summary>
    public static bool IsBlank(string value) => value.All(WorkBuddy.WorkBuddyLineReader.IsWhiteSpace);

    /// <summary>
    /// The <c>projects</c> folder a user location names when it is a config folder or that <c>projects</c> folder (Qoder CLI,
    /// CodeBuddy Code, Command Code; METRICS 2): pure string rules of the given platform; Windows compares the name
    /// case-insensitively, like its file system.
    /// </summary>
    public static string ProjectsOf(string location, bool windows)
    {
        var trimmed = location.TrimEnd(Separators);
        var folder = trimmed.Length > 0 ? trimmed : location;
        var name = folder[(folder.LastIndexOfAny(Separators) + 1)..];
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(name, ProjectsFolder, comparison) ? folder : Join(windows, folder, ProjectsFolder);
    }

    /// <summary><paramref name="child"/> inside <paramref name="parent"/> with the given platform's separator, unless the parent ends in one.</summary>
    public static string Join(bool windows, string parent, string child) =>
        parent.Length == 0 ? child
        : parent[^1] is '/' or '\\' ? parent + child
        : parent + (windows ? '\\' : '/') + child;

    /// <summary>
    /// An absolute path of the given platform, on Windows a drive or a UNC path: pure string rules, so that a path another program
    /// stored is judged the same everywhere.
    /// </summary>
    public static bool IsAbsolute(string path, bool windows)
    {
        if (!windows)
        {
            return path.StartsWith('/');
        }

        var p = path.Replace('/', '\\');
        return p.StartsWith(@"\\", StringComparison.Ordinal)
            || (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\');
    }

    /// <summary>
    /// Electron's app data folder (METRICS 4.8), where Orca and PI-Desktop keep theirs: Windows <c>%APPDATA%</c> trimmed (unset or
    /// blank: <c>~\AppData\Roaming</c>), macOS <c>~/Library/Application Support</c>, Linux <c>$XDG_CONFIG_HOME</c> trimmed (unset or
    /// blank: <c>~/.config</c>). Pure string rules of the given platform.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static string ElectronData(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        if (windows)
        {
            return environment("APPDATA")?.Trim() is { Length: > 0 } appData ? appData : Join(true, Join(true, home, "AppData"), "Roaming");
        }

        if (macOS)
        {
            return Join(false, Join(false, home, "Library"), "Application Support");
        }

        return environment("XDG_CONFIG_HOME")?.Trim() is { Length: > 0 } config ? config : Join(false, home, ".config");
    }

    /// <summary>A folder that exists and is no symbolic link or other reparse point (a junction); the folders above it may be links.</summary>
    public static bool IsRealFolder(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary><paramref name="path"/> lies below <paramref name="folder"/>; both separators count.</summary>
    public static bool IsBelow(string path, string folder) =>
        folder.Length > 0 && path.Length > folder.Length && path.StartsWith(folder, Comparison)
        && (folder[^1] is '/' or '\\' || path[folder.Length] is '/' or '\\');

    /// <summary>Normalized roots in order, without a later root whose database resolves to the same file as an earlier one's.</summary>
    public static List<string> UniqueDatabases(IEnumerable<string> roots, Func<string, string> database)
    {
        var seen = new HashSet<string>(Comparer);
        return [.. roots.Select(Normalized).Where(root => root.Length > 0 && seen.Add(Resolved(database(root))))];
    }

    private static string Resolve(string path, int depth)
    {
        var root = path.Length > 0 ? Path.GetPathRoot(path) : null;
        if (string.IsNullOrEmpty(root) || depth > MaxLinkDepth)
        {
            return path;
        }

        var current = root;
        var parts = path[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var next = Path.Combine(current, parts[i]);
            if (LinkTargetOf(next) is { } target)
            {
                next = Resolve(Normalized(Path.GetFullPath(target, current)), depth + 1);
            }
            else if (!Exists(next))
            {
                return Path.Combine([current, .. parts[i..]]);
            }

            current = next;
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    private static string? LinkTargetOf(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) == 0)
            {
                return null;
            }

            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool Exists(string path)
    {
        try
        {
            return Path.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
