using System.Text;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Local;
using Snappier;

namespace AgentSpeed.Core.Tests.Quota.Local;

public sealed class QianwenGoQuotaTests
{
    private const long Now = 1_795_000_000_000;
    private const string Key = "_https://p.qianwen.com\0\u0001qwen-vip-pc-v3-detail-data-v1:ucuid:test:points-account";
    private const string OtherKey = "_https://p.qianwen.com\0\u0001qwen-vip-pc-v3-detail-data-v1:ucuid:test:other";
    private const string Body = """
        {"expireAt":1795000600000,"data":{"totalBalance":12345,"scopes":[
          {"scope":"WEEKLY","usedPercent":34,"refreshAt":1795500000000},
          {"scope":"5H","usedPercent":0,"refreshAt":1795000000002},
          {"scope":"other","usedPercent":80},{"scope":"5H","usedPercent":-2}]}}
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsOnlyTheTwoKnownWindowsAndKeepsUnstartedWindowsWithoutAReset(bool wide)
    {
        var s = QianwenGoQuotaReader.Parse(Storage(Body, wide));
        Assert.NotNull(s);
        Assert.Equal((SourceKind.QianwenGo, Now, 12345L), (s.Source, s.ObservedMs, s.AvailablePoints));
        Assert.Collection(s.Windows,
            w => Assert.Equal(QuotaWindow.Of(QuotaWindowKind.FiveHour, 0, null), w),
            w => Assert.Equal(QuotaWindow.Of(QuotaWindowKind.SevenDay, 34, 1795500000000), w));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not JSON")]
    [InlineData("""{"expireAt":1795000600000,"data":{"scopes":[{"scope":"5H","usedPercent":101}]}}""")]
    [InlineData("""{"expireAt":1795000600000,"data":{"scopes":[{"scope":"5H","usedPercent":"34"}]}}""")]
    public void InvalidDataDoesNotInventAQuota(string body) => Assert.Null(QianwenGoQuotaReader.Parse(Storage(body)));

    [Fact]
    public void ReadsTheCompressedTableAndNewerLogWithoutLockingOrWriting()
    {
        using var temp = new TempDirectory();
        var db = temp.Combine("000001.ldb");
        var log = temp.Combine("000002.log");
        var table = Table(3, Storage(Body));
        File.WriteAllBytes(db, table);
        var reader = new QianwenGoQuotaReader(temp.Path);
        Assert.Equal(12345, reader.Poll(Now)?.AvailablePoints);

        var updated = Storage(Body.Replace("12345", "4321", StringComparison.Ordinal));
        var record = Record(5, Key, updated);
        File.WriteAllBytes(log, [.. Record(4, Key + "-not-ours", Storage(Body)), .. record, .. record[..9]]);
        using var open = File.Open(log, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        Assert.Equal(12345, reader.Poll(Now + 1000)?.AvailablePoints);
        Assert.Equal(4321, reader.Poll(Now + 30000)?.AvailablePoints);
        Assert.Equal(table, File.ReadAllBytes(db));
        Assert.Equal(2, Directory.GetFiles(temp.Path).Length);
        // A partial tail is not followed in place. Simulate the writer rotating to a new log.
        File.WriteAllBytes(temp.Combine("000003.log"), Record(7, Key, null));
        Assert.Null(reader.Poll(Now + 60000));
    }

    [Fact]
    public void AForeignOriginOrCorruptRecordCannotReplaceTheBalance()
    {
        using var temp = new TempDirectory();
        var log = temp.Combine("000001.log");
        var record = Record(1, Key, Storage(Body));
        File.WriteAllBytes(log, [.. record, .. Record(2, Key.Replace("p.qianwen.com", "example.org", StringComparison.Ordinal), null)]);
        var reader = new QianwenGoQuotaReader(temp.Path);
        Assert.Equal(12345, reader.Poll(Now)?.AvailablePoints);
        record[0] ^= 1;
        File.WriteAllBytes(log, record);
        Assert.Null(reader.Poll(Now + 30000));
        File.Delete(log);
        var bytes = Table(1, Storage(Body));
        bytes[0] ^= 1;
        File.WriteAllBytes(temp.Combine("000002.ldb"), bytes);
        Assert.Null(reader.Poll(Now + 60000));
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, false)]
    [InlineData(1, 0, false)]
    public void IndexEntriesMustPointToIncreasingSeparateBlocks(int first, int second, bool valid)
    {
        var table = Table([(InternalKey(OtherKey, 2), Storage(Body)), (InternalKey(Key, 3), Storage(Body))], [first, second]);
        var cache = new QianwenPointsCache();
        using var stream = new MemoryStream(table);
        if (valid)
        {
            cache.ReadTable(stream, table.Length);
            Assert.Equal(12345, cache.Snapshot?.AvailablePoints);
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => cache.ReadTable(stream, table.Length));
        }
    }

    [Fact]
    public void APollInflatesAtMost64MiBAcrossAllTables()
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(temp.Combine("000001.ldb"), Table(3, Storage(Body)));
        var filler = Table([(InternalKey(OtherKey, 2), new byte[(4 << 20) - 1024])]);
        for (var i = 2; i <= 16; i++)
        {
            File.WriteAllBytes(temp.Combine($"{i:D6}.ldb"), filler);
        }

        var reader = new QianwenGoQuotaReader(temp.Path);
        Assert.Equal(12345, reader.Poll(Now)?.AvailablePoints);
        File.WriteAllBytes(temp.Combine("000017.ldb"), filler);
        File.WriteAllBytes(temp.Combine("000018.ldb"), filler);
        Assert.Null(reader.Poll(Now + 30000));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileCompactedAwayDuringAPollKeepsTheLastQuota(bool truncated)
    {
        using var temp = new TempDirectory();
        var compacted = temp.Combine("000002.ldb");
        File.WriteAllBytes(temp.Combine("000001.ldb"), Table(3, Storage(Body)));
        var compacting = false;
        var reader = new QianwenGoQuotaReader(temp.Path)
        {
            OpenFile = path =>
            {
                if (compacting && Path.GetFileName(path) == "000002.ldb")
                {
                    if (truncated)
                    {
                        File.WriteAllBytes(path, [1, 2, 3]);
                    }
                    else
                    {
                        File.Delete(path);
                    }
                }

                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            },
        };
        Assert.Equal(12345, reader.Poll(Now)?.AvailablePoints);

        File.WriteAllBytes(compacted, Table(4, Storage(Body.Replace("12345", "4321", StringComparison.Ordinal))));
        compacting = true;
        Assert.Equal(12345, reader.Poll(Now + 30000)?.AvailablePoints);

        compacting = false;
        File.WriteAllBytes(compacted, Table(5, Storage(Body.Replace("12345", "678", StringComparison.Ordinal))));
        Assert.Equal(678, reader.Poll(Now + 60000)?.AvailablePoints);
    }

    [Fact]
    public void ARecordWhoseFirstFragmentIsEmptyAtABlockEndIsRead()
    {
        // LevelDB starts a record with an empty FIRST fragment when exactly one header fits before the block ends.
        const int block = 32768;
        var empty = Batch(2, OtherKey, []).Length; // ends with a one-byte zero length
        var filler = Batch(2, OtherKey, new byte[block - 14 - (empty - 1) - 3]); // a three-byte length prefix
        Assert.Equal(block - 14, filler.Length);
        byte[] log = [.. Fragment(1, filler), .. Fragment(2, []), .. Fragment(4, Batch(3, Key, Storage(Body)))];

        var cache = new QianwenPointsCache();
        using var stream = new MemoryStream(log);
        cache.ReadLog(stream, log.Length);
        Assert.Equal(12345, cache.Snapshot?.AvailablePoints);
    }

    private static byte[] Storage(string json, bool wide = true) =>
        wide ? [0, .. Encoding.Unicode.GetBytes(json)] : [1, .. Encoding.Latin1.GetBytes(json)];

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }

    private static byte[] Record(ulong sequence, string key, byte[]? value) => Fragment(1, Batch(sequence, key, value));

    private static byte[] Batch(ulong sequence, string key, byte[]? value) => Bytes(w =>
    {
        w.Write(sequence);
        w.Write(1);
        w.Write((byte)(value is null ? 0 : 1));
        w.Write(key);
        if (value is not null)
        {
            w.Write7BitEncodedInt(value.Length);
            w.Write(value);
        }
    });

    private static byte[] Fragment(byte type, byte[] payload) => Bytes(w =>
    {
        w.Write(QianwenPointsCache.Checksum([type, .. payload]));
        w.Write((ushort)payload.Length);
        w.Write(type);
        w.Write(payload);
    });

    private static byte[] InternalKey(string key, ulong sequence) =>
        Bytes(w => { w.Write(Encoding.UTF8.GetBytes(key)); w.Write((sequence << 8) | 1); });

    // One block of unshared entries with a single restart point, followed by its type and checksum.
    private static byte[] Block(IEnumerable<(byte[] Key, byte[] Value)> entries, bool compress)
    {
        var raw = Bytes(w =>
        {
            foreach (var (key, value) in entries)
            {
                w.Write7BitEncodedInt(0);
                w.Write7BitEncodedInt(key.Length);
                w.Write7BitEncodedInt(value.Length);
                w.Write(key);
                w.Write(value);
            }

            w.Write(0);
            w.Write(1);
        });
        byte[] block = compress ? [.. Snappy.CompressToArray(raw), 1] : [.. raw, 0];
        return Bytes(w => { w.Write(block); w.Write(QianwenPointsCache.Checksum(block)); });
    }

    private static byte[] Table(ulong sequence, byte[] value) => Table([(InternalKey(Key, sequence), value)]);

    // A synthetic LevelDB table: one compressed data block per record, then an uncompressed index listing them in `order`.
    private static byte[] Table((byte[] Key, byte[] Value)[] records, int[]? order = null)
    {
        var data = records.Select(r => Block([r], true)).ToArray();
        var offsets = new int[data.Length + 1];
        for (var i = 0; i < data.Length; i++)
        {
            offsets[i + 1] = offsets[i] + data[i].Length;
        }

        var index = Block((order ?? [.. Enumerable.Range(0, data.Length)]).Select(i => (records[i].Key,
            Bytes(w => { w.Write7BitEncodedInt(offsets[i]); w.Write7BitEncodedInt(data[i].Length - 5); }))), false);
        var footer = Bytes(w => { w.Write((ushort)0); w.Write7BitEncodedInt(offsets[^1]); w.Write7BitEncodedInt(index.Length - 5); });
        return Bytes(w =>
        {
            foreach (var block in data)
            {
                w.Write(block);
            }

            w.Write(index);
            w.Write(footer);
            w.Write(new byte[40 - footer.Length]);
            w.Write(0xdb4775248b80fb57UL);
        });
    }
}
