using System.Diagnostics;
using AgentSpeed.App;

namespace AgentSpeed.Share;

// What the share sheet offers: the PNG as a bitmap (from a copy in memory, so it does not depend on the file staying)
// and as a storage item (the file itself, which most share targets need).
internal static unsafe partial class ShareSheet
{
    private const long MaxPngBytes = 64L * 1024 * 1024;
    private static readonly TimeSpan FileLookupTimeout = TimeSpan.FromSeconds(2);

    private static byte[]? ReadPng(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)
            || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Warn("Share sheet: the card path is not a full path to a PNG file.");
            return null;
        }

        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxPngBytes)
            {
                AppLog.Warn("Share sheet: the card file is missing, empty or too large.");
                return null;
            }

            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Warn("Share sheet: the card file could not be read.", ex);
            return null;
        }

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (bytes.Length > MaxPngBytes || !bytes.AsSpan().StartsWith(signature))
        {
            AppLog.Warn("Share sheet: the card file is not a PNG image.");
            return null;
        }

        return bytes;
    }

    /// <summary>A RandomAccessStreamReference over an in-memory copy of the PNG (one reference), or 0.</summary>
    private static nint CreateBitmapReference(byte[] png)
    {
        nint stream = 0;
        nint randomAccess = 0;
        nint statics = 0;
        try
        {
            // An HGLOBAL stream supports Clone, which the stream reference uses to hand each reader its own position.
            if (!Succeeded(CreateStreamOnHGlobal(0, 1, &stream), "CreateStreamOnHGlobal"))
            {
                return 0;
            }

            uint written = 0;
            fixed (byte* data = png)
            {
                if (!Succeeded(StreamWrite(stream, data, (uint)png.Length, &written), "IStream.Write"))
                {
                    return 0;
                }
            }

            if (written != (uint)png.Length || !Succeeded(StreamRewind(stream), "IStream.Seek"))
            {
                return 0;
            }

            var iid = Iids.IRandomAccessStream;
            if (!Succeeded(CreateRandomAccessStreamOverStream(stream, 0, &iid, &randomAccess), "CreateRandomAccessStreamOverStream")
                || !Succeeded(GetActivationFactory(StreamReferenceClass, Iids.IRandomAccessStreamReferenceStatics, out statics),
                    "RandomAccessStreamReference factory"))
            {
                return 0;
            }

            nint reference = 0;
            return Succeeded(CreateFromStream(statics, randomAccess, &reference), "RandomAccessStreamReference.CreateFromStream")
                ? reference
                : 0;
        }
        finally
        {
            Release(statics);
            Release(randomAccess);
            Release(stream);
        }
    }

    /// <summary>
    /// The PNG as an IStorageItem (one reference), or 0 when it could not be resolved in time. StorageFile lookups are
    /// asynchronous; this waits for one on a worker thread (in the multithreaded apartment) so the caller's STA never
    /// waits on an operation that might need it. StorageFile is agile, so the pointer is usable on the caller's thread.
    /// </summary>
    private static nint ResolveStorageItem(string path)
    {
        var lookup = new StorageItemLookup(path);
        try
        {
            var thread = new Thread(lookup.Run) { IsBackground = true, Name = "Share file lookup" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            _ = thread.Join(FileLookupTimeout + TimeSpan.FromMilliseconds(500));
        }
        catch (Exception ex) when (ex is ThreadStateException or OutOfMemoryException)
        {
            AppLog.Warn("Share sheet: could not start the file lookup.", ex);
        }

        return lookup.Take();
    }

    private sealed class StorageItemLookup(string path)
    {
        private readonly Lock _gate = new();
        private nint _item;
        private bool _abandoned;

        public void Run()
        {
            nint item = 0;
            try
            {
                item = Resolve(path);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Share sheet: the file lookup failed.", ex);
            }

            lock (_gate)
            {
                if (_abandoned)
                {
                    Release(item);
                    return;
                }

                _item = item;
            }
        }

        /// <summary>The result, if ready; a result that arrives later is released by the worker.</summary>
        public nint Take()
        {
            lock (_gate)
            {
                _abandoned = true;
                var item = _item;
                _item = 0;
                return item;
            }
        }
    }

    private static nint Resolve(string path)
    {
        nint statics = 0;
        nint name = 0;
        nint operation = 0;
        nint info = 0;
        nint file = 0;
        try
        {
            if (!Succeeded(GetActivationFactory(StorageFileClass, Iids.IStorageFileStatics, out statics), "StorageFile factory")
                || !Succeeded(CreateHString(path, out name), "WindowsCreateString")
                || !Succeeded(GetFileFromPathAsync(statics, name, &operation), "StorageFile.GetFileFromPathAsync")
                || !Succeeded(QueryInterface(operation, Iids.IAsyncInfo, out info), "IAsyncInfo"))
            {
                return 0;
            }

            var clock = Stopwatch.StartNew();
            int status;
            while (true)
            {
                status = AsyncStarted;
                if (!Succeeded(GetAsyncStatus(info, &status), "IAsyncInfo.Status"))
                {
                    return 0;
                }

                if (status != AsyncStarted)
                {
                    break;
                }

                if (clock.Elapsed >= FileLookupTimeout)
                {
                    _ = CancelAsync(info);
                    AppLog.Warn("Share sheet: the file lookup timed out; sharing the image only.");
                    return 0;
                }

                Thread.Sleep(5);
            }

            if (status != AsyncCompleted)
            {
                var error = 0;
                _ = GetAsyncErrorCode(info, &error);
                AppLog.Warn($"Share sheet: the file lookup ended with status {status} (0x{error:X8}); sharing the image only.");
                return 0;
            }

            if (!Succeeded(GetAsyncResults(operation, &file), "GetFileFromPathAsync results") || file == 0)
            {
                return 0;
            }

            return Succeeded(QueryInterface(file, Iids.IStorageItem, out var item), "IStorageItem") ? item : 0;
        }
        finally
        {
            Release(file);
            Release(info);
            Release(operation);
            DeleteHString(name);
            Release(statics);
        }
    }
}
