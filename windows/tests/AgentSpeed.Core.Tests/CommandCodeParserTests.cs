using AgentSpeed.Core.CommandCode;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>Command Code rules of METRICS 4.22, 6.10 and EXECUTION-MODES that the shared fixtures do not pin down.</summary>
public sealed class CommandCodeParserTests
{
    private const long T = 1_792_836_000_000;
    private const string Path = "/Users/me/.commandcode/projects/users-me-projects-atlas/s.jsonl";

    private readonly RecordingSink _sink = new();

    [Theory]
    [InlineData("3", true)]
    [InlineData("3.0", true)]
    [InlineData("3e0", true)]
    [InlineData("\"3\"", false)]
    [InlineData("true", false)]
    [InlineData("4", false)]
    public void OnlyAVersion3HeaderIsRead(string version, bool read)
    {
        var parser = Parse(CommandCodeLines.Header(T, version), CommandCodeLines.User(T + 5000, "a1", T + 1000),
            CommandCodeLines.Response(T + 5000, "a2", T + 4000, CommandCodeLines.Usage(900, 80)));

        Assert.Equal(read ? ("atlas", T + 5000, 1) : (null, (long?)null, 0), (parser.Project, parser.LastLineMs, _sink.Latest.Count));
    }

    [Fact]
    public void OnlyTheFirstHeaderCountsAndLinesBeforeItAreIgnored()
    {
        var parser = Parse(CommandCodeLines.Response(T, "a0", T, CommandCodeLines.Usage(10, 10)), CommandCodeLines.Header(T + 1000),
            CommandCodeLines.Header(T + 100_000, cwd: "/elsewhere/other"), CommandCodeLines.User(T + 5000, "a1", T + 2000),
            CommandCodeLines.Response(T + 5000, "a2", T + 4000, CommandCodeLines.Usage(900, 80)));

        Assert.Equal(("atlas", "commandcode:a2:" + (T + 5000)), (parser.Project, _sink.Latest.Single().Key));
        Assert.Equal((T + 2000, T + 4000), (_sink.Latest[0].StartMs, _sink.Latest[0].EndMs));
    }

    [Fact]
    public void InputIsAtLeastItsCachePartsAndOneHourWritesAtMostTheWrites()
    {
        Parse(CommandCodeLines.Header(T), CommandCodeLines.User(T + 5000, "a1", T + 1000),
            CommandCodeLines.Response(T + 5000, "a2", T + 4000, CommandCodeLines.Usage(1000, 80, cacheRead: 3000, cacheWrite: 500, cacheWrite1h: 900)),
            CommandCodeLines.Response(T + 6000, "a3", T + 5500, CommandCodeLines.Usage(0, 0)),
            CommandCodeLines.Response(T + 7000, "a4", T + 6500, null));

        Assert.Equal(new TokenCounts(3500, 3000, 500, 80, 0, 500), _sink.Latest.Single().Tokens);
    }

    /// <summary>The agent's model is that of the latest response that names one (METRICS 4.22 Metadata).</summary>
    [Fact]
    public void TheModelIsTheLatestResponsesThatNamesOne()
    {
        var parser = Parse(CommandCodeLines.Header(T), CommandCodeLines.Response(T + 5000, "a1", T + 4000, CommandCodeLines.Usage(900, 80)));
        Assert.Equal("claude-sonnet-5-5", parser.Model);

        Parse(parser, CommandCodeLines.Response(T + 9000, "a2", T + 8000, CommandCodeLines.Usage(0, 0), model: "gpt-5.5"));
        Assert.Equal("claude-sonnet-5-5", parser.Model);

        Parse(parser, CommandCodeLines.Response(T + 12_000, "a3", T + 11_000, CommandCodeLines.Usage(900, 80), model: null));
        Assert.Equal("claude-sonnet-5-5", parser.Model);
        Assert.Null(_sink.Latest[^1].Model);
    }

