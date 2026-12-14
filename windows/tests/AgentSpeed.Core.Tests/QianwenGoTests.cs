using System.Text;
using System.Text.Json;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.QianwenGo;
using AgentSpeed.Core.Traffic.Engine;

namespace AgentSpeed.Core.Tests;

public sealed class QianwenGoTests
{
    private const long T = 1_795_000_000_000;
    private const string Log = "profile/projects/atlas/sessions/thread/thread-events.jsonl";
    private readonly RecordingSink _sink = new();

    private static string Time(int ms) => DateTimeOffset.FromUnixTimeMilliseconds(T + ms).ToString("O");

    private static string Event(int ms, string type, object payload, string turnId = "prompt") =>
        JsonSerializer.Serialize(new { schemaVersion = 2, timestamp = Time(ms), type, turnId, payload });

    private static string Item(int ms, object item) => Event(ms, "canonical_item", new { item });

    private static string Usage(int ms, string id, string source = "provider", bool tools = false) =>
        Item(ms + 10, new
        {
            kind = "usage", usageSource = source, id = "t0-usage", llmId = id, model = "qwen4-max",
            first_content_ms = 120, createdAt = Time(ms), finishedAt = Time(ms), stopReason = tools ? "tool_use" : "end_turn",
            usage = new { input_tokens = 100, cache_read_input_tokens = 500, cache_creation_input_tokens = 20, output_tokens = 180 },
        });

    private static string Start => Event(0, "turn_started", new { model = "qwen4-max" });
    private static string Meta => Event(0, "session_meta", new { session = new { cwd = @"C:\dev\atlas", effort = "xhigh" } });

    private void Feed(QianwenGoParser parser, params string[] events)
    {
        foreach (var line in events)
        {
            parser.Feed(Encoding.UTF8.GetBytes(line), _sink);
        }
    }

    [Fact]
    public void WaitsForAllToolsAndUsesProviderBoundariesAndSessionEffort()
    {
        var parser = new QianwenGoParser(Log, new Deduper());
        Feed(parser, Meta, Start);
        Assert.Equal((AgentPhase.Generating, T, "atlas"), (parser.Phase, parser.InFlightStartMs, parser.Project));
        Feed(parser, Item(3000, new { kind = "tool-call", callId = "a", toolName = "Read", revision = 0, input = new { x = 1 } }),
            Item(3000, new { kind = "tool-call", callId = "b", toolName = "List" }), Usage(3000, "one", tools: true),
            Item(3400, new { kind = "tool-call", callId = "a", toolName = "Read", revision = 1 }),
            Item(4000, new { kind = "tool-output", callId = "a", isError = false }));
        Assert.Equal(AgentPhase.Tools, parser.Phase);
        var response = Assert.Single(_sink.Latest);
        Assert.Equal((T, T + 120, T + 3000), (response.StartMs, response.FirstMs, response.EndMs));
        Assert.Equal(new TokenCounts(620, 500, 20, 180), response.Tokens);
        Assert.NotEqual(ExecutionModes.Empty, response.Modes);
        Feed(parser, Item(9000, new { kind = "tool-output", callId = "b", isError = true }),
            Usage(9100, "snapshot", "compact-snapshot"), Event(9300, "history_replacement", new { replacementItems = new[] { Usage(3000, "old") } }));
        Assert.Equal((AgentPhase.Generating, T + 9000), (parser.Phase, parser.InFlightStartMs));
        Feed(parser, Usage(12000, "two"), Usage(12000, "two"), Event(13000, "turn_completed", new { status = "completed" }));
        Assert.Equal(2, _sink.Emissions.Count);
        Assert.Equal((T + 9000, T + 12000), (_sink.Latest[1].StartMs, _sink.Latest[1].EndMs));
        Assert.Equal(AgentPhase.Idle, parser.Phase);
        Assert.Collection(parser.WorkActions, a => Assert.False(a.Failed), b => Assert.True(b.Failed));
        Assert.Equal(T + 9000, parser.WorkActions[1].ResultMs);
        Assert.True(PerfSources.RecordsLatency(parser.Source));
        Assert.True(PerfSources.RecordsActions(parser.Source));
        Assert.False(PerfSources.RecordsReasoning(parser.Source));
    }

    [Fact]
    public void APartialReadDoesNotInventSpeedAndCopiesAndSnapshotsDoNotAddRequests()
    {
        var ledger = new Deduper();
        var first = new QianwenGoParser(Log, ledger);
        var copy = new QianwenGoParser("copy", ledger);
        Feed(first, " ", "{", "[]", Usage(100, "old").Replace("\"schemaVersion\":2", "\"schemaVersion\":3", StringComparison.Ordinal),
            Usage(900, "orphan"), Usage(1000, "snapshot", "compact-snapshot"));
        Assert.Equal(2, first.MalformedLines);
        var orphan = Assert.Single(_sink.Latest);
        Assert.Null(orphan.StartMs);
        Assert.Null(orphan.FirstMs);
        Feed(copy, Start, Usage(900, "orphan"));
        Assert.Single(_sink.Emissions);
        first.Reset();
        Feed(first, Start, Event(200, "turn_completed", new { status = "aborted_streaming" }));
        Assert.Equal(AgentPhase.Idle, first.Phase);
        Assert.Null(first.InFlightStartMs);
        Feed(first, Usage(2000, "new"));
        Assert.Null(_sink.Latest[1].StartMs);
        Assert.Equal(2, first.MalformedLines); // The monitor keeps a cumulative error count across file resets.
    }

