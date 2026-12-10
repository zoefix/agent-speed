using AgentSpeed.Core.IO;

namespace AgentSpeed.Core.Antigravity;

/// <summary>
/// One root of Antigravity's location list (METRICS 2, 4.8): a store (or its <c>conversations</c> folder), or one of Orca's
/// session folders, whose slots are stores.
/// </summary>
internal readonly record struct AntigravityRoot(string Path, bool IsSessionFolder)
{
    public static AntigravityRoot Store(string path) => new(path, IsSessionFolder: false);

    public static AntigravityRoot SessionFolder(string path) => new(path, IsSessionFolder: true);

    /// <summary>The folder read and watched: a store's <c>conversations</c> folder, or the session folder itself.</summary>
    public string Folder => IsSessionFolder ? Path : AntigravityPaths.ConversationsOf(Path);

    public TranscriptNaming Naming => IsSessionFolder ? TranscriptNaming.AntigravitySlots : TranscriptNaming.AntigravityDatabase;
}

/// <summary>
/// Antigravity stores and conversation databases (METRICS 2, 4.8). A store is the language server's
/// <c>--app_data_dir</c> below <c>~/.gemini</c>, a T3 Code instance folder or a slot of an Orca session folder; its
/// <c>conversations</c> folder holds one database per conversation.
/// </summary>
internal static class AntigravityPaths
{
    public const string ConversationsFolder = "conversations";
    public const string DatabaseExtension = ".db";
    public const string WalSuffix = "-wal";

    /// <summary>The three stores, in this order: CLI, desktop app (and IDE 1.x, extensions), IDE 2.x.</summary>
    public static readonly string[] StoreNames = ["antigravity-cli", "antigravity", "antigravity-ide"];

    private const string BackupSuffix = "-backup";

    /// <summary>The project of a conversation in an Orca slot that names no workspace (METRICS 4.8).</summary>
    private const string OrcaProject = "orca";

    private static readonly EnumerationOptions FolderOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>
    /// The native stores below <c>~/.gemini</c>, then T3 Code's stores below <paramref name="t3Home"/> (none when null):
    /// <c>userdata/providers/antigravity/&lt;instance&gt;/antigravity-acp</c> of every instance folder that is not a link and
    /// whose store has a <c>conversations</c> folder, in ordinal order (METRICS 2, 4.8).
    /// </summary>
    public static IReadOnlyList<string> DefaultStores(string geminiFolder, string? t3Home = null)
    {
        var stores = StoreNames.Select(name => Path.Combine(geminiFolder, name)).ToList();
        if (t3Home is not null)
        {
            stores.AddRange(Folders(Path.Combine(t3Home, "userdata", "providers", "antigravity"))
                .Select(instance => Path.Combine(instance, "antigravity-acp"))
                .Where(store => Directory.Exists(ConversationsOf(store))));
        }

        return stores;
    }

    /// <summary>
    /// The folders to read: the setting alone when given, else the default stores; a store named <c>*-backup</c> (or its
    /// <c>conversations</c> folder) is never read.
    /// </summary>
    public static IReadOnlyList<string> Stores(string geminiFolder, string? setting, string? t3Home = null) =>
        [.. (setting is { Length: > 0 } ? [setting] : DefaultStores(geminiFolder, t3Home)).Select(Trim).Where(c => !IsBackupStore(c))];

    /// <summary>The automatic entry's roots (METRICS 2, 4.8): the default stores, then each Orca session folder, found or not.</summary>
    public static IReadOnlyList<AntigravityRoot> AutomaticRoots(string geminiFolder, string? t3Home, IEnumerable<string> sessionFolders) =>
        [.. Stores(geminiFolder, null, t3Home).Select(AntigravityRoot.Store), .. sessionFolders.Select(AntigravityRoot.SessionFolder)];

