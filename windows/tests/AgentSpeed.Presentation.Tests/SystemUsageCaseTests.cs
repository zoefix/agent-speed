using System.Text.Json.Nodes;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.SystemUsage;
using AgentSpeed.Presentation.Tests.TestSupport;

namespace AgentSpeed.Presentation.Tests;

/// <summary>
/// Runs the <c>windows</c> CPU and memory cases and every <c>format</c> case of <c>spec/fixtures/system-usage-cases.json</c>
/// (METRICS 12.2–12.4) through the app's code, as <c>spec/tools/system_usage.py</c> does.
/// </summary>
public class SystemUsageCaseTests
{
    private static readonly Lazy<JsonObject> Document = new(() =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(RepositoryPaths.FixtureFile("system-usage-cases.json")))!);

    private static readonly StringTable Table = Localizer.LoadEmbeddedTable();

    private static IEnumerable<JsonObject> Cases(string group, string? platform = null) =>
        Document.Value[group]!.AsArray().Select(c => c!.AsObject())
            .Where(c => platform is null || c["platform"]!.GetValue<string>() == platform);

    public static TheoryData<string> CpuCases() => Names("cpu", "windows");

    public static TheoryData<string> MemoryCases() => Names("memory", "windows");

    public static TheoryData<string> FormatCases() => Names("format");

    private static TheoryData<string> Names(string group, string? platform = null)
    {
        var data = new TheoryData<string>();
        foreach (var item in Cases(group, platform))
        {
            data.Add(item["name"]!.GetValue<string>());
        }

        return data;
    }

    private static JsonObject Case(string group, string name) => Cases(group).Single(c => c["name"]!.GetValue<string>() == name);

    [Fact]
    public void TheFixturesHaveWindowsAndFormatCases()
    {
        Assert.True(Cases("cpu", "windows").Count() >= 5);
        Assert.True(Cases("memory", "windows").Count() >= 3);
        Assert.True(Cases("format").Count() >= 10);
    }

    [Theory]
    [MemberData(nameof(CpuCases))]
    public void CpuMatches(string name)
    {
        var item = Case("cpu", name);
        var expected = item["expected"]?.GetValue<int>();
        Assert.Equal(expected, SystemUsageMath.Cpu(item["status"]!.GetValue<uint>(), item["value"]!.GetValue<double>()));
    }

    [Theory]
    [MemberData(nameof(MemoryCases))]
    public void MemoryMatches(string name)
    {
        var item = Case("memory", name);
        var actual = SystemUsageMath.Memory(item["totalPhys"]!.GetValue<ulong>(), item["availPhys"]!.GetValue<ulong>());
        if (item["expected"] is not JsonObject expected)
        {
            Assert.Null(actual);
            return;
        }

        Assert.Equal(new SystemMemory(expected["usedBytes"]!.GetValue<ulong>(), expected["totalBytes"]!.GetValue<ulong>(),
            expected["percent"]!.GetValue<int>()), actual);
    }

    /// <summary>The same text in every language: the decimal point is <c>.</c> and the unit is not translated.</summary>
    [Theory]
    [MemberData(nameof(FormatCases))]
    public void FormatMatches(string name)
    {
        var item = Case("format", name);
        var expected = item["expected"]!.GetValue<string>();
        switch (item["kind"]!.GetValue<string>())
        {
            case "percent":
                Assert.Equal(expected, SystemUsageText.Percent(item["percent"]?.GetValue<int>()));
                break;
            case "memory":
                var used = item["usedBytes"]!.GetValue<ulong>();
                var total = item["totalBytes"]!.GetValue<ulong>();
                foreach (var language in LanguageCodes.All)
                {
                    Assert.Equal(expected, SystemUsageText.Amount(new SystemMemory(used, total, 0), new Localizer(Table, language)));
                }

                break;
            default:
                Assert.Fail("unknown kind");
                break;
        }
    }
}
