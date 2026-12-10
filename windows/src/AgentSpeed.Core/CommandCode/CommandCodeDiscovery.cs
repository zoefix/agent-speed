using System.IO.Enumeration;
using AgentSpeed.Core.IO;

namespace AgentSpeed.Core.CommandCode;

/// <summary>
/// Command Code sessions (METRICS 4.22): regular transcript files exactly one folder below the root, in folders whose names do not
/// start with <c>.</c>; reparse points are skipped and nothing deeper or directly in the root is a session.
/// </summary>
internal static class CommandCodeDiscovery
{
    private const int MaxScannedEntries = 200_000;

    /// <summary>Sessions under <paramref name="root"/>; when more than <paramref name="limit"/>, the newest ones.</summary>
    public static List<DiscoveredFile> Enumerate(
        string root, int limit = TranscriptDiscovery.MaxFilesPerRoot, CancellationToken cancellationToken = default)
    {
        var scanCap = limit == int.MaxValue ? int.MaxValue : MaxScannedEntries;
        var scanned = 0;
        var folders = new List<string>();
        List(root, entry =>
        {
            if (entry.IsDirectory && CommandCodePaths.IsProjectFolderName(entry.Name))
            {
                folders.Add(entry.Path);
            }
        }, ref scanned, scanCap, cancellationToken);

        var files = new List<DiscoveredFile>();
        folders.Sort(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            List(folder, entry =>
            {
                if (!entry.IsDirectory && CommandCodePaths.IsTranscriptName(entry.Name))
                {
                    files.Add(new DiscoveredFile(entry.Path, entry.Length, entry.WriteUtc));
                }
            }, ref scanned, scanCap, cancellationToken);
        }

        limit = Math.Max(0, limit);
        if (files.Count > limit)
        {
            files.Sort(static (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
            files.RemoveRange(limit, files.Count - limit);
        }

        return files;
    }

    /// <summary>Validates a watcher-reported path with the rules of <see cref="Enumerate"/>.</summary>
    public static bool IsSessionPath(string root, string path)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(root, path);
        }
        catch (ArgumentException)
        {
            return false;
        }

        var parts = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(relative) || parts.Length != 2 || !CommandCodePaths.IsProjectFolderName(parts[0])
            || !CommandCodePaths.IsTranscriptName(parts[1]))
        {
            return false;
        }

        try
        {
            var file = Path.GetFullPath(path);
            return (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0
                && (File.GetAttributes(Path.GetDirectoryName(file)!) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Visits the entries directly in one folder that are not reparse points, until the scan cap is reached.</summary>
    private static void List(string folder, Action<Entry> visit, ref int scanned, int scanCap, CancellationToken cancellationToken)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            };
            var entries = new FileSystemEnumerable<Entry>(
                folder,
                static (ref FileSystemEntry entry) => new Entry(
                    entry.IsDirectory, entry.FileName.ToString(), entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0,
            };

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++scanned > scanCap)
                {
                    return;
                }

                visit(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private readonly record struct Entry(bool IsDirectory, string Name, string Path, long Length, DateTime WriteUtc);
}
