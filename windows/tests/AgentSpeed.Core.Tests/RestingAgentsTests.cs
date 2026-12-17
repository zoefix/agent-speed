using AgentSpeed.Core.Engine;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Remote;

namespace AgentSpeed.Core.Tests;

/// <summary>DESIGN 2c, Resting rows: the engine's latest root agents of today per quiet (host, source) cell.</summary>
public sealed class RestingAgentsTests
{
    private const long Day1 = 1_792_454_400_000;
    private const long Day2 = Day1 + 86_400_000;
    private const long Now = Day1 + 10 * 3_600_000;
    private const long Minute = 60_000;

    private static SpeedEngine Engine() => new(Day1, zone: TimeZoneInfo.Utc);

    private static AgentInfo Agent(string id, long lastLineMs, SourceKind source = SourceKind.Codex, string? parent = null, bool subagent = false,
        string host = RemoteHost.LocalId) =>
        new(id, source, "p-" + id, "m1", subagent, AgentPhase.Idle, null, lastLineMs, parent) { Host = host };

    private static ParsedResponse Response(string key, string agent, long endMs) =>
        new(key, SourceKind.Codex, agent, "m1", endMs - 2000, endMs, new TokenCounts(Input: 100, Output: 200));

    private static string[] Ids(EngineFrame frame) => [.. frame.RestingAgents.Select(a => a.Info.Id)];

    [Fact]
    public void EachQuietCellGivesItsFiveLatestRootsOfTodayLatestFirstThenById()
    {
        var engine = Engine();
        for (var i = 0; i < 7; i++)
        {
            engine.UpdateAgent(Agent("c" + i, Now - 20 * Minute - i * Minute));
        }

        engine.UpdateAgent(Agent("g-b", Now - 21 * Minute + 30_000, SourceKind.Gemini));
        engine.UpdateAgent(Agent("g-a", Now - 21 * Minute + 30_000, SourceKind.Gemini));
        engine.UpdateAgent(Agent("g-midnight", Day1, SourceKind.Gemini));
        engine.UpdateAgent(Agent("g-yesterday", Day1 - 1, SourceKind.Gemini));

        var frame = engine.Compute(Now, Day1, observeLive: false);

        Assert.Empty(frame.Agents);
        Assert.Equal(["c0", "g-a", "g-b", "c1", "c2", "c3", "c4", "g-midnight"], Ids(frame));
        Assert.All(frame.RestingAgents, a =>
        {
            Assert.Equal(AgentPhase.Idle, a.Phase);
            Assert.Equal(Rate.Zero, a.Live);
            Assert.Null(a.ParentId);
        });
    }

    [Fact]
    public void TheDayChangeDropsYesterdaysRoots()
    {
        var engine = Engine();
        engine.UpdateAgent(Agent("evening", Day2 - 30 * Minute));
        Assert.Equal(["evening"], Ids(engine.Compute(Day2 - Minute, Day1, observeLive: false)));

        var after = engine.Compute(Day2 + Minute, Day2, observeLive: false);
        Assert.Empty(after.RestingAgents);

        engine.UpdateAgent(Agent("morning", Day2 + 2 * Minute));
        Assert.Equal(["morning"], Ids(engine.Compute(Day2 + 20 * Minute, Day2, observeLive: false)));
    }

    [Fact]
    public void SubAgentsAreNeverRestingRows()
    {
        var engine = Engine();
        engine.UpdateAgent(Agent("root", Now - 30 * Minute));
        engine.UpdateAgent(Agent("child", Now - 20 * Minute, parent: "root"));
        engine.UpdateAgent(Agent("marked", Now - 19 * Minute, subagent: true));
        engine.UpdateAgent(Agent("orphan", Now - 18 * Minute, parent: "gone"));
        engine.UpdateAgent(Agent("self", Now - 17 * Minute, parent: "self"));

        Assert.Equal(["self", "orphan", "root"], Ids(engine.Compute(Now, Day1, observeLive: false)));

        // Its parent arrives: the orphan is a sub-agent now.
        engine.UpdateAgent(Agent("gone", Now - 40 * Minute));
        Assert.Equal(["self", "root", "gone"], Ids(engine.Compute(Now + 1000, Day1, observeLive: false)));

        // Its parent's file disappears: the child is a root of its own.
        engine.RemoveAgent("root");
        Assert.Equal(["self", "child", "gone"], Ids(engine.Compute(Now + 2000, Day1, observeLive: false)));

        engine.SetParent("child", "gone");
        Assert.Equal(["self", "gone"], Ids(engine.Compute(Now + 3000, Day1, observeLive: false)));
    }

