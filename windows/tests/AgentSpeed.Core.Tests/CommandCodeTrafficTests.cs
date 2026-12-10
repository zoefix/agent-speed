using System.Globalization;
using System.Text.Json.Nodes;
using AgentSpeed.Core.Traffic.Engine;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// The Command Code row of METRICS 10.5 in <c>traffic-cases.json</c> (processes 1900 and up of both classify cases): a script host
/// running the npm package's <c>dist/</c> is the agent; a source checkout and the VS Code extension host are not.
/// </summary>
public sealed class CommandCodeTrafficTests
{
    private static readonly Lazy<JsonObject> Document = new(() =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureLocator.FixturesDirectory, "traffic-cases.json")))!);

    [Theory]
    [InlineData("classify-macos", 7, 5)]
    [InlineData("classify-windows", 2, 2)]
    public void TheNpmPackageOnAScriptHostIsTheAgent(string name, int rows, int classified)
    {
        var testCase = Document.Value["cases"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == name)!.AsObject();
        var classes = new TrafficCaseRunner(testCase).Run()["classes"]!.AsObject();
        var wanted = testCase["expected"]!["classes"]!.AsObject()
            .Where(pair => int.Parse(pair.Key, CultureInfo.InvariantCulture) is >= 1900 and < 2000)
            .ToList();

        Assert.Equal((rows, classified), (wanted.Count, wanted.Count(pair => pair.Value is not null)));
        foreach (var (pid, want) in wanted)
        {
            Assert.True(want?.GetValue<string>() == classes[pid]?.GetValue<string>(), $"{name} {pid}: got {classes[pid]?.ToJsonString() ?? "null"}");
        }
    }

    [Fact]
    public void OnlyThePackageInNodeModulesCounts()
    {
        var mac = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.MacOS, "/Users/dev"));
        var windows = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.Windows, @"C:\Users\dev"));
        SourceKind? Mac(string exe, params string[] args) => mac.Source(exe, () => args, []);
        SourceKind? Win(string exe, params string[] args) => windows.Source(exe, () => args, []);

        Assert.Equal(SourceKind.CommandCode, Win(@"C:\Program Files\nodejs\node.exe", "node.exe",
            @"C:\Users\dev\AppData\Roaming\npm\node_modules\Command-Code\dist\index.mjs", "acp"));
        Assert.Equal(SourceKind.CommandCode, Win(@"C:\Users\dev\.bun\bin\bun.exe", "bun.exe",
            "C:/Users/dev/.bun/install/global/node_modules/command-code/dist/index.mjs"));
        Assert.Equal(SourceKind.CommandCode, Mac("/opt/homebrew/bin/node", "node", "/opt/homebrew/lib/node_modules/command-code/dist/cli.mjs"));
        Assert.True(mac.NeedsArguments("/opt/homebrew/bin/node", () => null));

        Assert.Null(Mac("/opt/homebrew/bin/node", "node", "/opt/homebrew/lib/node_modules/Command-Code/dist/index.mjs"));
        Assert.Null(Mac("/opt/homebrew/bin/node", "node", "/Users/dev/src/command-code/dist/index.mjs"));
        Assert.Null(Mac("/usr/bin/python3", "python3", "/opt/homebrew/lib/node_modules/command-code/dist/index.mjs"));
        Assert.Null(Mac("/opt/homebrew/bin/cmd", "cmd"));
        Assert.Null(Win(@"C:\Windows\System32\cmd.exe", "cmd.exe", "/c", "dir"));
    }
}
