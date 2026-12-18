using System.Text.RegularExpressions;
using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.MinimaxCode;

internal enum MinimaxCodeRootKind : byte
{
    /// <summary>The automatic entry: the runtime's data folder and every profile folder, found again whenever roots are resolved.</summary>
    Automatic,

    /// <summary>One data folder of the automatic entry: only <c>v2/sqlite/runtime-state.sqlite</c> in it.</summary>
    DataFolder,

    /// <summary>A user location: a data folder, its <c>v2</c> folder or its <c>v2/sqlite</c> folder.</summary>
    Location,
}

/// <summary>One root of MiniMax Code's location list (METRICS 2.1, 4.24).</summary>
internal readonly record struct MinimaxCodeRoot(string Path, MinimaxCodeRootKind Kind)
{
    public static MinimaxCodeRoot Automatic { get; } = new(string.Empty, MinimaxCodeRootKind.Automatic);

    public static MinimaxCodeRoot DataFolder(string folder) => new(folder, MinimaxCodeRootKind.DataFolder);

    public static MinimaxCodeRoot Location(string folder) => new(folder, MinimaxCodeRootKind.Location);

    /// <summary>The database this root names now, if it exists; null for the automatic entry itself.</summary>
    public string? DatabaseNow => Kind switch
    {
        MinimaxCodeRootKind.DataFolder => MinimaxCodePaths.IsRegularFile(MinimaxCodePaths.DatabaseIn(Path)) ? MinimaxCodePaths.DatabaseIn(Path) : null,
        MinimaxCodeRootKind.Location => MinimaxCodePaths.DatabaseOf(Path),
        _ => null,
    };

    /// <summary>
    /// What the root names for the editing rules (METRICS 2.1): the database that exists, else where the folder would keep it,
    /// resolved. A data folder, its <c>v2</c> folder and its <c>v2/sqlite</c> folder name one <c>runtime-state.sqlite</c>.
    /// </summary>
    public string LocationKey => LocationPaths.Resolved(DatabaseNow
        ?? (Kind == MinimaxCodeRootKind.DataFolder ? MinimaxCodePaths.DatabaseIn(Path) : MinimaxCodePaths.ExpectedDatabase(Path)));
}

/// <summary>
/// Where MiniMax Code keeps its sessions (METRICS 2, 4.24): one SQLite database <c>&lt;data&gt;/v2/sqlite/runtime-state.sqlite</c>
/// per data folder. Nothing else beside it is opened.
/// </summary>
internal static partial class MinimaxCodePaths
{
    public const string DatabaseName = "runtime-state.sqlite";
    public const string WalSuffix = "-wal";

    private const string ProfilePrefix = ".minimax-";
    private const string V2Folder = "v2";
    private const string SqliteFolder = "sqlite";