    [Fact]
    public void ACellWithAListedAgentGivesNoneUntilItGoesQuiet()
    {
        var engine = Engine();
        engine.UpdateAgent(Agent("busy", Now - Minute));
        engine.UpdateAgent(Agent("codex-old", Now - 30 * Minute));
        engine.UpdateAgent(Agent("claude-old", Now - 40 * Minute, SourceKind.ClaudeCode));

        var frame = engine.Compute(Now, Day1, observeLive: false);
        Assert.Equal(["busy"], frame.Agents.Select(a => a.Info.Id));
        Assert.Equal(["claude-old"], Ids(frame));

        var quiet = engine.Compute(Now + 10 * Minute, Day1, observeLive: false);
        Assert.Empty(quiet.Agents);
        Assert.Equal(["busy", "codex-old", "claude-old"], Ids(quiet));
    }

    [Fact]
    public void TheListIsKeptWhileOnlyBusyCellsChange()
    {
        var engine = Engine();
        engine.UpdateAgent(Agent("busy", Now - Minute));
        engine.UpdateAgent(Agent("claude-old", Now - 40 * Minute, SourceKind.ClaudeCode));
        var first = engine.Compute(Now, Day1, observeLive: false).RestingAgents;

        engine.UpdateAgent(Agent("busy", Now + 400));
        engine.Upsert(Response("r1", "busy", Now + 400), isCompletion: true, seeded: false);
        var second = engine.Compute(Now + 500, Day1, observeLive: false).RestingAgents;
        Assert.Same(first, second);

        engine.UpdateAgent(Agent("claude-old", Now - 40 * Minute, SourceKind.ClaudeCode) with { Model = "m2" });
        var third = engine.Compute(Now + 1000, Day1, observeLive: false).RestingAgents;
        Assert.NotSame(second, third);
        Assert.Equal("m2", Assert.Single(third).Info.Model);
    }

    [Fact]
    public void RemovedAgentsAndHostsLeave()
    {
        var engine = Engine();
        engine.TracksCells = true;
        engine.UpdateAgent(Agent("local", Now - 30 * Minute));
        engine.UpdateAgent(Agent("remote", Now - 20 * Minute, host: "h1"));
        engine.UpdateAgent(Agent("remote-claude", Now - 25 * Minute, SourceKind.ClaudeCode, host: "h1"));
        Assert.Equal(["remote", "remote-claude", "local"], Ids(engine.Compute(Now, Day1, observeLive: false)));

        engine.RemoveHost("h1");
        Assert.Equal(["local"], Ids(engine.Compute(Now + 1000, Day1, observeLive: false)));

        engine.RemoveAgent("local");
        Assert.Empty(engine.Compute(Now + 2000, Day1, observeLive: false).RestingAgents);
    }

    [Fact]
    public void ARestingRowCarriesItsRestingScoreUntilItsSampleLeaves()
    {
        var engine = Engine();
        var last = Now - 15 * Minute;
        engine.UpdateAgent(Agent("scored", last));
        engine.Upsert(Response("r1", "scored", last - 2 * Minute), isCompletion: true, seeded: true);
        engine.Upsert(Response("r2", "scored", last - Minute), isCompletion: true, seeded: true);
        engine.Upsert(Response("r3", "scored", last), isCompletion: true, seeded: true);

        var frame = engine.Compute(Now, Day1, observeLive: false);
        var row = Assert.Single(frame.RestingAgents);
        Assert.Equal(PerfForm.Resting, row.Intelligence.Score.Form);
        Assert.NotNull(row.Intelligence.Score.Score);
        Assert.Equal("scored", row.Intelligence.Score.AgentId);
        Assert.Equal(3, row.Perf!.N);

        var held = engine.Compute(last - 2 * Minute + PerfFormula.WindowMs, Day1, observeLive: false).RestingAgents;
        Assert.Same(frame.RestingAgents, held);

        // The oldest response leaves the 30 minutes: two remain, too few for a score.
        var expired = Assert.Single(engine.Compute(last - 2 * Minute + PerfFormula.WindowMs + 1, Day1, observeLive: false).RestingAgents);
        Assert.Equal(PerfForm.None, expired.Intelligence.Score.Form);
        Assert.Equal(2, expired.Perf!.N);
    }
}
