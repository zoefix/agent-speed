using AgentSpeed.Core.IO;

namespace AgentSpeed.Core.QianwenGo;

/// <summary>
/// Only the thread log under each account's projects (METRICS 4.23). Do not walk the bundled tools, skill
/// directories, media or snapshots under the data root. A user may also select a single account's projects.
/// </summary>
internal static class QianwenGoDiscovery
{
    public const string FileName = "thread-events.jsonl";
    private const int MaxScannedEntries = 200_000;
    // Names compare exactly, as the watcher compares them, also where the file system ignores case.
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        MatchCasing = MatchCasing.CaseSensitive,
    };

    private static bool IsProjects(string root) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(root)).Equals("projects", StringComparison.OrdinalIgnoreCase);

    private static bool IsFolderName(string name) => name.Length > 0 && name[0] != '.';

    public static List<DiscoveredFile> Enumerate(string root, int limit, CancellationToken cancellationToken)
    {
        var files = new List<DiscoveredFile>();
        var remaining = limit == int.MaxValue ? int.MaxValue : MaxScannedEntries;
        Visit(new DirectoryInfo(root), IsProjects(root) ? 2 : 0);
        limit = Math.Max(0, limit);
        if (files.Count > limit)
        {
            files.Sort(static (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
            files.RemoveRange(limit, files.Count - limit);
        }

        return files;

        // Descend only through <account>/projects/<project>/sessions/<session>.
        void Visit(DirectoryInfo folder, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (depth == 5)
                {
                    foreach (var file in folder.EnumerateFiles(FileName, Options))
                    {
                        files.Add(new DiscoveredFile(file.FullName, file.Length, file.LastWriteTimeUtc));
                    }

                    return;
                }

                var pattern = depth switch { 1 => "projects", 3 => "sessions", _ => "*" };
                foreach (var child in folder.EnumerateDirectories(pattern, Options))
                {
                    if (--remaining < 0)
                    {
                        break;
                    }

                    if (IsFolderName(child.Name))
                    {
                        Visit(child, depth + 1);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // An account or a session can disappear between notifications.
            }
        }
    }

    /// <summary>Check the exact same layout for watcher notifications, including all intermediate directories.</summary>
    public static bool IsSessionPath(string root, string path)
    {
        try
        {
            var relative = Path.GetRelativePath(root, path);
            var parts = relative.Split(['/', '\\']);
            int project = IsProjects(root) ? 0 : 2;
            if (Path.IsPathRooted(relative) || parts.Length != project + 4
                || (project == 2 && (!IsFolderName(parts[0]) || parts[1] != "projects"))
                || !IsFolderName(parts[project]) || parts[project + 1] != "sessions"
                || !IsFolderName(parts[project + 2]) || parts[^1] != FileName)
            {
                return false;
            }

            var current = root;
            foreach (var part in parts)
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }

            return !Directory.Exists(current);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
