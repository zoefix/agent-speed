using System.Text;
using System.Text.Json;
using AgentSpeed.Core.MinimaxCode;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

public sealed class MinimaxCodeAdvisorParsingTests
{
    private static byte[] Step(object? result, string name = "advisor") => JsonSerializer.SerializeToUtf8Bytes(new
    {
        tool_calls = new[] { new { tool_call_result_data = result, tool_call_id = "ask", tool_name = name } },
        usage = new { output_tokens = 1 },
    });

    private static MinimaxCodeData Parse(byte[] json) => Assert.IsType<MinimaxCodeData>(MinimaxCodeData.Parse(json, "assistant"));

    [Theory]
    [InlineData(" custom_provider:local ", " family/model ", "custom_provider:local", "family/model")]
    [InlineData("  ", " family/model ", null, "family/model")]
    [InlineData(null, "MiniMax-M4", null, "MiniMax-M4")]
    [InlineData("minimax", "\t ", null, null)]
    [InlineData("minimax", null, null, null)]
    public void OnlyItsOwnModelAndProviderAreUsed(string? providerId, string? modelId, string? provider, string? model)
    {
        var result = JsonSerializer.Serialize(new { details = new { modelId, providerId, inputTokens = 1 } });
        var call = Assert.Single(Parse(Step(result)).Advisors);
        Assert.Equal((provider, model), (call.Provider, call.Model));
    }

    [Fact]
    public void CacheReadTakesPrecedenceWithinTheTotalInput()
    {
        var result = """{"details":{"inputTokens":11.9,"cacheReadTokens":7.5,"cacheWriteTokens":12,"outputTokens":5.7,"durationMs":987.9}}""";
        var call = Assert.Single(Parse(Step(result)).Advisors);
        Assert.Equal(new TokenCounts(11, 7, 4, 5), call.Tokens);
        Assert.Equal(987, call.DurationMs);

        result = """{"details":{"inputTokens":5,"cacheReadTokens":1e999,"cacheWriteTokens":3,"outputTokens":-1,"durationMs":1e999}}""";
        call = Assert.Single(Parse(Step(result)).Advisors);
        Assert.Equal(new TokenCounts(5, 5), call.Tokens);
        Assert.Null(call.DurationMs);

        result = """{"details":{"inputTokens":"5","cacheReadTokens":8,"cacheWriteTokens":4,"outputTokens":1e999,"durationMs":0.9}}""";
        call = Assert.Single(Parse(Step(result)).Advisors);
        Assert.Equal(new TokenCounts(Output: TokenCounts.MaxValue), call.Tokens);
        Assert.Null(call.DurationMs);
    }

    [Fact]
    public void AnInvalidResultLosesOnlyTheConsultation()
    {
        object?[] results =
        [
            null, new { details = new { inputTokens = 1 } }, "", "[]", "{", """{"details":[]}""",
            """{"details":{"inputTokens":1}}{}""", """{"details":{"inputTokens":1},"unknown":NaN}""",
            """{"details":{"inputTokens":1},"details":null}""", """{"details":{"inputTokens":1,"modelId":"\uD800"}}""",
            """{"text":{"details":{"outputTokens":1}}}""", """{"details":{"cacheReadTokens":1,"cacheWriteTokens":2}}""",
            """{"details":{"inputTokens":1},"unused":""" + new string('[', 513) + new string(']', 513) + "}",
        ];
        foreach (var result in results)
        {
            var row = Parse(Step(result));
            Assert.Empty(row.Advisors);
            Assert.Equal(1, row.Usage!.Counts.Output);
            Assert.Equal("advisor", Assert.Single(row.Actions).Tool);
        }
    }

    [Fact]
    public void LimitIsOneMiBOfDecodedUtf8IncludingIgnoredFields()
    {
        const string json = """{"details":{"inputTokens":1},"text":"中"}""";
        var atLimit = json + new string(' ', (1 << 20) - Encoding.UTF8.GetByteCount(json));
        Assert.Single(Parse(Step(atLimit)).Advisors);
        Assert.Empty(Parse(Step(atLimit + " ")).Advisors);
    }

    [Fact]
    public void OnlyTheRightToolOfTheRightRowWithAStringIdCounts()
    {
        const string tools = """
            [
              {"tool_name":"advisor_review","tool_call_id":"review","tool_call_result_data":"{\"details\":{\"outputTokens\":1}}"},
              {"tool_name":"advisor","tool_call_id":1,"tool_call_result_data":"{\"details\":{\"outputTokens\":2}}"},
              {"tool_name":"advisor","parent_tool_call_id":"run","tool_call_id":"nested","tool_call_result_data":"{\"details\":{\"outputTokens\":3}}"}
            ]
            """;
        var pending = Parse(Encoding.UTF8.GetBytes($$"""{"tool_calls":{{tools}}}"""));
        Assert.Equal(MinimaxCodeRowKind.Pending, pending.Kind);
        Assert.Empty(pending.Advisors);

        var step = Parse(Encoding.UTF8.GetBytes($$"""{"kind":false,"usage":{},"tool_calls":{{tools}}}"""));
        Assert.Equal("nested", Assert.Single(step.Advisors).Id);
        Assert.Empty(step.Actions);

        var json = Encoding.UTF8.GetBytes($$"""{"tool_calls":{{tools}},"usage":{"input_tokens":5},"kind":"advisor_review"}""");
        var review = Parse(json);
        Assert.Equal("review", Assert.Single(review.Advisors).Id);
        Assert.Empty(review.Actions);
        Assert.Empty(MinimaxCodeData.Parse(json, "user")!.Advisors);
    }

    [Fact]
    public void AStringThatCannotBeDecodedDoesNotHideLaterCalls()
    {
        var row = Parse("""
            {"usage":{},"tool_calls":[
              {"tool_name":"advisor","tool_call_id":"broken","tool_call_result_data":"\uD800"},
              {"tool_name":"advisor","tool_call_id":"valid","tool_call_result_data":"{\"details\":{\"modelId\":42,\"providerId\":\"p\",\"inputTokens\":1}}"}
            ]}
            """u8.ToArray());
        var call = Assert.Single(row.Advisors);
        Assert.Equal("valid", call.Id);
        Assert.Null(call.Model);
        Assert.Null(call.Provider);
    }

    [Fact]
    public void OtherToolsDoNotDecodeEvenAnAdvisorShapedResultBeforeTheirName()
    {
        // Reading the result or even just its model would allocate more than the whole budget.
        var result = JsonSerializer.Serialize(new { details = new { modelId = new string('x', 256 * 1024), outputTokens = 5 } });
        var json = Step(result, "read");
        _ = Parse(json);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var row = MinimaxCodeData.Parse(json, "assistant")!;
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024);
        Assert.Empty(row.Advisors);
        Assert.Equal("read", Assert.Single(row.Actions).Tool);
    }
}