    /// <summary>
    /// Orca's session folders (METRICS 2, 4.8): <c>&lt;data&gt;/orca/agy-sessions</c>, <c>&lt;data&gt;</c> being Electron's app
    /// data folder, then on Windows <c>~/.gemini/sessions</c>. Pure string rules of the given platform.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static IReadOnlyList<string> OrcaSessionFolders(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        var sessions = Join(windows, Join(windows, OrcaDataFolder(environment, windows, macOS, home), "orca"), "agy-sessions");
        return windows ? [sessions, Join(true, Join(true, home, ".gemini"), "sessions")] : [sessions];
    }

    /// <summary>The slots of an Orca session folder: its folders that are not links and not <c>*-backup</c>, in ordinal order.</summary>
    public static IEnumerable<string> Slots(string sessionFolder) => Folders(sessionFolder).Where(slot => !IsBackupStore(slot));

    /// <summary>
    /// T3 Code's base folder <c>&lt;t3&gt;</c> (METRICS 4.8): <c>T3CODE_HOME</c> trimmed, <c>~</c> alone or a leading <c>~/</c> or
    /// <c>~\</c> meaning <paramref name="home"/>, when that is an absolute path (else null: T3 Code resolves it against its
    /// working folder); unset or blank, <c>~/.t3</c>. Pure string rules of the given platform.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static string? T3CodeHome(Func<string, string?> environment, bool windows, string home)
    {
        var raw = (environment("T3CODE_HOME") ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return Join(windows, home, ".t3");
        }

        if (raw == "~")
        {
            raw = home;
        }
        else if (raw.StartsWith("~/", StringComparison.Ordinal) || raw.StartsWith("~\\", StringComparison.Ordinal))
        {
            raw = Join(windows, home, raw[2..]);
        }

        return IsAbsolute(raw, windows) ? raw : null;
    }

    /// <summary>The <c>conversations</c> folder of a store; a path that already names it is used directly.</summary>
    public static string ConversationsOf(string storeOrFolder) =>
        IsConversationsFolder(storeOrFolder) ? storeOrFolder : Path.Combine(storeOrFolder, ConversationsFolder);

    public static bool IsBackupStore(string storeOrFolder)
    {
        var trimmed = Trim(storeOrFolder);
        var store = IsConversationsFolder(trimmed) ? Path.GetDirectoryName(trimmed) ?? string.Empty : trimmed;
        return Parsing.PathText.Basename(store).EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A UUID (8-4-4-4-12 hexadecimal digits, any case) followed by <c>.db</c>.</summary>
    public static bool IsDatabaseName(ReadOnlySpan<char> fileName)
    {
        if (fileName.Length != 36 + DatabaseExtension.Length
            || !fileName[36..].Equals(DatabaseExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (var i = 0; i < 36; i++)
        {
            var dash = i is 8 or 13 or 18 or 23;
            if (dash ? fileName[i] != '-' : !char.IsAsciiHexDigit(fileName[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The conversation id: the database file name without <c>.db</c>.</summary>
    public static string ConversationId(string databasePath)
    {
        var name = Path.GetFileName(databasePath);
        return name.EndsWith(DatabaseExtension, StringComparison.OrdinalIgnoreCase) ? name[..^DatabaseExtension.Length] : name;
    }

    /// <summary>
    /// The store folder name of a conversation database (<c>antigravity-cli</c> for
    /// <c>~/.gemini/antigravity-cli/conversations/&lt;id&gt;.db</c>), or <c>orca</c> for a store directly in a folder named
    /// <c>agy-sessions</c>, or in <c>sessions</c> inside <c>.gemini</c> (an Orca slot, however its root was given), shown as the
    /// project when the conversation names no workspace; null when the database is not inside a <c>conversations</c> folder.
    /// </summary>
    public static string? StoreNameOf(string databasePath)
    {
        var conversations = Path.GetDirectoryName(databasePath);
        if (conversations is null || !IsConversationsFolder(conversations))
        {
            return null;
        }

        var store = Path.GetDirectoryName(conversations) ?? string.Empty;
        var name = Parsing.PathText.Basename(store);
        return name.Length == 0 ? null : IsOrcaSessionFolder(Path.GetDirectoryName(store) ?? string.Empty) ? OrcaProject : name;
    }

    /// <summary>The database a watcher path belongs to: the path itself, or the database of a <c>-wal</c> file.</summary>
    public static string DatabaseOf(string path) =>
        path.EndsWith(DatabaseExtension + WalSuffix, StringComparison.OrdinalIgnoreCase) ? path[..^WalSuffix.Length] : path;

    private static bool IsConversationsFolder(string path) => IsNamed(path, ConversationsFolder);

    /// <summary>A folder named like one of Orca's session folders: <c>agy-sessions</c>, or <c>sessions</c> inside <c>.gemini</c>.</summary>
    private static bool IsOrcaSessionFolder(string folder) =>
        IsNamed(folder, "agy-sessions") || (IsNamed(folder, "sessions") && IsNamed(Path.GetDirectoryName(folder) ?? string.Empty, ".gemini"));

    private static bool IsNamed(string path, string name) => Parsing.PathText.Basename(path).Equals(name, StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => path.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed : path;

    /// <summary>The folders directly in <paramref name="parent"/> that are not links, in ordinal order; none when it cannot be listed.</summary>
    private static List<string> Folders(string parent)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(parent, "*", FolderOptions).Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// <c>&lt;data&gt;</c> of METRICS 4.8: Windows <c>%APPDATA%</c> trimmed (unset or blank: <c>~\AppData\Roaming</c>), macOS
    /// <c>~/Library/Application Support</c>, Linux <c>$XDG_CONFIG_HOME</c> trimmed (unset or blank: <c>~/.config</c>).
    /// </summary>
    private static string OrcaDataFolder(Func<string, string?> environment, bool windows, bool macOS, string home)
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

    private static string Join(bool windows, string parent, string child)
    {
        if (parent.Length == 0)
        {
            return child;
        }

        var separator = windows ? '\\' : '/';
        return parent[^1] is '/' or '\\' ? parent + child : parent + separator + child;
    }

    private static bool IsAbsolute(string path, bool windows)
    {
        if (!windows)
        {
            return path.StartsWith('/');
        }

        var p = path.Replace('/', '\\');
        return p.StartsWith(@"\\", StringComparison.Ordinal)
            || (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\');
    }
}