    [Fact]
    public void DiscoveryAndWatcherAgreeOnAccountsDepthAndFileName()
    {
        using var temp = new TempDirectory();
        var first = temp.WriteFile(Log, Meta);
        var second = temp.WriteFile("other/projects/b/sessions/s2/thread-events.jsonl", Meta);
        var stray = new[]
        {
            temp.WriteFile("thread-events.jsonl", Meta),
            temp.WriteFile("profile/projects/atlas/sessions/thread/shell-runtime.jsonl", Meta),
            temp.WriteFile("profile/projects/atlas/sessions/thread/media/thread-events.jsonl", Meta),
            temp.WriteFile("resources/packages/x/sessions/a/thread-events.jsonl", Meta),
            temp.WriteFile(".old/projects/p/sessions/s/thread-events.jsonl", Meta),
        };
        var naming = TranscriptNaming.QianwenGoSession;
        var files = TranscriptDiscovery.Enumerate(temp.Path, naming);
        Assert.Equal([second, first], files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.All(files, f => Assert.True(TranscriptDiscovery.IsAcceptablePath(temp.Path, f.Path, naming)));
        Assert.All(stray, path => Assert.False(TranscriptDiscovery.IsAcceptablePath(temp.Path, path, naming)));
        var projects = temp.Combine("profile", "projects");
        Assert.Equal(first, Assert.Single(TranscriptDiscovery.Enumerate(projects, naming)).Path);
        Assert.True(TranscriptDiscovery.IsAcceptablePath(projects, first, naming));
        Assert.False(TranscriptDiscovery.IsAcceptablePath(projects, second, naming));
        Assert.Single(TranscriptDiscovery.Enumerate(temp.Path, naming, limit: 1));
    }

    [Fact]
    public void LiveAppendPublishesSixtyOutputTokensPerSecondAndCountsTheCallOnce()
    {
        using var temp = new TempDirectory();
        var log = temp.WriteFile(Log, Meta + "\n" + Start + "\n");
        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.QianwenGo }, QianwenGoRoot: temp.Path);
        var today = T - 60_000;
        using var core = new MonitorCore(configuration, SourceLocations.Resolve(configuration), today);
        Assert.Equal(1, core.Seed(T + 100, today, CancellationToken.None).FilesDiscovered);
        var initial = core.BuildSnapshot(T + 100, today, MonitorState.Running, observeLive: true).Snapshot;
        Assert.Equal(AgentPhase.Generating, Assert.Single(initial.Agents).Phase);
        var usage = Usage(3000, "live");
        File.AppendAllText(log, usage[..20]);
        core.ProcessPaths([log], T + 2000, today);
        Assert.Equal(0, core.BuildSnapshot(T + 2000, today, MonitorState.Running, observeLive: true).Snapshot.Today.Requests);
        File.AppendAllText(log, usage[20..] + "\n");
        Assert.True(core.ProcessPaths([log], T + 3100, today));
        var (snapshot, events) = core.BuildSnapshot(T + 3100, today, MonitorState.Running, observeLive: true);
        var response = Assert.Single(events.OfType<SpeedEvent.ResponseCompleted>()).Response;
        Assert.Equal((SourceKind.QianwenGo, "atlas", "qwen4-max"), (response.Source, response.Project, response.Model));
        Assert.Equal(60, response.Speed!.Value, 6);
        var status = snapshot.Sources.Single(s => s.Kind == SourceKind.QianwenGo);
        Assert.Equal((true, 1, 1L, 180L, 620L), (status.Available, status.SessionCount, status.Today.Requests, status.Today.Output, status.Today.Input));
        Assert.True(status.Live.Output > 0);
        File.AppendAllText(log, usage + "\n");
        core.ProcessPaths([log], T + 3200, today);
        Assert.Equal(1, core.BuildSnapshot(T + 3200, today, MonitorState.Running, observeLive: true).Snapshot.Today.Requests);
    }

    [Fact]
    public void OnlyTheDedicatedWindowsAgentHostCountsAsGoTraffic()
    {
        var rules = new AgentProcessRules(new TrafficPlatform(TrafficPlatformKind.Windows, @"C:\Users\dev"));
        SourceKind? Agent(string path) => rules.Source(path, () => null, []);
        Assert.Equal(SourceKind.QianwenGo, Agent(@"D:\Programs\QianwenApp\5.4.2\agent_host\agent_host.exe"));
        Assert.Equal(SourceKind.QianwenGo, Agent(@"D:\Programs\QianwenApp\5.4.2\agent_host\agent_node_launcher.exe"));
        Assert.Null(Agent(@"D:\Programs\QianwenApp\qianwen.exe"));
        Assert.Null(Agent(@"C:\Other\agent_host\agent_host.exe"));
    }
}
