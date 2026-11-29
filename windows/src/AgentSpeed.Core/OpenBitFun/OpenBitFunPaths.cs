using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.OpenBitFun;

internal enum OpenBitFunRootKind : byte
{
    /// <summary>The automatic entry's ledger, <c>&lt;U&gt;/data/token_usage/records</c>.</summary>
    Ledger,

    /// <summary>The automatic entry's home, <c>~/.openbitfun</c>.</summary>
    Home,

    /// <summary>A user location: a ledger, a home, both or neither, looked up again at every rediscovery.</summary>
    Location,
}

/// <summary>One root of OpenBitFun's location list (METRICS 2.1, 4.21).</summary>
internal readonly record struct OpenBitFunRoot(string Path, OpenBitFunRootKind Kind)
{
    public static OpenBitFunRoot Ledger(string path) => new(path, OpenBitFunRootKind.Ledger);

    public static OpenBitFunRoot Home(string path) => new(path, OpenBitFunRootKind.Home);

    public static OpenBitFunRoot Location(string folder) => new(folder, OpenBitFunRootKind.Location);

    /// <summary>The ledger this root names now, if it exists.</summary>
    public string? LedgerNow => Kind switch
    {
        OpenBitFunRootKind.Ledger => OpenBitFunFiles.DirectoryExists(Path) ? Path : null,
        OpenBitFunRootKind.Location => OpenBitFunPaths.LedgerOf(Path),
        _ => null,
    };

    /// <summary>The home this root names now, if it exists.</summary>
    public string? HomeNow => Kind switch
    {
        OpenBitFunRootKind.Home => OpenBitFunFiles.DirectoryExists(Path) ? Path : null,
        OpenBitFunRootKind.Location => OpenBitFunPaths.IsHome(Path) ? Path : null,
        _ => null,
    };

    /// <summary>The folder Settings and the source row name: the automatic ledger's user data folder, else the root itself.</summary>
    public string DisplayFolder => Kind == OpenBitFunRootKind.Ledger ? OpenBitFunPaths.UserFolderOf(Path) : Path;

    /// <summary>What the root names for the editing rules (METRICS 2.1), resolved.</summary>
    public string LocationKey => Kind == OpenBitFunRootKind.Ledger ? LocationPaths.Resolved(Path) : OpenBitFunPaths.LocationKey(Path);
}

/// <summary>
/// Where OpenBitFun keeps its files (METRICS 2, 4.21): the usage ledger <c>&lt;U&gt;/data/token_usage/records</c> of its user data
/// folder and the session folders <c>&lt;H&gt;/projects/&lt;key&gt;/sessions/&lt;session id&gt;/</c> of its home.
/// </summary>
internal static class OpenBitFunPaths
{
    public const string UserRootVariable = "OPENBITFUN_USER_ROOT";
    public const string HomeVariable = "OPENBITFUN_HOME";
    public const string RecordFolder = "model-attempts";
    public const string ProjectsFolder = "projects";
    public const string SessionsFolder = "sessions";
    public const string TurnsFolder = "turns";
    public const string MetadataName = "metadata.json";

    private const string AppFolder = "openbitfun";
    private const string HomeFolder = ".openbitfun";
    private const string DataFolder = "data";
    private const string UsageFolder = "token_usage";
    private const string RecordsFolder = "records";

