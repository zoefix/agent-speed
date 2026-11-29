namespace AgentSpeed.Core.OpenBitFun;

/// <summary>A regular file's size and modification time, as last seen.</summary>
internal readonly record struct FileStamp(long Length, long WriteTicks)
{
    public long ModifiedMs => (WriteTicks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;

    public override string ToString() => FormattableString.Invariant($"{Length}:{WriteTicks}");
}

/// <summary>
/// File access of METRICS 4.21 <i>Reading</i>: only regular files (never links), read-only, sharing read, write and delete
/// (OpenBitFun replaces its files by rename and loses a record when a reader blocks it), read whole and closed at once.
/// </summary>
internal static class OpenBitFunFiles
{
    public const long MaxLedgerFile = 64L * 1024 * 1024;
    public const long MaxMetadata = 16L * 1024 * 1024;
    public const long MaxTurn = 64L * 1024 * 1024;

    /// <summary>The stamp of a regular file; null when it is absent, a link, a folder or unreadable.</summary>
    public static FileStamp? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && IsRegular(info.Attributes) ? new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool IsRegular(FileAttributes attributes) =>
        (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) == 0;

    /// <summary>A folder that is not a link (the folders a session index walks).</summary>
    public static bool IsPlainDirectory(FileSystemInfo info) =>
        (info.Attributes & FileAttributes.Directory) != 0 && (info.Attributes & FileAttributes.ReparsePoint) == 0;

    /// <summary>A folder that exists and is not a link or junction (METRICS 4.21 <i>Folders</i>: none is followed below a root).</summary>
    public static bool IsPlainFolder(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && IsPlainDirectory(info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static bool DirectoryExists(string path)
    {
        try
        {
            return path.Length > 0 && Directory.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The whole content of a regular file of at most <paramref name="limit"/> bytes, with the stamp it had; null bytes when it is
    /// larger, and null when it is not a regular file or cannot be read.
    /// </summary>
    public static (byte[]? Bytes, FileStamp Stamp)? Read(string path, long limit)
    {
        if (Stamp(path) is not { } before)
        {
            return null;
        }

        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // The path may have become a link between the check and the open: it must still be a regular file, the one opened.
            if (Stamp(path) is not { } after || after.WriteTicks != File.GetLastWriteTimeUtc(handle).Ticks)
            {
                return null;
            }

            var length = RandomAccess.GetLength(handle);
            var stamp = after with { Length = length };
            if (length > limit)
            {
                return (null, stamp);
            }

            var bytes = new byte[length];
            var offset = 0;
            while (offset < bytes.Length)
            {
                var read = RandomAccess.Read(handle, bytes.AsSpan(offset), offset);
                if (read <= 0)
                {
                    break;
                }

                offset += read;
            }

            return (offset == bytes.Length ? bytes : bytes[..offset], stamp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