    /// <summary>The automatic entry's data folders of this process's environment, in reading order.</summary>
    public static IReadOnlyList<string> AutomaticFolders() => AutomaticFolders(
        Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), OperatingSystem.IsWindows());

    /// <summary>
    /// <c>$MINIMAX_DATA_DIR</c> trimmed when not blank, else <c>$MAVIS_DATA_DIR</c>, else <c>~/.minimax</c>; then every profile
    /// folder <c>~/.minimax-&lt;profile&gt;</c> whose name the runtime accepts, in ordinal order. <c>~</c> stays the home folder
    /// whatever the variables say.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static IReadOnlyList<string> AutomaticFolders(Func<string, string?> environment, string home, bool windows)
    {
        var first = Trimmed(environment("MINIMAX_DATA_DIR")) ?? Trimmed(environment("MAVIS_DATA_DIR"))
            ?? LocationPaths.Join(windows, home, ".minimax");
        var folders = new List<string> { first };
        if (string.IsNullOrEmpty(home))
        {
            return folders;
        }

        string[] names;
        try
        {
            names = [.. Directory.EnumerateFileSystemEntries(home, ProfilePrefix + "*").Select(path => System.IO.Path.GetFileName(path))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return folders;
        }

        Array.Sort(names, StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (name.StartsWith(ProfilePrefix, StringComparison.Ordinal) && IsProfileName(name[ProfilePrefix.Length..]))
            {
                folders.Add(LocationPaths.Join(windows, home, name));
            }
        }

        return folders;
    }

    /// <summary>A profile name the runtime accepts (METRICS 4.24): <c>^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$</c>, no <c>..</c>, not ending in <c>.</c>.</summary>
    public static bool IsProfileName(string name) =>
        ProfilePattern().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal) && !name.EndsWith('.');

    /// <summary>A data folder's database.</summary>
    public static string DatabaseIn(string folder) => System.IO.Path.Combine(folder, V2Folder, SqliteFolder, DatabaseName);

    /// <summary>
    /// A user location's database: the first that exists of <c>v2/sqlite/runtime-state.sqlite</c> (a data folder),
    /// <c>sqlite/runtime-state.sqlite</c> (its <c>v2</c> folder) and <c>runtime-state.sqlite</c> (its <c>v2/sqlite</c> folder).
    /// </summary>
    public static string? DatabaseOf(string folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }

        string[] candidates =
        [
            DatabaseIn(folder),
            System.IO.Path.Combine(folder, SqliteFolder, DatabaseName),
            System.IO.Path.Combine(folder, DatabaseName),
        ];
        return candidates.FirstOrDefault(IsRegularFile);
    }

    /// <summary>Where a folder without a database would keep it, judged by its name: a <c>sqlite</c> folder, a <c>v2</c> folder or a data folder.</summary>
    public static string ExpectedDatabase(string folder)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder));
        return string.Equals(name, SqliteFolder, LocationPaths.Comparison) ? System.IO.Path.Combine(folder, DatabaseName)
            : string.Equals(name, V2Folder, LocationPaths.Comparison) ? System.IO.Path.Combine(folder, SqliteFolder, DatabaseName)
            : DatabaseIn(folder);
    }

    /// <summary>The roots of a list with the automatic entry replaced by its data folders now.</summary>
    public static List<MinimaxCodeRoot> Expand(IEnumerable<MinimaxCodeRoot> roots, Func<IReadOnlyList<string>> automaticFolders)
    {
        var expanded = new List<MinimaxCodeRoot>();
        foreach (var root in roots)
        {
            if (root.Kind == MinimaxCodeRootKind.Automatic)
            {
                expanded.AddRange(automaticFolders().Select(folder => MinimaxCodeRoot.DataFolder(LocationPaths.Normalized(folder))));
            }
            else
            {
                expanded.Add(root);
            }
        }

        return expanded;
    }

    /// <summary>
    /// The databases the roots name now, in list order, each once (resolved) and normalized, so a database keeps one path (its
    /// agent ids and history keys) however a root spelled it.
    /// </summary>
    public static List<string> Databases(IEnumerable<MinimaxCodeRoot> roots, Func<IReadOnlyList<string>> automaticFolders)
    {
        var seen = new HashSet<string>(LocationPaths.Comparer);
        var databases = new List<string>();
        foreach (var root in Expand(roots, automaticFolders))
        {
            if (root.DatabaseNow is { } database && LocationPaths.Normalized(database) is { Length: > 0 } normalized
                && seen.Add(LocationPaths.Resolved(normalized)))
            {
                databases.Add(normalized);
            }
        }

        return databases;
    }

    /// <summary>A regular file, never a symbolic link or junction (a data folder may be one, METRICS 4.24 <i>Database</i>).</summary>
    public static bool IsRegularFile(string path) => LocationPaths.IsRegularFile(path);

    /// <summary>Trimmed as Python's <c>str.strip()</c> (the runtime trims these variables); null when blank or unset.</summary>
    internal static string? Trimmed(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var start = 0;
        var end = value.Length;
        while (start < end && WorkBuddy.WorkBuddyLineReader.IsWhiteSpace(value[start]))
        {
            start++;
        }

        while (end > start && WorkBuddy.WorkBuddyLineReader.IsWhiteSpace(value[end - 1]))
        {
            end--;
        }

        return end > start ? value[start..end] : null;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProfilePattern();
}
