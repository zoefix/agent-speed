using System.Text.Json;
using AgentSpeed.Core.CommandCode;
using AgentSpeed.Core.Droid;
using AgentSpeed.Core.Gemini;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Omp;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Pi;
using AgentSpeed.Core.WorkBuddy;

namespace AgentSpeed.Core.Tests;

public sealed class ParserFixtureTests
{
    private static readonly Lazy<JsonDocument> ExpectedDocument = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(FixtureLocator.FixturesDirectory, "parser-expected.json"))));

    private static readonly Lazy<Dictionary<string, FileResult>> Results = new(RunAll);

    internal static JsonElement Expected => ExpectedDocument.Value.RootElement;

    public static TheoryData<string> FileNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Expected.GetProperty("order").EnumerateArray())
        {
            data.Add(name.GetString()!);
        }

        return data;
    }

    [Fact]
    public void EveryFixtureFileIsListedInOrder()
    {
        var listed = Expected.GetProperty("order").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        var expectedFiles = Expected.GetProperty("files").EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Equal(expectedFiles, listed);
        foreach (var name in listed)
        {
            Assert.True(File.Exists(FixtureLocator.PathOf(name)), name);
        }
    }

    [Theory]
    [MemberData(nameof(FileNames))]
    public void ParsedFileMatchesExpectation(string relative)
    {
        var expected = Expected.GetProperty("files").GetProperty(relative);
        var actual = Results.Value[relative];
        var parser = actual.Parser;

        Assert.Equal(expected.GetProperty("source").GetString(), SourceName(parser.Source));
        Assert.Equal(expected.GetProperty("project").GetString(), parser.Project);
        Assert.Equal(expected.GetProperty("model").GetString(), parser.Model);
        Assert.Equal(expected.GetProperty("isSubagent").GetBoolean(), parser.IsSubagent);
        Assert.Equal(expected.GetProperty("phase").GetString(), PhaseName(parser.Phase));
        Assert.Equal(NullableLong(expected.GetProperty("inFlightStartMs")), parser.InFlightStartMs);
        Assert.Equal(NullableLong(expected.GetProperty("lastLineMs")), parser.LastLineMs);
        Assert.Equal(expected.GetProperty("malformedLines").GetInt64(), parser.MalformedLines);

        var responses = actual.Sink.Latest;
        AssertResponses(expected, relative, parser, responses);
        var (session, configured) = Context(relative, parser);
        AssertModes(expected, relative, parser.Modes, responses, session, configured);
        AssertActions(expected, relative, parser.WorkActions);
    }

    /// <summary>Every field of the file's responses, in emission order.</summary>
    internal static void AssertResponses(JsonElement expected, string relative, TranscriptParser parser, IReadOnlyList<ParsedResponse> responses)
    {
        var expectedResponses = expected.GetProperty("responses").EnumerateArray().ToList();
        Assert.Equal(
            expectedResponses.Select(r => r.GetProperty("key").GetString()!).ToList(),
            responses.Select(r => r.Key).ToList());

        for (var i = 0; i < expectedResponses.Count; i++)
        {
            var e = expectedResponses[i];
            var r = responses[i];
            var label = relative + " " + r.Key;
            Assert.True(NullableLong(e.GetProperty("startMs")) == r.StartMs, $"{label} startMs: expected {e.GetProperty("startMs")}, got {r.StartMs}");
            Assert.True(e.GetProperty("endMs").GetInt64() == r.EndMs, $"{label} endMs: expected {e.GetProperty("endMs")}, got {r.EndMs}");
            Assert.True(NullableLong(e.GetProperty("firstMs")) == r.FirstMs, $"{label} firstMs: expected {e.GetProperty("firstMs")}, got {r.FirstMs}");
            Assert.True(e.GetProperty("input").GetInt64() == r.Tokens.Input, $"{label} input: got {r.Tokens.Input}");
            Assert.True(e.GetProperty("cachedInput").GetInt64() == r.Tokens.CachedInput, $"{label} cachedInput: got {r.Tokens.CachedInput}");
            Assert.True(e.GetProperty("cacheWriteInput").GetInt64() == r.Tokens.CacheWriteInput, $"{label} cacheWriteInput: got {r.Tokens.CacheWriteInput}");
            Assert.True(e.GetProperty("output").GetInt64() == r.Tokens.Output, $"{label} output: got {r.Tokens.Output}");
            Assert.True(e.GetProperty("reasoning").GetInt64() == r.Tokens.Reasoning, $"{label} reasoning: got {r.Tokens.Reasoning}");
            Assert.True(e.GetProperty("model").GetString() == r.Model, $"{label} model: got {r.Model}");
            Assert.True(e.GetProperty("final").GetBoolean() == r.Final, $"{label} final: got {r.Final}");
            Assert.True(e.GetProperty("cacheWrite1hInput").GetInt64() == r.Tokens.CacheWrite1hInput,
                $"{label} cacheWrite1hInput: got {r.Tokens.CacheWrite1hInput}");
            Assert.True(e.GetProperty("provider").GetString() == r.Provider, $"{label} provider: got {r.Provider}");
            Assert.True(e.GetProperty("fast").GetBoolean() == r.Fast, $"{label} fast: got {r.Fast}");
            Assert.Equal(parser.Source, r.Source);
            Assert.Equal(parser.AgentId, r.AgentId);
        }
    }

    /// <summary>
    /// The actions of METRICS 6.10 (<c>actions</c>, listed for the files that have them): tool, digest, call time, the first
    /// result's time and outcome, and the model of the response that issued the call.
    /// </summary>
    internal static void AssertActions(JsonElement expected, string label, IReadOnlyList<AgentSpeed.Core.Work.WorkAction> actions)
    {
        if (!expected.TryGetProperty("actions", out var list))
        {
            return;
        }

        Assert.True(list.GetArrayLength() == actions.Count, $"{label}: expected {list.GetArrayLength()} actions, got {actions.Count}");
        var i = 0;
        foreach (var e in list.EnumerateArray())
        {
            var a = actions[i];
            var at = $"{label} action {i++}";
            Assert.Equal(e.GetProperty("tool").GetString(), a.Tool);
            Assert.True(e.GetProperty("digest").GetString() == AgentSpeed.Core.Work.ActionDigest.Hex(a.Digest), $"{at} digest");
            Assert.True(e.GetProperty("callMs").GetInt64() == a.AtMs, $"{at} callMs: got {a.AtMs}");
            Assert.True(NullableLong(e.GetProperty("resultMs")) == a.ResultMs, $"{at} resultMs: got {a.ResultMs}");
            bool? failed = e.GetProperty("failed").ValueKind == JsonValueKind.Null ? null : e.GetProperty("failed").GetBoolean();
            Assert.True(failed == a.Failed, $"{at} failed: got {a.Failed}");
            Assert.True(e.GetProperty("model").GetString() == a.Model, $"{at} model: got {a.Model}");
        }
    }

    [Theory]
    [MemberData(nameof(FileNames))]
    public void ParentFileMatchesExpectation(string relative)
    {
        var parents = ParentLinks.Resolve(
            Results.Value.Values.Select(r => AgentLink.Of(r.Parser)).ToList(), StringComparer.Ordinal);
        var expected = Expected.GetProperty("files").GetProperty(relative).GetProperty("parentFile").GetString();

        var parent = parents.GetValueOrDefault(Results.Value[relative].Parser.AgentId);
        var actual = parent is null
            ? null
            : Path.GetRelativePath(FixtureLocator.FixturesDirectory, parent).Replace(Path.DirectorySeparatorChar, '/');
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FirstEmissionOfEachKeyIsTheOnlyCompletion()
    {
        foreach (var (_, result) in Results.Value)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (response, isCompletion) in result.Sink.Emissions)
            {
                Assert.Equal(seen.Add(response.Key), isCompletion);
            }
        }
    }

    internal static string SourceName(SourceKind source) => source switch
    {
        SourceKind.Codex => "codex",
        SourceKind.ClaudeCode => "claudeCode",
        SourceKind.ClaudeDesktop => "claudeDesktop",
        SourceKind.DeepSeek => "deepseek",
        SourceKind.OpenCode => "opencode",
        SourceKind.Gemini => "gemini",
        SourceKind.Omp => "omp",
        SourceKind.Antigravity => "antigravity",
        SourceKind.WorkBuddy => "workbuddy",
        SourceKind.WorkBuddyAi => "workbuddyAi",
        SourceKind.Pi => "pi",
        SourceKind.OpenClaw => "openclaw",
        SourceKind.Droid => "droid",
        SourceKind.QoderCli => "qoderCli",
        SourceKind.CodeBuddyCode => "codebuddyCode",
        SourceKind.CommandCode => "commandCode",
        SourceKind.QianwenGo => "qianwenGo",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    internal static string PhaseName(AgentPhase phase) => phase switch
    {
        AgentPhase.Generating => "generating",
        AgentPhase.Tools => "tools",
        AgentPhase.Idle => "idle",
        _ => throw new ArgumentOutOfRangeException(nameof(phase)),
    };

    /// <summary>
    /// The current <c>effort</c> and <c>speed</c> (EXECUTION-MODES, Current values) and each response's <c>responseModes</c>
    /// (Native rules); entries without these keys are not checked.
    /// </summary>
    internal static void AssertModes(JsonElement expected, string label, ExecutionModes current, IEnumerable<ParsedResponse> responses,
        ExecutionModes? session = null, ExecutionModes? configured = null)
    {
        ExecutionModeAttribution? Current(ExecutionModeKind kind) =>
            ExecutionModes.Current(kind, current, session ?? ExecutionModes.Empty, configured ?? ExecutionModes.Empty) is { IsKnown: true } known ? known : null;
        if (expected.TryGetProperty("effort", out var effort))
            Assert.True(Attribution(effort) == View(Current(ExecutionModeKind.Effort)), $"{label} effort: got {Current(ExecutionModeKind.Effort)}");
        if (expected.TryGetProperty("speed", out var speed))
            Assert.True(Attribution(speed) == View(Current(ExecutionModeKind.Speed)), $"{label} speed: got {Current(ExecutionModeKind.Speed)}");
        if (!expected.TryGetProperty("responseModes", out var byKey)) return;
        var latest = responses.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Last().Modes, StringComparer.Ordinal);
        Assert.Equal(byKey.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal), latest.Keys.Order(StringComparer.Ordinal));
        foreach (var item in byKey.EnumerateObject())
        {
            var modes = latest[item.Name];
            Assert.True(Attribution(item.Value.GetProperty("effort")) == View(EffortAndSpeed.Effort(modes)),
                $"{label} {item.Name} effort: got {EffortAndSpeed.Effort(modes)}");
            Assert.True(Attribution(item.Value.GetProperty("speed")) == View(EffortAndSpeed.Speed(modes)),
                $"{label} {item.Name} speed: got {EffortAndSpeed.Speed(modes)}");
        }
    }

    /// <summary>
    /// The session-current and configured facts of a fixture agent, read by the app's own readers from the homes the fixture
    /// folders play, like the reference's <c>fixture_context</c>.
    /// </summary>
    private static (ExecutionModes Session, ExecutionModes Configured) Context(string relative, TranscriptParser parser)
    {
        var configured = new ConfiguredValues();
        if (relative.StartsWith("workbuddy/", StringComparison.Ordinal))
        {
            var root = WorkBuddyFixture.RootOf(parser.Source);
            var store = WorkBuddyPaths.Sessions(root);
            var session = WorkBuddyPaths.SessionId(parser.AgentId);
            store.Refresh([session]);
            return (store.Of(session), configured.Of(parser.Source, root, parser.AgentId, parser.Model));
        }

        // CodeBuddy Code has no session database, only the config folder's settings (EXECUTION-MODES).
        if (relative.StartsWith("codebuddy/", StringComparison.Ordinal))
        {
            return (parser.SessionModes, configured.Of(parser.Source, CodeBuddyCodeFixture.Root, parser.AgentId, parser.Model));
        }

        var folder = parser.Source switch
        {
            SourceKind.Codex => parser.AgentId[..(parser.AgentId.IndexOf(Path.DirectorySeparatorChar + "sessions" + Path.DirectorySeparatorChar, StringComparison.Ordinal) + 9)],
            SourceKind.Gemini => FixtureLocator.PathOf("gemini/tmp"),
            _ => string.Empty,
        };
        return (parser.SessionModes, configured.Of(parser.Source, folder, parser.AgentId, parser.Model));
    }

    private static (string, string, string?)? Attribution(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null
        : (value.GetProperty("mode").GetString()!, value.GetProperty("evidence").GetString()!,
            value.TryGetProperty("provider", out var provider) ? provider.GetString() : null);

    private static (string, string, string?)? View(ExecutionModeAttribution? value) =>
        value is { } known ? (known.Mode, known.Evidence, known.Provider) : null;

    internal static long? NullableLong(JsonElement element) =>
        element.ValueKind == JsonValueKind.Null ? null : element.GetInt64();

    /// <summary>Parses one fixture file completely, or its first <paramref name="maxLines"/> physical lines.</summary>
    internal static TranscriptParser ParseFixture(string relative, IDeduper deduper, IResponseSink sink, int? maxLines = null)
    {
        var path = FixtureLocator.PathOf(relative);
        var content = File.ReadAllBytes(path);
        if (relative.StartsWith("claude/", StringComparison.Ordinal))
        {
            return FeedLines(new ClaudeParser(path, deduper), content, sink, maxLines);
        }

        // Qoder CLI writes Claude's transcript format to its own folder (METRICS 4.19).
        if (relative.StartsWith("qoder-cli/", StringComparison.Ordinal))
        {
            return FeedLines(ClaudeParser.ForQoderCli(path, deduper), content, sink, maxLines);
        }

        // OpenClaw's agent-scoped Codex home is a Codex root (METRICS 2, 4.14).
        if (relative.StartsWith("codex/", StringComparison.Ordinal)
            || (relative.StartsWith("openclaw/", StringComparison.Ordinal) && relative.Contains("/codex-home/sessions/", StringComparison.Ordinal)))
        {
            var codex = new CodexParser(path, deduper);
            if (!relative.EndsWith(".jsonl.zst", StringComparison.Ordinal))
            {
                return FeedLines(codex, content, sink, maxLines);
            }

            var batch = codex.NewBatch();
            new ZstStreamTailer(path).ReadAppended(batch);
            batch.ApplyTo(sink);
            return codex;
        }

        if (relative.StartsWith("dsh/", StringComparison.Ordinal))
        {
            var dsh = new DshParser(path, deduper);
            var batch = dsh.NewBatch();
            new ZstdFrameTailer(path).ReadAppended(batch);
            batch.ApplyTo(sink);
            return dsh;
        }

        if (relative.StartsWith("gemini/", StringComparison.Ordinal))
        {
            var gemini = new GeminiParser(path, deduper);
            if (!gemini.IsDocument)
            {
                return FeedLines(gemini, content, sink, maxLines);
            }

            gemini.Feed(content, sink);
            return gemini;
        }

        if (relative.StartsWith("omp/", StringComparison.Ordinal))
        {
            return FeedLines(new OmpParser(path, deduper, OmpFixture.RootOf(path)), content, sink, maxLines);
        }

        // PI-Desktop's transcripts are the same source's; each file's first line decides its format (METRICS 4.13).
        if (relative.StartsWith("pi/", StringComparison.Ordinal) || relative.StartsWith("pi-desktop/", StringComparison.Ordinal))
        {
            return FeedLines(PiParser.ForPath(path, deduper), content, sink, maxLines);
        }

        // CodeBuddy Code writes WorkBuddy's format to its own config folder (METRICS 4.20).
        if (relative.StartsWith("workbuddy/", StringComparison.Ordinal) || relative.StartsWith("codebuddy/", StringComparison.Ordinal))
        {
            var workBuddy = relative.StartsWith("codebuddy/", StringComparison.Ordinal)
                ? new WorkBuddyParser(path, deduper, SourceKind.CodeBuddyCode, CodeBuddyCodeFixture.Root)
                : new WorkBuddyParser(path, deduper, WorkBuddyFixture.SourceOf(relative), WorkBuddyFixture.RootOf(WorkBuddyFixture.SourceOf(relative)));
            if (maxLines is not null)
            {
                return FeedLines(workBuddy, content, sink, maxLines);
            }

            // Through the tailer, like the app: a line still being written (no newline yet) is not read.
            var batch = workBuddy.NewBatch();
            new FileTailer(path).ReadAppended(batch);
            batch.ApplyTo(sink);
            return workBuddy;
        }

        // A Factory Droid session is read from its start with its sidecar, through the tailer like the app (METRICS 4.16).
        if (relative.StartsWith("droid/", StringComparison.Ordinal))
        {
            var droid = new DroidParser(path, deduper);
            if (maxLines is { } lines)
            {
                foreach (var (offset, raw) in PositionedLines(content).Take(lines))
                {
                    var length = raw.Length;
                    var text = length > 0 && raw[^1] == (byte)'\r' ? raw.AsSpan(0, length - 1) : raw;
                    droid.Feed(DroidLineReader.Read(text, offset, length));
                }

                return droid;
            }

            var batch = droid.NewBatch();
            new DroidTailer(path).ReadAppended(batch);
            batch.ApplyTo(sink);
            return droid;
        }

        if (relative.StartsWith("commandcode/", StringComparison.Ordinal))
        {
            return FeedLines(new CommandCodeParser(path, deduper), content, sink, maxLines);
        }

        throw new InvalidOperationException("Unknown fixture source: " + relative);
    }

    /// <summary>Newline-terminated lines with their byte offsets, as the reference's <c>droid_lines</c> yields them.</summary>
    internal static IEnumerable<(long Offset, byte[] Line)> PositionedLines(byte[] content)
    {
        var start = 0;
        int newline;
        while ((newline = Array.IndexOf(content, (byte)'\n', start)) >= 0)
        {
            yield return (start, content.AsSpan(start, newline - start).ToArray());
            start = newline + 1;
        }
    }

    private static TranscriptParser FeedLines<TLine>(TranscriptParser<TLine> parser, byte[] content, IResponseSink sink, int? maxLines)
        where TLine : struct
    {
        var lines = maxLines is { } count ? PhysicalLines(content).Take(count) : Feed.SplitJsonl(content);
        foreach (var line in lines)
        {
            parser.Feed(line, sink);
        }

        return parser;
    }

    /// <summary>Newline-terminated lines, blank ones included, as the reference's <c>read_lines</c> counts them.</summary>
    private static IEnumerable<byte[]> PhysicalLines(byte[] content)
    {
        var start = 0;
        int newline;
        while ((newline = Array.IndexOf(content, (byte)'\n', start)) >= 0)
        {
            yield return content.AsSpan(start, newline - start).ToArray();
            start = newline + 1;
        }
    }

    private static Dictionary<string, FileResult> RunAll()
    {
        var deduper = new Deduper();
        var results = new Dictionary<string, FileResult>(StringComparer.Ordinal);
        foreach (var element in Expected.GetProperty("order").EnumerateArray())
        {
            var relative = element.GetString()!;
            var sink = new RecordingSink();
            results[relative] = new FileResult(ParseFixture(relative, deduper, sink), sink);
        }

        return results;
    }

    private sealed record FileResult(TranscriptParser Parser, RecordingSink Sink);
}
