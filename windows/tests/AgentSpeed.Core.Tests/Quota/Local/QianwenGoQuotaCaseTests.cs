using System.Text.Json;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Local;

namespace AgentSpeed.Core.Tests.Quota.Local;

/// <summary>
/// The <c>qianwenGo</c> cases of <c>spec/fixtures/quota-cases.json</c> (QUOTAS 9.11): stored values decoded as the reference
/// decodes them, and which stored record wins.
/// </summary>
public sealed class QianwenGoQuotaCaseTests
{
    private static readonly Lazy<JsonElement> Cases = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(FixtureLocator.PathOf("quota-cases.json"))).RootElement.GetProperty("qianwenGo").Clone());

    public static TheoryData<string> ValueNames() => Names("values");

    public static TheoryData<string> RecordNames() => Names("records");

    [Theory]
    [MemberData(nameof(ValueNames))]
    public void StoredValueDecodesLikeTheReference(string name)
    {
        var item = Find("values", name);
        Assert.Equal(View(item.GetProperty("expected")), View(QianwenGoQuotaReader.Parse(Convert.FromHexString(item.GetProperty("value").GetString()!))));
    }

    [Theory]
    [MemberData(nameof(RecordNames))]
    public void TheNewestPointsRecordWins(string name)
    {
        var item = Find("records", name);
        var cache = new QianwenPointsCache();
        foreach (var record in item.GetProperty("records").EnumerateArray())
        {
            // A deletion (null) reaches the cache as an empty value, as table and log deletions do.
            cache.Consider(record.GetProperty("sequence").GetUInt64(), Convert.FromHexString(record.GetProperty("key").GetString()!),
                Convert.FromHexString(record.GetProperty("value").GetString() ?? string.Empty));
        }

        Assert.Equal(View(item.GetProperty("expected")), View(cache.Snapshot));
    }

    private static TheoryData<string> Names(string list)
    {
        var data = new TheoryData<string>();
        foreach (var item in Cases.Value.GetProperty(list).EnumerateArray())
        {
            data.Add(item.GetProperty("name").GetString()!);
        }

        return data;
    }

    private static JsonElement Find(string list, string name) =>
        Cases.Value.GetProperty(list).EnumerateArray().Single(e => e.GetProperty("name").GetString() == name);

    private static string View(JsonElement expected) => expected.ValueKind == JsonValueKind.Null ? "null" : string.Join("; ",
        $"observed {expected.GetProperty("observedMs").GetInt64()}",
        $"points {(expected.GetProperty("availablePoints").ValueKind == JsonValueKind.Null ? "null" : expected.GetProperty("availablePoints").GetInt64())}",
        string.Join(" | ", expected.GetProperty("windows").EnumerateArray().Select(w => string.Join(",",
            w.GetProperty("kind").GetString(), w.GetProperty("name").GetString() ?? "null",
            w.GetProperty("minutes").ValueKind == JsonValueKind.Null ? "null" : w.GetProperty("minutes").GetInt32().ToString(),
            w.GetProperty("usedPercent").GetDouble().ToString("R"),
            w.GetProperty("resetsAtMs").ValueKind == JsonValueKind.Null ? "null" : w.GetProperty("resetsAtMs").GetInt64().ToString()))));

    private static string View(QuotaSnapshot? snapshot) => snapshot is null ? "null" : string.Join("; ",
        $"observed {snapshot.ObservedMs}", $"points {snapshot.AvailablePoints?.ToString() ?? "null"}",
        string.Join(" | ", snapshot.Windows.Select(w => string.Join(",",
            char.ToLowerInvariant(w.Kind.ToString()[0]) + w.Kind.ToString()[1..], w.Name ?? "null", w.Minutes?.ToString() ?? "null",
            w.UsedPercent.ToString("R"), w.ResetsAtMs?.ToString() ?? "null"))));
}
