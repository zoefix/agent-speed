using System.Buffers.Binary;
using System.Numerics;
using Snappier;

namespace AgentSpeed.Core.Quota.Local;

/// <summary>
/// A narrow, read-only view of Chromium local storage. Seek only the table blocks that can hold the
/// points key. In write batches skip all other values by length. Never retain account keys or raw data.
/// </summary>
internal sealed class QianwenPointsCache
{
    private static ReadOnlySpan<byte> Prefix => "_https://p.qianwen.com\0\u0001qwen-vip-pc-v3-detail-data-v1:ucuid:"u8;
    private static ReadOnlySpan<byte> Suffix => ":points-account"u8;
    private const int MaxBlock = 4 << 20;
    private const long MaxInflated = 64L << 20;
    private const int LogBlock = 32768;
    private ulong _sequence;
    private long _inflated;
    public QuotaSnapshot? Snapshot { get; private set; }

    /// <summary>One stored record: the newest points key wins, whatever its value (QUOTAS 9.11).</summary>
    internal void Consider(ulong sequence, ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (sequence <= _sequence || key.Length <= Prefix.Length + Suffix.Length || !key.StartsWith(Prefix) || !key.EndsWith(Suffix))
        {
            return;
        }

        // A newer delete or invalid value must also displace the older entry.
        _sequence = sequence;
        Snapshot = QianwenGoQuotaReader.Parse(value);
    }

    public void ReadTable(Stream stream, long length)
    {
        Span<byte> footer = stackalloc byte[48];
        if (length < footer.Length)
        {
            return;
        }

        stream.Position = length - footer.Length;
        stream.ReadExactly(footer);
        if (BinaryPrimitives.ReadUInt64LittleEndian(footer[40..]) != 0xdb4775248b80fb57)
        {
            return;
        }

        ReadOnlySpan<byte> handles = footer[..40];
        Varint(ref handles); // metaindex
        Varint(ref handles);
        long start = 0, next = 0;
        var index = new Entries(Block(stream, handles, ref start));
        while (index.Next(out var separator, out var handle))
        {
            if (separator.Length < 8)
            {
                throw new InvalidDataException();
            }

            var upper = separator[..^8];
            if (upper.SequenceCompareTo(Prefix) < 0)
            {
                continue;
            }

            var entries = new Entries(Block(stream, handle, ref next));
            while (entries.Next(out var key, out var value))
            {
                if (key.Length >= 8)
                {
                    var tag = BinaryPrimitives.ReadUInt64LittleEndian(key[^8..]);
                    Consider(tag >> 8, key[..^8], (byte)tag == 1 ? value : []);
                }
            }

            if (!upper.StartsWith(Prefix))
            {
                break;
            }
        }
    }

    // Index entries must point to increasing, separate blocks, and one poll inflates at most MaxInflated bytes.
    private byte[] Block(Stream stream, ReadOnlySpan<byte> handle, ref long next)
    {
        int offset = Varint(ref handle), size = Varint(ref handle);
        if (size > MaxBlock || offset < next || offset > stream.Length - 5 - size)
        {
            throw new InvalidDataException();
        }

        next = (long)offset + size + 5;
        stream.Position = offset;
        var bytes = new byte[size + 5];
        stream.ReadExactly(bytes);
        var compressed = bytes.AsSpan(0, size);
        if (Checksum(bytes.AsSpan(0, size + 1)) != BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(size + 1)))
        {
            throw new InvalidDataException();
        }

        var inflated = bytes[size] switch
        {
            0 => size,
            1 => Snappy.GetUncompressedLength(compressed),
            _ => throw new InvalidDataException(),
        };
        _inflated += inflated;
        if (inflated is < 0 or > MaxBlock || _inflated > MaxInflated)
        {
            throw new InvalidDataException();
        }

