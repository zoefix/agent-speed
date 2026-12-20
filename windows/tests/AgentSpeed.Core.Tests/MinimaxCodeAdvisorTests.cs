using System.Text.Json;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>Advisor consultations in a live MiniMax Code database (METRICS 4.24).</summary>
public sealed class MinimaxCodeAdvisorTests : IDisposable
{
    private const long NowMs = 1_797_501_600_000;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static MinimaxCodeReader Reader(MinimaxRuntimeDatabase database, Deduper? deduper = null) =>
        new(database.Path, new SessionClaims(), 0, deduper ?? new Deduper());

    private static object Advisor(string id, object details, int status = 2, string tool = "advisor") => new
    {
        tool_call_result_data = JsonSerializer.Serialize(new { tool_name = tool, details }),
        tool_call_id = id, tool_name = tool, tool_call_status = status,
    };

    private static string Step(params object[] tools) => JsonSerializer.Serialize(new
    {
        tool_calls = tools,
        usage = new { input_tokens = 100, output_tokens = 10, request_duration_ms = 800, decode_duration_ms = 300 },
    });

    private static string Review() => JsonSerializer.Serialize(new
    {
        tool_calls = new[] { Advisor("check", new { modelId = "reviewer", durationMs = 700, outputTokens = 12 }, tool: "advisor_review") },
        kind = "advisor_review",
    });

    [Fact]
    public void AStepCountsOpenSourceAndDesktopConsultationsSeparatelyFromItsOwnUsage()
    {
        using var database = new MinimaxRuntimeDatabase(_temp.Path);
        database.Session("atlas", NowMs);
        database.Token("atlas", "turn", NowMs - 60_000, 100, 10);
        var reader = Reader(database);
        reader.Refresh(0);

        var cli = Advisor("cli", new
        {
            providerId = "custom_provider:local", modelId = "local-model", durationMs = 2_050,
            inputTokens = 500, outputTokens = 25, outcome = "advice",
        });
        var desktop = Advisor("desktop", new
        {
            providerId = "minimax", modelId = "MiniMax-M4", durationMs = 49_324, inputTokens = 232_649,
            cacheReadTokens = 896, outputTokens = 3_052, outcome = "advice",
        });
        database.Row("atlas", "step", "assistant", "turn", NowMs, Step(cli, desktop));
        var update = reader.Refresh(0)!;
        Assert.False(update.Seeded);
        Assert.Equal(3, update.ResponseCount);
        var responses = update.Completions.Where(c => c.Response is not null).ToList();
        Assert.All(responses, c => Assert.True(c.IsCompletion));
        var id = database.Path + "#atlas";
        Assert.Equal(new ParsedResponse("minimaxCode:step", SourceKind.MinimaxCode, id, "MiniMax-M3", NowMs - 60_000, NowMs - 59_200,
            new TokenCounts(100, Output: 10), Provider: "minimax") { FirstMs = NowMs - 59_500 }, responses[0].Response);
        Assert.Equal(new ParsedResponse("minimaxCode:step#cli", SourceKind.MinimaxCode, id, "local-model", NowMs - 2_050, NowMs,
            new TokenCounts(500, Output: 25), Provider: "custom_provider:local"), responses[1].Response);
        Assert.Equal(new ParsedResponse("minimaxCode:step#desktop", SourceKind.MinimaxCode, id, "MiniMax-M4", NowMs - 49_324, NowMs,
            new TokenCounts(232_649, 896, Output: 3_052), Provider: "minimax"), responses[2].Response);
        var agent = Assert.Single(reader.Agents);
        Assert.Equal(("MiniMax-M3", AgentPhase.Generating, NowMs), (agent.Model, agent.Phase, agent.InFlightStartMs));
        Assert.Equal(["advisor", "advisor"], agent.Work.Select(a => a.Tool));
        Assert.All(agent.Work, a => Assert.Equal(("MiniMax-M3", NowMs - 59_200, NowMs), (a.Model, a.AtMs, a.ResultMs)));
    }

    [Fact]
    public void AReviewBelongsToItsSubagentAndLeavesThePhaseAndActionsAlone()
    {
        using var database = new MinimaxRuntimeDatabase(_temp.Path);
        database.Session("atlas", NowMs);
        database.Session("search", NowMs, parent: "atlas");
        database.User("atlas", "root", "turn", NowMs - 3_000);
        database.User("search", "start", "sub", NowMs - 2_000);
        var reader = Reader(database);
        reader.Refresh(0);

        database.Row("search", "review", "assistant", "sub", NowMs, Review());
        var completion = Assert.Single(reader.Refresh(0)!.Completions);
        Assert.True(completion.IsCompletion);
        var agent = Assert.Single(reader.Agents, a => a.IsSubagent);
        Assert.Equal(new ParsedResponse("minimaxCode:review#check", SourceKind.MinimaxCode, agent.Id, "reviewer", NowMs - 700, NowMs,
            new TokenCounts(Output: 12)), completion.Response);
        Assert.Equal((database.Path + "#atlas", "MiniMax-M3", NowMs), (agent.ParentId, agent.Model, agent.LastLineMs));
        Assert.Equal((AgentPhase.Generating, NowMs - 2_000), (agent.Phase, agent.InFlightStartMs));
        Assert.Empty(agent.Work);
        Assert.Equal(0, reader.PendingRows);
    }