    /// <summary>The automatic entry's ledger and home of this process's environment, whether they exist or not.</summary>
    public static (string Ledger, string Home) Automatic() =>
        Automatic(Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), UserHome);

    /// <summary>The automatic entry's roots (METRICS 2.1): its ledger, then its home, normalized.</summary>
    public static IReadOnlyList<OpenBitFunRoot> AutomaticRoots()
    {
        var (ledger, home) = Automatic();
        return [OpenBitFunRoot.Ledger(LocationPaths.Normalized(ledger)), OpenBitFunRoot.Home(LocationPaths.Normalized(home))];
    }

    /// <summary>
    /// <c>&lt;U&gt;/data/token_usage/records</c> and <c>&lt;H&gt;</c>: <c>$OPENBITFUN_USER_ROOT</c> when not blank (as it is), else
    /// <c>&lt;config&gt;/openbitfun</c>; <c>$OPENBITFUN_HOME</c> when not blank, else <c>~/.openbitfun</c>. Pure string rules of the
    /// given platform.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static (string Ledger, string Home) Automatic(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        var user = environment(UserRootVariable) is { } root && !string.IsNullOrWhiteSpace(root)
            ? root
            : Join(windows, ConfigFolder(environment, windows, macOS, home), AppFolder);
        var obfHome = environment(HomeVariable) is { } chosen && !string.IsNullOrWhiteSpace(chosen) ? chosen : Join(windows, home, HomeFolder);
        return (Join(windows, Join(windows, Join(windows, user, DataFolder), UsageFolder), RecordsFolder), obfHome);
    }

    /// <summary>
    /// <c>&lt;config&gt;</c>: Windows <c>%APPDATA%</c>, macOS <c>~/Library/Application Support</c>, Linux <c>$XDG_CONFIG_HOME</c> when it
    /// is an absolute path, else <c>~/.config</c>.
    /// </summary>
    public static string ConfigFolder(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        if (windows)
        {
            return environment("APPDATA") is { Length: > 0 } appData ? appData : Join(true, Join(true, home, "AppData"), "Roaming");
        }

        if (macOS)
        {
            return Join(false, Join(false, home, "Library"), "Application Support");
        }

        return environment("XDG_CONFIG_HOME") is { } xdg && xdg.StartsWith('/') ? xdg : Join(false, home, ".config");
    }

    /// <summary>
    /// The ledger a folder names: <c>&lt;folder&gt;/data/token_usage/records</c> (a user data folder) or <c>&lt;folder&gt;/records</c>
    /// (its <c>token_usage</c> folder), the first that is a folder; null when neither is.
    /// </summary>
    public static string? LedgerOf(string folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }

        string[] candidates = [Path.Combine(folder, DataFolder, UsageFolder, RecordsFolder), Path.Combine(folder, RecordsFolder)];
        return candidates.FirstOrDefault(OpenBitFunFiles.DirectoryExists);
    }

    /// <summary>A home: a folder with a <c>projects</c> folder.</summary>
    public static bool IsHome(string folder) => !string.IsNullOrEmpty(folder) && OpenBitFunFiles.DirectoryExists(Path.Combine(folder, ProjectsFolder));

    /// <summary>
    /// What a location names when compared (METRICS 2.1 Editing 2), resolved: a home itself (a folder that is both too); else
    /// its ledger (a user data folder and its <c>data/token_usage</c> folder name one); else, judged by its name, where its
    /// ledger would be.
    /// </summary>
    public static string LocationKey(string folder)
    {
        if (IsHome(folder))
        {
            return LocationPaths.Resolved(folder);
        }

        if (LedgerOf(folder) is { } ledger)
        {
            return LocationPaths.Resolved(ledger);
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return LocationPaths.Resolved(string.Equals(name, UsageFolder, LocationPaths.Comparison)
            ? Path.Combine(folder, RecordsFolder)
            : Path.Combine(folder, DataFolder, UsageFolder, RecordsFolder));
    }

    /// <summary>The user data folder above <c>data/token_usage/records</c>; the path itself for any other path.</summary>
    public static string UserFolderOf(string ledger)
    {
        var usage = Parent(ledger);
        var data = Parent(usage);
        var user = Parent(data);
        return Named(ledger, RecordsFolder) && Named(usage, UsageFolder) && Named(data, DataFolder) && user.Length > 0 ? user : ledger;
    }

    /// <summary>
    /// The ledgers and homes the roots name now, each once (resolved), in list order and normalized, so a folder keeps one path
    /// (its agent ids and history keys) however a root spelled its separators.
    /// </summary>
    public static (List<string> Ledgers, List<string> Homes) Resolve(IEnumerable<OpenBitFunRoot> roots)
    {
        var ledgers = new List<string>();
        var homes = new List<string>();
        var seenLedgers = new HashSet<string>(LocationPaths.Comparer);
        var seenHomes = new HashSet<string>(LocationPaths.Comparer);
        foreach (var root in roots)
        {
            Add(root.LedgerNow, ledgers, seenLedgers);
            Add(root.HomeNow, homes, seenHomes);
        }

        return (ledgers, homes);

        static void Add(string? path, List<string> found, HashSet<string> seen)
        {
            if (path is not null && LocationPaths.Normalized(path) is { Length: > 0 } normalized && seen.Add(LocationPaths.Resolved(normalized)))
            {
                found.Add(normalized);
            }
        }
    }

    public static string SessionsOf(string home, string key) => Path.Combine(home, ProjectsFolder, key, SessionsFolder);

    private static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string Parent(string path) => path.Length == 0 ? string.Empty : Path.GetDirectoryName(path) ?? string.Empty;

    private static bool Named(string path, string name) =>
        path.Length > 0 && string.Equals(Path.GetFileName(path), name, LocationPaths.Comparison);

    /// <summary>Joins with the given platform's separator, whatever this process runs on.</summary>
    internal static string Join(bool windows, string parent, string child)
    {
        if (parent.Length == 0)
        {
            return child;
        }

        var separator = windows ? '\\' : '/';
        return parent[^1] is '/' or '\\' ? parent + child : parent + separator + child;
    }
}
