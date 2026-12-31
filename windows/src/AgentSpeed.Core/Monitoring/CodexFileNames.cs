using AgentSpeed.Core.IO;
using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.Monitoring;

/// <summary>
/// The names of Codex's rollouts (METRICS 4.2 <i>Same file</i>): two discovered files with the same name and the same identity are one
/// file, read under the name already in use, else under the first in root order and then in ordinal path order. An identity is read only
/// for a name found more than once, and again when what its folder says of the file changes. With a single Codex home nothing is
/// compared: the callers give no roots then. Not thread-safe.
/// </summary>
/// <param name="identity">Reads a file's identity; null, or a file index of 0, equals nothing. Tests replace it.</param>
internal sealed class CodexFileNames(Func<string, FileIdentity?>? identity = null)
{
    private static readonly IEqualityComparer<string> SameName = new FileNameComparer();

    private readonly Func<string, FileIdentity?> _identity = identity ?? IdentityOf;
    private readonly Dictionary<string, string> _skipped = new(LocationPaths.Comparer);
    private readonly Dictionary<string, DiscoveredFile> _newest = new(LocationPaths.Comparer);
    private Dictionary<string, (DiscoveredFile File, FileIdentity Identity)> _known = new(LocationPaths.Comparer);

    /// <summary>The further names of the files that are read, each with the name in use.</summary>
    public IReadOnlyDictionary<string, string> Skipped => _skipped;

    /// <summary>Takes a complete discovery: the files of every Codex root, the roots in list order.</summary>
    /// <param name="isInUse">The path is the name in use: read now, being this file when it was last read, or stored in the history.</param>
    public void Update(IReadOnlyList<IReadOnlyList<DiscoveredFile>> roots, Func<string, FileIdentity, bool>? isInUse = null)
    {
        _skipped.Clear();
        _newest.Clear();
        var known = new Dictionary<string, (DiscoveredFile, FileIdentity)>(LocationPaths.Comparer);
        foreach (var names in Repeated(roots))
        {
            foreach (var file in names.Select(name => (Name: name, Identity: Identity(name, known))).Where(n => n.Identity is not null)
                         .GroupBy(n => n.Identity!.Value, n => n.Name).Where(group => group.Count() > 1))
            {
                var used = file.FirstOrDefault(name => isInUse?.Invoke(name.Path, file.Key) == true, file.First());

                // NTFS keeps the size and time in a folder only for the name the file was written through.
                var newest = file.MaxBy(name => (name.LastWriteUtc, name.Length));
                _newest[used.Path] = newest with { Path = used.Path };
                foreach (var other in file.Where(name => name != used))
                {
                    _skipped[other.Path] = used.Path;
                }
            }
        }

        _known = known;
    }

    /// <summary>Of a root's discovered files the ones that are read, with the newest size and time any name of theirs shows.</summary>
    public List<DiscoveredFile> Read(IEnumerable<DiscoveredFile> files) =>
        [.. files.Where(file => !_skipped.ContainsKey(file.Path)).Select(file => _newest.TryGetValue(file.Path, out var newest) ? newest : file)];

    /// <summary>
    /// A path reported while running: the one of <paramref name="read"/> that names the same file, which from now on stands for it; null
    /// when it is a file of its own.
    /// </summary>
    public string? Join(string path, IEnumerable<string> read)
    {
        _skipped.Remove(path);
        FileIdentity? own = null;
        foreach (var other in read.Where(other => SameName.Equals(other, path)))
        {
            if ((own ??= Comparable(_identity(path))) is not { } identity)
            {
                return null;
            }

            if (Comparable(_identity(other)) == identity)
            {
                _skipped[path] = other;
                return other;
            }
        }

        return null;
    }

    /// <summary>The files whose name was found under more than one path, by name: each path once, in root order and then in path order.</summary>
    private static IEnumerable<IEnumerable<DiscoveredFile>> Repeated(IReadOnlyList<IReadOnlyList<DiscoveredFile>> roots)
    {
        var first = new Dictionary<string, (int Root, DiscoveredFile File)>(SameName);
        var repeated = new Dictionary<string, List<(int Root, DiscoveredFile File)>>(SameName);
        var paths = new HashSet<string>(LocationPaths.Comparer);
        for (var root = 0; root < roots.Count; root++)
        {
            foreach (var file in roots[root])
            {
                if (first.TryAdd(file.Path, (root, file)) || LocationPaths.Comparer.Equals(first[file.Path].File.Path, file.Path)
                    || !paths.Add(file.Path))
                {
                    continue;
                }

                if (!repeated.TryGetValue(file.Path, out var names))
                {
                    repeated.Add(file.Path, names = [first[file.Path]]);
                }

                names.Add((root, file));
            }
        }

        return repeated.Values.Select(names => names.OrderBy(n => n.Root).ThenBy(n => n.File.Path, StringComparer.Ordinal).Select(n => n.File));
    }

    private FileIdentity? Identity(DiscoveredFile file, Dictionary<string, (DiscoveredFile, FileIdentity)> known)
    {
        var read = _known.TryGetValue(file.Path, out var before) && before.File == file ? before.Identity : Comparable(_identity(file.Path));
        if (read is { } identity)
        {
            known[file.Path] = (file, identity);
        }

        return read;
    }

    private static FileIdentity? Comparable(FileIdentity? identity) => identity is { FileIndex: not 0 } ? identity : null;

    /// <summary>The volume serial number and file index of an open handle; Agent Speed's other platforms name files by inode instead.</summary>
    private static FileIdentity? IdentityOf(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var handle = TranscriptTailer.Open(path);
            return FileIdentity.From(handle);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Compares paths by their last component alone.</summary>
    private sealed class FileNameComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => Path.GetFileName(x.AsSpan()).Equals(Path.GetFileName(y.AsSpan()), LocationPaths.Comparison);

        public int GetHashCode(string obj) => string.GetHashCode(Path.GetFileName(obj.AsSpan()), LocationPaths.Comparison);
    }
}
