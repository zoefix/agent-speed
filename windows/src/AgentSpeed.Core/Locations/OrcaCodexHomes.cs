namespace AgentSpeed.Core.Locations;

/// <summary>
/// The Codex homes Orca keeps now (METRICS 4.2 <i>Orca's Codex homes</i>): one per account signed in there, and the one older versions
/// shared between accounts. They are only read, and none is reached through a link below Orca's folders (on Windows any reparse point,
/// a junction).
/// </summary>
public sealed class OrcaCodexHomes
{
    /// <summary>Of each <c>codex-accounts</c> folder this many account folders count, in ordinal order of their names.</summary>
    public const int MaxAccounts = 256;

    private const string AccountsFolder = "codex-accounts";
    private const string HomeFolder = "home";
    private const string SessionsFolder = "sessions";

    private static readonly EnumerationOptions RealFolders = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    private OrcaCodexHomes(IReadOnlyList<string> folders) => Folders = folders;

    /// <summary>The <c>codex-accounts</c> folders that exist: the desktop app's, then the headless runtime's (macOS, Linux).</summary>
    public IReadOnlyList<string> AccountFolders { get; private init; } = [];

    /// <summary>Every account's home, whether its <c>sessions</c> is a folder or a link: its <c>auth.json</c> counts either way (QUOTAS 6).</summary>
    public IReadOnlyList<string> Accounts { get; private init; } = [];

    /// <summary>
    /// The Codex roots these homes add, in list order: <c>~/.codex/sessions</c> when the default root is another folder, since Orca
    /// shares history through it, then the <c>sessions</c> folder of every home that has a real one.
    /// </summary>
    public IReadOnlyList<string> Roots { get; private init; } = [];

    /// <summary>The <c>sessions</c> of some account home is a link, so the rollouts under <c>~/.codex</c> may be any account's.</summary>
    public bool SharesHistory { get; private init; }

    /// <summary>Every folder Orca keeps such homes in, found or not.</summary>
    internal IReadOnlyList<string> Folders { get; }

    /// <summary>What Orca keeps on this computer now; without Orca one or two lookups of folders that do not exist.</summary>
    public static OrcaCodexHomes Current() => Find(
        Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), LiveMonitor.DefaultCodexRoot);

    /// <param name="environment">Reads one environment variable; null means unset.</param>
    /// <param name="defaultRoot">Codex's own root, <c>~/.codex/sessions</c> unless <c>$CODEX_HOME</c> is set.</param>
    internal static OrcaCodexHomes Find(Func<string, string?> environment, bool windows, bool macOS, string home, string defaultRoot)
    {
        var data = DataFolder(environment, windows, macOS, home);
        var folders = AccountFoldersOf(environment, windows, macOS, home).Select(LocationPaths.Normalized).ToList();
        var shared = LocationPaths.Normalized(LocationPaths.Join(windows, data, "codex-runtime-home"));
        var installed = Directory.Exists(data);
        var found = folders.Where((folder, i) => (installed || i > 0) && Directory.Exists(folder)).ToList();
        var accounts = found.SelectMany(AccountHomes).ToList();
        var runtime = Path.Combine(shared, HomeFolder);
        List<string> homes = installed && LocationPaths.IsRealFolder(runtime) ? [.. accounts, runtime] : accounts;
        var roots = homes.Select(h => Path.Combine(h, SessionsFolder)).Where(LocationPaths.IsRealFolder).ToList();
        var store = LocationPaths.Normalized(Path.Combine(home, ".codex", SessionsFolder));
        if (homes.Count > 0 && !LocationPaths.Comparer.Equals(LocationPaths.Normalized(defaultRoot), store))
        {
            roots.Insert(0, store);
        }

        return new OrcaCodexHomes([.. folders, shared])
        {
            AccountFolders = found,
            Accounts = accounts,
            Roots = roots,
            SharesHistory = accounts.Select(h => Path.Combine(h, SessionsFolder)).Any(s => Directory.Exists(s) && !LocationPaths.IsRealFolder(s)),
        };
    }

    /// <summary>Where the <c>codex-accounts</c> folders are, found or not: pure string rules of the given platform.</summary>
    internal static IReadOnlyList<string> AccountFoldersOf(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        var desktop = LocationPaths.Join(windows, DataFolder(environment, windows, macOS, home), AccountsFolder);
        return windows ? [desktop] : [desktop, LocationPaths.Join(false, home, ".local/share/orca/" + AccountsFolder)];
    }

    /// <summary>The path lies in the folder of one of these homes, also of one that is gone.</summary>
    internal bool Holds(string path) => Folders.Any(folder => LocationPaths.IsBelow(path, folder));

    private static string DataFolder(Func<string, string?> environment, bool windows, bool macOS, string home) =>
        LocationPaths.Join(windows, LocationPaths.ElectronData(environment, windows, macOS, home), "orca");

    private static List<string> AccountHomes(string accounts)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(accounts, "*", RealFolders)
                .Where(folder => !Path.GetFileName(folder.AsSpan()).StartsWith('.'))
                .Order(StringComparer.Ordinal)
                .Take(MaxAccounts)
                .Select(folder => Path.Combine(folder, HomeFolder))
                .Where(LocationPaths.IsRealFolder)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