    /// <summary>
    /// One effort fact in file order: a selection or a model change replaces it, and each response carries only the effort it
    /// recorded itself (EXECUTION-MODES, Command Code).
    /// </summary>
    [Fact]
    public void EachResponseCarriesOnlyItsOwnEffort()
    {
        var parser = Parse(CommandCodeLines.Header(T), CommandCodeLines.Entry(T + 1000, "e1", "effort_change", ",\"effort\":\"max\""));
        Assert.Equal(("max", "selected"), Current(parser));

        Parse(parser, CommandCodeLines.Response(T + 5000, "a1", T + 4000, CommandCodeLines.Usage(900, 80)));
        Assert.Null(EffortAndSpeed.Effort(parser.Modes));
        Assert.Null(EffortAndSpeed.Effort(_sink.Latest[^1].Modes));

        Parse(parser, CommandCodeLines.Response(T + 9000, "a2", T + 8000, CommandCodeLines.Usage(900, 80), effort: "XHigh"));
        Assert.Equal(("xhigh", "recorded"), Current(parser));
        Assert.Equal("xhigh", EffortAndSpeed.Effort(_sink.Latest[^1].Modes)?.Mode);

        Parse(parser, CommandCodeLines.Entry(T + 10_000, "m1", "model_change", ",\"model\":\"gpt-5.5\""));
        Assert.Null(EffortAndSpeed.Effort(parser.Modes));

        Parse(parser, CommandCodeLines.Entry(T + 11_000, "e2", "effort_change", ",\"effort\":\"low\""),
            CommandCodeLines.Entry(T + 12_000, "e3", "effort_change", ",\"effort\":7"));
        Assert.Null(EffortAndSpeed.Effort(parser.Modes));
    }

    /// <summary>A call's time is its response's end; Command Code writes no error flag, so every outcome is unknown (METRICS 6.10).</summary>
    [Fact]
    public void ToolCallsAreTimedByTheirResponsesEndAndNeverFail()
    {
        var parser = Parse(CommandCodeLines.Header(T), CommandCodeLines.User(T + 30_000, "a1", T + 1000),
            CommandCodeLines.Response(T + 30_000, "a2", T + 4000, CommandCodeLines.Usage(900, 80), "claude-sonnet-5-5", null, "toolu_1", "toolu_2"));
        Assert.Equal(AgentPhase.Tools, parser.Phase);

        Parse(parser, CommandCodeLines.ToolResults(T + 30_000, "a3", "toolu_1", "toolu_2", "toolu_9"));

        Assert.Equal((AgentPhase.Generating, (long?)(T + 30_000)), (parser.Phase, parser.InFlightStartMs));
        Assert.Equal(2, parser.WorkActions.Count);
        Assert.All(parser.WorkActions, action => Assert.Equal(("shell_command", T + 4000, (long?)(T + 30_000), (bool?)null, "claude-sonnet-5-5"),
            (action.Tool, action.AtMs, action.ResultMs, action.Failed, action.Model)));
    }

    /// <summary>A run's error note has no <c>createdAt</c>: the run is over; a steering message keeps the phase.</summary>
    [Fact]
    public void AnErrorNoteEndsTheRunAndASteeringMessageStartsTheNextRequest()
    {
        var parser = Parse(CommandCodeLines.Header(T), CommandCodeLines.Response(T + 5000, "a1", T + 4000, CommandCodeLines.Usage(9, 9), "m", null, "toolu_1"),
            CommandCodeLines.ToolResults(T + 5000, "a2", "toolu_1"), CommandCodeLines.User(T + 5000, "a3", T + 4500, "steering"));
        Assert.Equal((AgentPhase.Generating, (long?)(T + 5000)), (parser.Phase, parser.InFlightStartMs));

        Parse(parser, CommandCodeLines.Response(T + 9000, "a4", T + 8000, CommandCodeLines.Usage(9, 9)));
        Assert.Equal(T + 4500, _sink.Latest[^1].StartMs);

        Parse(parser, CommandCodeLines.User(T + 12_000, "a5", T + 11_000), CommandCodeLines.User(T + 12_001, "a6", null));
        Assert.Equal((AgentPhase.Idle, (long?)null), (parser.Phase, parser.InFlightStartMs));
        Parse(parser, CommandCodeLines.Response(T + 15_000, "a7", T + 14_000, CommandCodeLines.Usage(9, 9)));
        Assert.Null(_sink.Latest[^1].StartMs);
    }

    [Fact]
    public void ALeadingByteOrderMarkIsAcceptedAndALaterDuplicateKeyWins()
    {
        var header = "\uFEFF" + CommandCodeLines.Header(T);
        var parser = Parse(header, CommandCodeLines.Response(T + 5000, "a1", T + 4000, CommandCodeLines.Usage(900, 80))[..^1] + ",\"message\":7}");

        Assert.Equal(("atlas", 0, AgentPhase.Idle), (parser.Project, _sink.Latest.Count, parser.Phase));
        Assert.Equal(T + 5000, parser.LastLineMs);
    }

    private static (string, string) Current(TranscriptParser parser) =>
        EffortAndSpeed.Effort(parser.Modes) is { } value ? (value.Mode, value.Evidence) : default;

    private CommandCodeParser Parse(params string[] lines) => Parse(new CommandCodeParser(Path, new Deduper()), lines);

    private CommandCodeParser Parse(CommandCodeParser parser, params string[] lines)
    {
        Feed.Lines(parser, _sink, lines);
        return parser;
    }
}
