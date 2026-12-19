using AgentSpeed.Core.History;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Monitoring;

namespace AgentSpeed.Core.Tests;

public sealed class MinimaxCodeAdvisorHistoryTests : IDisposable
{
    private const long TimeMs = 1_797_465_660_000;
    private const string Step = """
        {
          "usage":{"input_tokens":100,"output_tokens":10,"request_duration_ms":1000,"decode_duration_ms":700},
          "tool_calls":[{
            "tool_name":"advisor","tool_call_id":"call-1","tool_call_status":2,
            "tool_call_result_data":"{\"details\":{\"modelId\":\"MiniMax-M4\",\"inputTokens\":200,\"cacheReadTokens\":50,\"outputTokens\":20,\"durationMs\":2000}}"
          }]
        }
        """;
    private const string Review = """
        {
          "kind":"advisor_review",
          "tool_calls":[{
            "tool_name":"advisor_review","tool_call_id":"call-1","tool_call_status":2,
            "tool_call_result_data":"{\"details\":{\"modelId\":\"MiniMax-M4\",\"inputTokens\":300,\"cacheWriteTokens\":60,\"outputTokens\":30}}"
          }]
        }
        """;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static HistoryReport Run(HistoryAnalyzer analyzer, params string[] folders)
    {
        var locations = new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, [])
        {
            MinimaxCodeRoots = [.. folders.Select(MinimaxCodeRoot.Location)],
        };
        return analyzer.Run(locations, new HashSet<SourceKind> { SourceKind.MinimaxCode }, TimeZoneInfo.Utc, CancellationToken.None);
    }

    [Fact]
    public void AReviewAddsUsageToTheAdvisorModelWithoutAnotherActionOrLatency()
    {
        var folder = _temp.Combine(".minimax");
        using var database = new MinimaxRuntimeDatabase(folder);
        database.Session("atlas", TimeMs);
        database.Token("atlas", "turn", TimeMs - 3_000, 100, 10);
        database.Row("atlas", "step", "assistant", "turn", TimeMs, Step);
        using var store = HistoryStore.Open(_temp.Combine("history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        Assert.Equal(1, Run(analyzer, folder).SessionsAnalyzed);
        Assert.Equal(new TokenTotals(2, 300, 50, 0, 30), Assert.Single(analyzer.Days()).Totals);

        database.Row("atlas", "review", "assistant", "turn", TimeMs + 1_000, Review);
        Assert.Equal(1, Run(analyzer, folder).SessionsAnalyzed);
        var stored = new HistoryAnalyzer(store);
        Assert.Equal(0, Run(stored, folder).SessionsAnalyzed);
        var day = Assert.Single(stored.Days());
        Assert.Equal(new TokenTotals(3, 600, 50, 60, 60), day.Totals);
        var advisor = Assert.Single(day.Models, model => model.Model == "MiniMax-M4");
        Assert.Equal((2L, 50L, 20L, 2_000L), (advisor.Requests, advisor.Output, advisor.MeasuredOutput, advisor.MeasuredMs));

        var sums = stored.PerfRecords().ToDictionary(record => record.Model, record => record.Sums);
        Assert.Equal((1L, 1L), (sums["MiniMax-M3"].ToolN, sums["MiniMax-M3"].LatencyCount));
        Assert.Equal((1L, 0L, 0L), (sums["MiniMax-M4"].N, sums["MiniMax-M4"].ToolN, sums["MiniMax-M4"].LatencyCount));
    }

    [Fact]
    public void ASecondDatabaseCannotRecountAReviewOrAddAnAdvisorToAnOwnedStep()
    {
        var first = _temp.Combine(".minimax");
        var second = _temp.Combine(".minimax-work");
        using var original = new MinimaxRuntimeDatabase(first);
        original.Session("atlas", TimeMs);
        original.Row("atlas", "review", "assistant", "turn", TimeMs, Review);
        original.Step("atlas", "step", "turn", TimeMs + 1_000, 100, 10, 1_000, 700);
        using var store = HistoryStore.Open(_temp.Combine("history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        Assert.Equal(1, Run(analyzer, first).SessionsAnalyzed);

        using var copy = new MinimaxRuntimeDatabase(second);
        copy.Session("other", TimeMs);
        copy.Row("other", "review", "assistant", "turn", TimeMs, Review);
        copy.Row("other", "step", "assistant", "turn", TimeMs + 1_000, Step);
        Assert.Equal(1, Run(analyzer, first, second).SessionsAnalyzed);
        Assert.Equal(new TokenTotals(2, 400, 0, 60, 40), Assert.Single(analyzer.Days()).Totals);
        Assert.Equal(0, analyzer.PerfRecords().Sum(record => record.Sums.ToolN));
    }
}
