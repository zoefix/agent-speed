using System.Text;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Local;
using Snappier;

namespace AgentSpeed.Core.Tests.Quota.Local;

public sealed class QianwenGoQuotaTests
{
    private const long Now = 1_795_000_000_000;
    private const string Key = "_https://p.qianwen.com\0\u0001qwen-vip-pc-v3-detail-data-v1:ucuid:test:points-account";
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

    private static byte[] Storage(string json, bool wide = true) =>
        wide ? [0, .. Encoding.Unicode.GetBytes(json)] : [1, .. Encoding.Latin1.GetBytes(json)];

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }

    private static byte[] Record(ulong sequence, string key, byte[]? value)
    {
        var batch = Bytes(w =>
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
        return Bytes(w =>
        {
            w.Write(QianwenPointsCache.Checksum([1, .. batch]));
            w.Write((ushort)batch.Length);
            w.Write((byte)1);
            w.Write(batch);
        });
    }

    // A synthetic LevelDB table with one compressed data block and an uncompressed index.
    private static byte[] Table(ulong sequence, byte[] value)
    {
        var key = Bytes(w => { w.Write(Encoding.UTF8.GetBytes(Key)); w.Write((sequence << 8) | 1); });
        byte[] Block(byte[] content, bool compress)
        {
            var raw = Bytes(w =>
            {
                w.Write7BitEncodedInt(0);
                w.Write7BitEncodedInt(key.Length);
                w.Write7BitEncodedInt(content.Length);
                w.Write(key);
                w.Write(content);
                w.Write(0);
                w.Write(1);
            });
            byte[] block = compress ? [.. Snappy.CompressToArray(raw), 1] : [.. raw, 0];
            return Bytes(w => { w.Write(block); w.Write(QianwenPointsCache.Checksum(block)); });
        }

        var data = Block(value, true);
        var index = Block(Bytes(w => { w.Write7BitEncodedInt(0); w.Write7BitEncodedInt(data.Length - 5); }), false);
        var footer = Bytes(w => { w.Write((ushort)0); w.Write7BitEncodedInt(data.Length); w.Write7BitEncodedInt(index.Length - 5); });
        return Bytes(w =>
        {
            w.Write(data);
            w.Write(index);
            w.Write(footer);
            w.Write(new byte[40 - footer.Length]);
            w.Write(0xdb4775248b80fb57UL);
        });
    }
}
