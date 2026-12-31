using System.IO.Enumeration;
using AgentSpeed.Core.IO;

namespace AgentSpeed.Core.Omp;

/// <summary>
/// omp session files (METRICS 4.7): <c>*.jsonl</c> at least one folder below a root, within the depth limit. Every file
/// or folder whose name starts with <c>.</c> (gc staging, rewrite temps) and every reparse point is skipped. Pi
/// (METRICS 4.13) uses the same rules but also takes files directly in its root (custom session folders and PI-Desktop's are flat)
/// and skips PI-Desktop's retired <c>*.revisions.jsonl</c>.
/// </summary>
internal static class OmpDiscovery
{
    private const int MaxScannedEntries = 200_000;

    public static bool IsSessionFileName(ReadOnlySpan<char> fileName) =>
        fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) && !fileName.StartsWith('.');

    /// <summary>A Pi session file, PI-Desktop's included.</summary>
    public static bool IsPiSessionFileName(ReadOnlySpan<char> fileName) =>
        IsSessionFileName(fileName) && !fileName.EndsWith(Pi.PiDesktopPaths.RetiredSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Session files under <paramref name="root"/>; when more than <paramref name="limit"/>, the newest ones.</summary>
    /// <param name="flat">Files directly in the root count too (Pi); omp needs at least one folder between them.</param>
    public static List<DiscoveredFile> Enumerate(
        string root, int limit = TranscriptDiscovery.MaxFilesPerRoot, CancellationToken cancellationToken = default, bool flat = false)
    {
        var scanCap = limit == int.MaxValue ? int.MaxValue : MaxScannedEntries;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = TranscriptDiscovery.MaxDepth,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };

        var files = new List<DiscoveredFile>();
        try
        {
            var enumerable = new FileSystemEnumerable<DiscoveredFile>(
                root,
                static (ref FileSystemEntry entry) => new DiscoveredFile(
                    entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                options)
            {
                ShouldIncludePredicate = flat ? IsFlatSessionEntry : IsNestedSessionEntry,
                ShouldRecursePredicate = static (ref FileSystemEntry entry) =>
                    (entry.Attributes & FileAttributes.ReparsePoint) == 0 && !entry.FileName.StartsWith('.'),
            };

            foreach (var file in enumerable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                files.Add(file);
                if (files.Count >= scanCap)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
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
    public static bool IsSessionPath(string root, string path, bool flat = false)
    {
        var name = Path.GetFileName(path.AsSpan());
        if (!TranscriptDiscovery.IsAcceptablePath(root, path, TranscriptNaming.Jsonl)
            || !(flat ? IsPiSessionFileName(name) : IsSessionFileName(name)))
        {
            return false;
        }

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
        return parts.Length >= (flat ? 1 : 2) && parts.All(p => !p.StartsWith('.'));
    }

    private static bool IsFlatSessionEntry(ref FileSystemEntry entry) =>
        IsSessionEntry(ref entry) && IsPiSessionFileName(entry.FileName);

    private static bool IsSessionEntry(ref FileSystemEntry entry) =>
        !entry.IsDirectory
        && (entry.Attributes & FileAttributes.ReparsePoint) == 0
        && IsSessionFileName(entry.FileName);

    private static bool IsNestedSessionEntry(ref FileSystemEntry entry) =>
        IsSessionEntry(ref entry)
        && Path.TrimEndingDirectorySeparator(entry.Directory).Length > Path.TrimEndingDirectorySeparator(entry.RootDirectory).Length;

    /// <summary>Components of <paramref name="path"/> below <paramref name="root"/>; 0 when it is not inside it.</summary>
    public static int DepthBelow(string root, string path)
    {
        if (string.IsNullOrEmpty(root))
        {
            return 0;
        }

        try
        {
            var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith("..", StringComparison.Ordinal))
            {
                return 0;
            }

            return Parsing.PathText.ComponentCount(relative);
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }
}
