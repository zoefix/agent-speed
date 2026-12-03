namespace AgentSpeed.Core.Antigravity;

/// <summary>
/// Antigravity stores and conversation databases (METRICS 2, 4.8). A store is the language server's
/// <c>--app_data_dir</c> below <c>~/.gemini</c> or a T3 Code instance folder; its <c>conversations</c> folder holds one
/// database per conversation.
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
    /// The native stores below <c>~/.gemini</c>, then T3 Code's stores below <paramref name="t3Home"/> (none when null):
    /// <c>userdata/providers/antigravity/&lt;instance&gt;/antigravity-acp</c> of every instance folder that is not a link and
    /// whose store has a <c>conversations</c> folder, in ordinal order (METRICS 2, 4.8).
    /// </summary>
    public static IReadOnlyList<string> DefaultStores(string geminiFolder, string? t3Home = null)
    {
        var stores = StoreNames.Select(name => Path.Combine(geminiFolder, name)).ToList();
        if (t3Home is null)
        {
            return stores;
        }

        var providers = Path.Combine(t3Home, "userdata", "providers", "antigravity");
        try
        {
            foreach (var instance in Directory.EnumerateDirectories(providers, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Order(StringComparer.Ordinal))
            {
                var store = Path.Combine(instance, "antigravity-acp");
                if (Directory.Exists(ConversationsOf(store)))
                {
                    stores.Add(store);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return stores;
    }

    /// <summary>
    /// The folders to read: the setting alone when given, else the default stores; a store named <c>*-backup</c> (or its
    /// <c>conversations</c> folder) is never read.
    /// </summary>
    public static IReadOnlyList<string> Stores(string geminiFolder, string? setting, string? t3Home = null) =>
        [.. (setting is { Length: > 0 } ? [setting] : DefaultStores(geminiFolder, t3Home)).Select(Trim).Where(c => !IsBackupStore(c))];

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
    /// <c>~/.gemini/antigravity-cli/conversations/&lt;id&gt;.db</c>), shown as the project when the conversation names no
    /// workspace; null when the database is not inside a <c>conversations</c> folder.
    /// </summary>
    public static string? StoreNameOf(string databasePath)
    {
        var conversations = Path.GetDirectoryName(databasePath);
        if (conversations is null || !IsConversationsFolder(conversations))
        {
            return null;
        }

        var store = Parsing.PathText.Basename(Path.GetDirectoryName(conversations) ?? string.Empty);
        return store.Length > 0 ? store : null;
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
