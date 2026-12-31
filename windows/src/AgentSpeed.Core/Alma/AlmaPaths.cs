using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Qoder;

namespace AgentSpeed.Core.Alma;

/// <summary>
/// Where Alma keeps its data (METRICS 2, 4.25): one SQLite database <c>chat_threads.db</c> per data folder. A root of its location list
/// is such a folder, automatic or a user location; nothing else in it is opened.
/// </summary>
internal static class AlmaPaths
{
    public const string DatabaseName = "chat_threads.db";

    /// <summary>Lowercase on every platform; <c>Alma</c> is another folder where names are case-sensitive.</summary>
    private const string FolderName = "alma";

    /// <summary>The automatic entry's data folders of this process's environment, in reading order.</summary>
    public static IReadOnlyList<string> AutomaticFolders() => AutomaticFolders(
        Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>
    /// <c>$ALMA_DATA_DIR</c> exactly as it is when not empty, and no other folder; else the desktop app's folder and, on Linux, the
    /// headless server's. Pure string rules of the given platform.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static IReadOnlyList<string> AutomaticFolders(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        if (environment("ALMA_DATA_DIR") is { Length: > 0 } chosen)
        {
            return [chosen];
        }

        var app = LocationPaths.Join(windows, QoderPaths.DataFolder(environment, windows, macOS, home), FolderName);
        if (windows || macOS)
        {
            return [app];
        }

        var data = environment("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : LocationPaths.Join(false, home, ".local/share");
        return [app, LocationPaths.Join(false, data, FolderName)];
    }

    /// <summary>The database a data folder has now: a regular file, never a symbolic link (the folder may be one).</summary>
    public static string? DatabaseOf(string folder)
    {
        var database = Path.Combine(folder, DatabaseName);
        return folder.Length > 0 && LocationPaths.IsRegularFile(database) ? database : null;
    }

    /// <summary>
    /// The databases the folders have now, in list order, each once (resolved) and normalized, so a database keeps one path (its agent
    /// ids and history keys) however a folder was spelled.
    /// </summary>
    public static List<string> Databases(IEnumerable<string> folders)
    {
        var seen = new HashSet<string>(LocationPaths.Comparer);
        return [.. folders.Select(DatabaseOf).OfType<string>().Select(LocationPaths.Normalized)
            .Where(database => database.Length > 0 && seen.Add(LocationPaths.Resolved(database)))];
    }
}