    [Fact]
    public void FailedConsultationsCountOnlyWithUsageEvenWithoutADuration()
    {
        using var database = new MinimaxRuntimeDatabase(_temp.Path);
        database.Session("atlas", NowMs);
        database.Row("atlas", "step", "assistant", "turn", NowMs, Step(
            Advisor("timeout", new { inputTokens = 0, outputTokens = 0, durationMs = 900, outcome = "timed_out" }, status: 3),
            Advisor("failed", new { inputTokens = 52, outputTokens = 0, outcome = "failed" }, status: 3)));
        var reader = Reader(database);
        var update = reader.Refresh(0)!;
        Assert.Equal(2, update.ResponseCount);
        var failed = Assert.Single(update.Completions, c => c.Response?.Key == "minimaxCode:step#failed").Response;
        Assert.Equal(new ParsedResponse("minimaxCode:step#failed", SourceKind.MinimaxCode, database.Path + "#atlas", null, null, NowMs,
            new TokenCounts(52)), failed);
        Assert.Equal([true, true], Assert.Single(reader.Agents).Work.Select(a => a.Failed));
    }

    [Fact]
    public void AStepWithoutTokensCountsItsAdvisorAndAForkCountsNeitherConsultation()
    {
        using var database = new MinimaxRuntimeDatabase(_temp.Path);
        database.Session("atlas", NowMs);
        var step = JsonSerializer.Serialize(new { usage = new { }, tool_calls = new[] { Advisor("ask", new { inputTokens = 42 }) } });
        database.Row("atlas", "step", "assistant", "turn", NowMs - 1_000, step);
        database.Row("atlas", "review", "assistant", "turn", NowMs, Review());
        var reader = Reader(database);
        Assert.Equal(["minimaxCode:step#ask", "minimaxCode:review#check"], reader.Refresh(0)!.Completions.Select(c => c.Response?.Key));
        Assert.Empty(Assert.Single(reader.Agents).Work);

        database.Session("fork", NowMs);
        database.Row("fork", "step", "assistant", "turn", NowMs - 1_000, step);
        database.Row("fork", "review", "assistant", "turn", NowMs, Review());
        Assert.Empty(reader.Refresh(0)!.Completions);
        var fork = Assert.Single(reader.Agents, a => a.SessionId == "fork");
        Assert.Equal((AgentPhase.Idle, NowMs, "MiniMax-M3"), (fork.Phase, fork.LastLineMs, fork.Model));
    }

    [Fact]
    public void TheLowestRowIdOwnsAReviewEvenWhenTheOriginalAndForkArriveTogether()
    {
        using var database = new MinimaxRuntimeDatabase(_temp.Path);
        database.Session("atlas", NowMs);
        database.Session("fork", NowMs);
        var reader = Reader(database);
        reader.Refresh(0);

        database.Row("atlas", "review", "assistant", "turn", NowMs, Review());
        database.Row("fork", "review", "assistant", "turn", NowMs - 1, Review());
        var only = Assert.Single(reader.Refresh(0)!.Completions);
        Assert.Equal(database.Path + "#atlas", only.Response!.AgentId);
        var fork = Assert.Single(reader.Agents, a => a.SessionId == "fork");
        Assert.Equal(("MiniMax-M3", NowMs - 1), (fork.Model, fork.LastLineMs));

        database.Row("atlas", "next", "assistant", "turn", NowMs + 1, Review());
        Assert.Single(reader.Refresh(0)!.Completions);
        database.Row("fork", "next", "assistant", "turn", NowMs + 1, Review());
        Assert.Empty(reader.Refresh(0)!.Completions);
    }

    [Fact]
    public void ReadingAReviewKeyAgainUpdatesItsResponseOnlyInTheOwningDatabase()
    {
        using var database = new MinimaxRuntimeDatabase(_temp.Combine("first"));
        database.Session("atlas", NowMs);
        database.Row("atlas", "review", "assistant", "turn", NowMs, Review());
        var deduper = new Deduper();
        var first = Assert.Single(Reader(database, deduper).Refresh(0)!.Completions);
        Assert.True(first.IsCompletion);

        database.Execute("UPDATE local_runtime_message_rows SET created_at_ms = created_at_ms + 10");
        var again = Assert.Single(Reader(database, deduper).Refresh(0)!.Completions);
        Assert.False(again.IsCompletion);
        Assert.Equal(first.Response!.Key, again.Response!.Key);
        Assert.Equal(NowMs + 10, again.Response.EndMs);

        using var other = new MinimaxRuntimeDatabase(_temp.Combine("second"));
        other.Session("other", NowMs);
        other.Row("other", "review", "assistant", "turn", NowMs, Review());
        var reader = Reader(other, deduper);
        Assert.Empty(reader.Refresh(0)!.Completions);
        Assert.Equal("MiniMax-M3", Assert.Single(reader.Agents).Model);
    }
}
