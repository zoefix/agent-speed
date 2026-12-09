namespace AgentSpeed.Core.Antigravity;

/// <summary>
/// Antigravity stores and conversation databases (METRICS 2, 4.8). A store is the language server's
/// <c>--app_data_dir</c> below <c>~/.gemini</c>, a T3 Code instance folder or an Orca session slot; its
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

    /// <summary>
    /// The native stores below <c>~/.gemini</c>, then T3 Code's stores below <paramref name="t3Home"/> (none when null),
    /// then Orca's per-chat session slots below <paramref name="orcaDataFolder"/> (<c>orca/agy-sessions/*</c>) and, when
    /// <paramref name="includeGeminiSessions"/> is true, <c>&lt;geminiFolder&gt;/sessions/*</c>: every direct non-link
    /// folder whose store has a <c>conversations</c> folder, in ordinal order per root (METRICS 2, 4.8).
    /// </summary>
    public static IReadOnlyList<string> DefaultStores(
        string geminiFolder,
        string? t3Home = null,
        string? orcaDataFolder = null,
        bool includeGeminiSessions = false)
    {
        var stores = StoreNames.Select(name => Path.Combine(geminiFolder, name)).ToList();
        if (t3Home is not null)
        {
            var providers = Path.Combine(t3Home, "userdata", "providers", "antigravity");
            AddSubfolderStores(stores, providers, instance => Path.Combine(instance, "antigravity-acp"));
        }

        if (orcaDataFolder is { Length: > 0 })
        {
            AddSubfolderStores(stores, Path.Combine(orcaDataFolder, "orca", "agy-sessions"), static slot => slot);
        }

        if (includeGeminiSessions)
        {
            AddSubfolderStores(stores, Path.Combine(geminiFolder, "sessions"), static slot => slot);
        }

        return stores;
    }

    private static void AddSubfolderStores(List<string> stores, string root, Func<string, string> storeOf)
    {
        try
        {
            foreach (var child in Directory.EnumerateDirectories(root, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Order(StringComparer.Ordinal))
            {
                var store = storeOf(child);
                if (!IsBackupStore(store) && Directory.Exists(ConversationsOf(store)))
                {
                    stores.Add(store);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The folders to read: the setting alone when given, else the default stores; a store named <c>*-backup</c> (or its
    /// <c>conversations</c> folder) is never read.
    /// </summary>
    public static IReadOnlyList<string> Stores(
        string geminiFolder,
        string? setting,
        string? t3Home = null,
        string? orcaDataFolder = null,
        bool includeGeminiSessions = false) =>
        [.. (setting is { Length: > 0 } ? [setting] : DefaultStores(geminiFolder, t3Home, orcaDataFolder, includeGeminiSessions)).Select(Trim).Where(c => !IsBackupStore(c))];

    /// <summary>
    /// <c>&lt;data&gt;</c> of METRICS 2 / 4.8 where Orca keeps <c>orca/agy-sessions</c>: Windows <c>%APPDATA%</c> (else
    /// <c>~/AppData/Roaming</c>), macOS <c>~/Library/Application Support</c>, Linux <c>$XDG_CONFIG_HOME</c> when non-empty
    /// else <c>~/.config</c>. Pure string rules of the given platform.
    /// </summary>
    /// <param name="environment">Reads one environment variable; null means unset.</param>
    public static string OrcaDataFolder(Func<string, string?> environment, bool windows, bool macOS, string home)
    {
        if (windows)
        {
            return environment("APPDATA") is { Length: > 0 } appData ? appData : Join(true, Join(true, home, "AppData"), "Roaming");
        }

        if (macOS)
        {
            return Join(false, Join(false, home, "Library"), "Application Support");
        }

        return environment("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Join(false, home, ".config");
    }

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
    /// What Settings displays for an Antigravity store (METRICS 4.8): native and T3 Code stores show themselves;
    /// per-chat Orca slots collapse to their <c>agy-sessions</c> or <c>.gemini/sessions</c> parent folder so Settings
    /// does not list one row per chat.
    /// </summary>
    public static string DisplayStoreOf(string storePath)
    {
        var trimmed = Trim(storePath);
        var store = IsConversationsFolder(trimmed) ? Path.GetDirectoryName(trimmed) ?? string.Empty : trimmed;
        return IsOrcaSlotStore(store) && Path.GetDirectoryName(store) is { Length: > 0 } parent ? parent : trimmed;
    }

    private static bool IsOrcaSlotStore(string storePath)
    {
        var parent = Path.GetDirectoryName(storePath);
        if (string.IsNullOrEmpty(parent))
        {
            return false;
        }

        var parentName = Parsing.PathText.Basename(parent);
        if (parentName.Equals("agy-sessions", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return parentName.Equals("sessions", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(parent) is { Length: > 0 } grandParent
            && Parsing.PathText.Basename(grandParent).Equals(".gemini", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The store folder name of a conversation database (<c>antigravity-cli</c> for
    /// <c>~/.gemini/antigravity-cli/conversations/&lt;id&gt;.db</c>, or <c>orca</c> for Orca's per-chat slots under
    /// <c>agy-sessions/&lt;slot&gt;</c> or <c>.gemini/sessions/&lt;slot&gt;</c>), shown as the project when the conversation
    /// names no workspace; null when the database is not inside a <c>conversations</c> folder.
    /// </summary>
    public static string? StoreNameOf(string databasePath)
    {
        var conversations = Path.GetDirectoryName(databasePath);
        if (conversations is null || !IsConversationsFolder(conversations))
        {
            return null;
        }

        var storePath = Path.GetDirectoryName(conversations);
        if (string.IsNullOrEmpty(storePath))
        {
            return null;
        }

        var store = Parsing.PathText.Basename(storePath);
        if (store.Length == 0)
        {
            return null;
        }

        return IsOrcaSlotStore(storePath) ? "orca" : store;
    }

    /// <summary>The database a watcher path belongs to: the path itself, or the database of a <c>-wal</c> file.</summary>
    public static string DatabaseOf(string path) =>
        path.EndsWith(DatabaseExtension + WalSuffix, StringComparison.OrdinalIgnoreCase) ? path[..^WalSuffix.Length] : path;

    private static bool IsConversationsFolder(string path) =>
        Parsing.PathText.Basename(path).Equals(ConversationsFolder, StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => path.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed : path;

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
