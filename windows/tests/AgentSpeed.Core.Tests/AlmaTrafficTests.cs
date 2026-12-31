using System.Globalization;
using System.Text.Json.Nodes;
using AgentSpeed.Core.Traffic.Engine;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// The Alma row of METRICS 10.5 in <c>traffic-cases.json</c>: the server and its Node child of the same name are the agent with everything
/// they run, but for the coding agents Alma starts, which match their own rows; its window is an app process.
/// </summary>
public sealed class AlmaTrafficTests
{
    private static readonly Lazy<JsonObject> Document = new(() =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureLocator.FixturesDirectory, "traffic-cases.json")))!);

    [Theory]
    [InlineData("classify-macos", 2100, 4)]
    [InlineData("classify-windows", 2100, 2)]
    [InlineData("classify-openbitfun-linux", 300, 2)]
    public void TheServerIsTheAgentWithItsTools(string name, int first, int rows)
    {
        var testCase = Document.Value["cases"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == name)!.AsObject();
        var classes = new TrafficCaseRunner(testCase).Run()["classes"]!.AsObject();
        var wanted = testCase["expected"]!["classes"]!.AsObject()
            .Where(pair => int.Parse(pair.Key, CultureInfo.InvariantCulture) is var pid && pid >= first && pid < first + 100)
            .ToList();

        Assert.Equal((rows, rows), (wanted.Count, wanted.Count(pair => pair.Value is not null)));
        foreach (var (pid, want) in wanted)
        {
            Assert.True(want?.GetValue<string>() == classes[pid]?.GetValue<string>(), $"{name} {pid}: got {classes[pid]?.ToJsonString() ?? "null"}");
        }
    }

    [Fact]
    public void AlmasWindowIsAnAppProcess()
    {
        var mac = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.MacOS, "/Users/dev"));
        var windows = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.Windows, @"C:\Users\dev"));
        SourceKind? Mac(string exe) => mac.Source(exe, () => null, []);
        SourceKind? Win(string exe) => windows.Source(exe, () => null, []);

        Assert.Equal(SourceKind.Alma, Win(@"C:\Users\dev\AppData\Local\Programs\Alma\alma-server\go\alma-server.exe"));
        Assert.Equal(SourceKind.Alma, Win(@"D:\Alma\alma-server\runtime\Alma-Server.exe"));
        Assert.Equal(SourceKind.Alma, Mac("/Users/dev/.local/share/alma/server/versions/0.4.3220/go/alma-server"));
        Assert.Null(Win(@"C:\Users\dev\AppData\Local\Programs\Alma\Alma.exe"));
        Assert.Null(Mac("/Applications/Alma.app/Contents/MacOS/Alma"));
        Assert.True(mac.IsDesktopApp("/Applications/Alma.app/Contents/MacOS/Alma"));
        Assert.False(mac.IsDesktopApp("/Applications/Alma.app/Contents/Resources/alma-server/go/alma-server"));
        Assert.False(windows.NeedsArguments(@"C:\Users\dev\AppData\Local\Programs\Alma\alma-server\go\alma-server.exe", () => null));
    }
}
