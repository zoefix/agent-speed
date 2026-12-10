using System.IO.Enumeration;
using AgentSpeed.Core.IO;

namespace AgentSpeed.Core.Antigravity;

/// <summary>
/// Conversation databases (METRICS 4.8): regular files directly inside a <c>conversations</c> folder whose name is a
/// UUID followed by <c>.db</c>, of a store or of every slot of an Orca session folder (no link followed below it). Each
/// database's time is the newer of the <c>.db</c> and its <c>-wal</c> (5.4).
/// </summary>
internal static class AntigravityDiscovery
{
    private static readonly EnumerationOptions ListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <param name="root">A store's <c>conversations</c> folder, or an Orca session folder when <paramref name="slots"/>.</param>
    public static List<DiscoveredFile> Enumerate(string root, int limit = TranscriptDiscovery.MaxFilesPerRoot, bool slots = false)
    {
        List<DiscoveredFile> files = slots
            ? [.. AntigravityPaths.Slots(root).Select(ConversationsIn).Where(IsFolder).SelectMany(Databases)]
            : Databases(root);
        limit = Math.Max(0, limit);
        if (files.Count > limit)
        {
            files.Sort(static (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
            files.RemoveRange(limit, files.Count - limit);
        }

        return files;
    }

    /// <summary>
    /// A watcher path of a database (or its <c>-wal</c>) directly inside <paramref name="root"/>, or with <paramref name="slots"/>
    /// directly inside the <c>conversations</c> folder of a slot of that session folder.
    /// </summary>
    public static bool IsDatabasePath(string root, string path, bool slots = false)
    {
        var database = AntigravityPaths.DatabaseOf(path);
        if (!AntigravityPaths.IsDatabaseName(Path.GetFileName(database.AsSpan())))
        {
            return false;
        }

        try
        {
            var conversations = slots ? SlotConversationsOf(root, database) : root;
            return conversations is not null
                && IsIn(conversations, database)
                && File.Exists(database)
                && (File.GetAttributes(database) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static List<DiscoveredFile> Databases(string conversations)
    {
        var names = new List<string>();
        try
        {
            var enumerable = new FileSystemEnumerable<string>(
                conversations,
                static (ref FileSystemEntry entry) => entry.ToFullPath(),
                ListOptions)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                    !entry.IsDirectory
                    && (entry.Attributes & FileAttributes.ReparsePoint) == 0
                    && AntigravityPaths.IsDatabaseName(entry.FileName),
            };
            names.AddRange(enumerable);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var files = new List<DiscoveredFile>(names.Count);
        foreach (var path in names)
        {
            if (AntigravityStamp.Of(path) is { } stamp)
            {
                files.Add(new DiscoveredFile(path, stamp.Length, stamp.LastWriteUtc));
            }
        }

        return files;
    }

    /// <summary>
    /// The <c>conversations</c> folder of the slot two levels above the database, when <see cref="Enumerate"/> reads it for
    /// <paramref name="sessionFolder"/>; null otherwise.
    /// </summary>
    private static string? SlotConversationsOf(string sessionFolder, string database)
    {
        var slot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(database)));
        return slot is not null && IsIn(sessionFolder, slot) && !AntigravityPaths.IsBackupStore(slot) && IsFolder(slot)
            && IsFolder(ConversationsIn(slot))
            ? ConversationsIn(slot)
            : null;
    }

    private static string ConversationsIn(string slot) => Path.Combine(slot, AntigravityPaths.ConversationsFolder);

    /// <summary>A folder that is not a link.</summary>
    private static bool IsFolder(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == FileAttributes.Directory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The path's parent is <paramref name="folder"/>.</summary>
    private static bool IsIn(string folder, string path)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return parent is not null
            && string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), comparison);
    }
}