        return bytes[size] == 0 ? compressed.ToArray() : Snappy.DecompressToArray(compressed);
    }

    // Entries are prefix-compressed against the preceding key, followed by a restart-offset array.
    private ref struct Entries
    {
        private ReadOnlySpan<byte> _rest;
        private byte[] _key = [];
        private int _length;

        public Entries(ReadOnlySpan<byte> block)
        {
            if (block.Length < 4)
            {
                throw new InvalidDataException();
            }

            int restarts = BinaryPrimitives.ReadInt32LittleEndian(block[^4..]);
            if (restarts < 0 || restarts > block.Length / 4 - 1)
            {
                throw new InvalidDataException();
            }

            _rest = block[..^(4 * (restarts + 1))];
        }

        public bool Next(out ReadOnlySpan<byte> key, out ReadOnlySpan<byte> value)
        {
            if (_rest.IsEmpty)
            {
                key = value = [];
                return false;
            }

            int shared = Varint(ref _rest), added = Varint(ref _rest), size = Varint(ref _rest);
            if (shared > _length || added > 65536 - shared)
            {
                throw new InvalidDataException();
            }

            _length = shared + added;
            if (_key.Length < _length)
            {
                Array.Resize(ref _key, _length);
            }

            Take(ref _rest, added).CopyTo(_key.AsSpan(shared));
            key = _key.AsSpan(0, _length);
            value = Take(ref _rest, size);
            return true;
        }
    }

    // The active log appends physical fragments inside 32 KiB blocks. Apply only complete batches.
    public void ReadLog(Stream stream, int length)
    {
        var block = new byte[LogBlock];
        using var pending = new MemoryStream();
        var fragmented = false;
        while (length > 0)
        {
            ReadOnlySpan<byte> rest = block.AsSpan(0, Math.Min(length, LogBlock));
            stream.ReadExactly(block.AsSpan(0, rest.Length));
            length -= rest.Length;
            while (rest.Length >= 7)
            {
                var size = BinaryPrimitives.ReadUInt16LittleEndian(rest[4..]);
                var type = rest[6];
                if (type == 0 || size > rest.Length - 7)
                {
                    break;
                }

                if (Checksum(rest.Slice(6, size + 1)) != BinaryPrimitives.ReadUInt32LittleEndian(rest))
                {
                    throw new InvalidDataException();
                }

                var fragment = rest.Slice(7, size);
                rest = rest[(7 + size)..];
                if (type is 1 or 2)
                {
                    pending.SetLength(0);
                    fragmented = type == 2;
                }

                if (type == 1)
                {
                    Batch(fragment);
                }
                else if (type == 2 || (type is 3 or 4 && fragmented))
                {
                    if (pending.Length + size > MaxBlock)
                    {
                        throw new InvalidDataException();
                    }

                    pending.Write(fragment);
                    if (type == 4)
                    {
                        Batch(pending.GetBuffer().AsSpan(0, (int)pending.Length));
                        pending.SetLength(0);
                        fragmented = false;
                    }
                }
            }
        }
    }

    private void Batch(ReadOnlySpan<byte> data)
    {
        var header = Take(ref data, 12);
        var sequence = BinaryPrimitives.ReadUInt64LittleEndian(header);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        for (uint i = 0; i < count; i++)
        {
            var type = Take(ref data, 1)[0];
            if (type > 1)
            {
                throw new InvalidDataException();
            }

            var keySize = Varint(ref data);
            var key = Take(ref data, keySize);
            var size = type == 1 ? Varint(ref data) : 0;
            Consider(sequence + i, key, Take(ref data, size));
        }
    }

    private static ReadOnlySpan<byte> Take(scoped ref ReadOnlySpan<byte> data, int size)
    {
        if (size > data.Length)
        {
            throw new InvalidDataException();
        }

        var result = data[..size];
        data = data[size..];
        return result;
    }

    private static int Varint(ref ReadOnlySpan<byte> data)
    {
        int result = 0;
        for (int shift = 0; shift <= 28 && !data.IsEmpty; shift += 7)
        {
            var b = data[0];
            data = data[1..];
            if (shift == 28 && b > 7)
            {
                break;
            }

            result |= (b & 127) << shift;
            if (b < 128)
            {
                return result;
            }
        }

        throw new InvalidDataException();
    }

    // Both file formats store a masked CRC32C.
    internal static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc = BitOperations.Crc32C(crc, b);
        }

        return unchecked(BitOperations.RotateRight(~crc, 15) + 0xa282ead8);
    }
}
