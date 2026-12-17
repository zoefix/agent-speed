using System.Text;
using System.Text.Json;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.QianwenGo;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// The shared Qianwen Go fixture (<c>spec/fixtures/qianwen-expected.json</c>, METRICS 4.23): the thread logs read completely
/// through the app's tailer in the listed order with one deduper, discovery under a data root and under one account's
/// <c>projects</c> folder, and the text weights of the reasoning estimate. Kept apart from <c>parser-expected.json</c>
/// because Linux has no such source.
/// </summary>
public sealed class QianwenGoFixtureTests
{
    private static readonly Lazy<JsonDocument> ExpectedDocument = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(FixtureLocator.FixturesDirectory, "qianwen-expected.json"))));

    private static readonly Lazy<Dictionary<string, (QianwenGoParser Parser, RecordingSink Sink)>> Results = new(RunAll);

    private static JsonElement Expected => ExpectedDocument.Value.RootElement;

    public static TheoryData<string> FileNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Expected.GetProperty("order").EnumerateArray())
        {
            data.Add(name.GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FileNames))]
    public void ParsedFileMatchesExpectation(string relative)
    {
        var expected = Expected.GetProperty("files").GetProperty(relative);
        var (parser, sink) = Results.Value[relative];

        Assert.Equal(expected.GetProperty("source").GetString(), ParserFixtureTests.SourceName(parser.Source));
        Assert.Equal(expected.GetProperty("project").GetString(), parser.Project);
        Assert.Equal(expected.GetProperty("model").GetString(), parser.Model);
        Assert.Equal(expected.GetProperty("isSubagent").GetBoolean(), parser.IsSubagent);
        Assert.Equal(expected.GetProperty("phase").GetString(), ParserFixtureTests.PhaseName(parser.Phase));
        Assert.Equal(ParserFixtureTests.NullableLong(expected.GetProperty("inFlightStartMs")), parser.InFlightStartMs);
        Assert.Equal(ParserFixtureTests.NullableLong(expected.GetProperty("lastLineMs")), parser.LastLineMs);
        Assert.Equal(expected.GetProperty("malformedLines").GetInt64(), parser.MalformedLines);

        var wanted = expected.GetProperty("responses").EnumerateArray().ToList();
        var responses = sink.Latest;
        Assert.Equal(wanted.Select(r => r.GetProperty("key").GetString()!), responses.Select(r => r.Key));
        foreach (var (e, r) in wanted.Zip(responses))
        {
            var actual = new
            {
                StartMs = r.StartMs, r.EndMs, FirstMs = r.FirstMs, r.Tokens.Input, r.Tokens.CachedInput, r.Tokens.CacheWriteInput,
                r.Tokens.CacheWrite1hInput, r.Tokens.Output, r.Tokens.Reasoning, r.Model, r.Provider, r.Fast, r.Final, r.EstimatedReasoning,
            };
            var want = new
            {
                StartMs = ParserFixtureTests.NullableLong(e.GetProperty("startMs")), EndMs = e.GetProperty("endMs").GetInt64(),
                FirstMs = ParserFixtureTests.NullableLong(e.GetProperty("firstMs")), Input = e.GetProperty("input").GetInt64(),
                CachedInput = e.GetProperty("cachedInput").GetInt64(), CacheWriteInput = e.GetProperty("cacheWriteInput").GetInt64(),
                CacheWrite1hInput = e.GetProperty("cacheWrite1hInput").GetInt64(), Output = e.GetProperty("output").GetInt64(),
                Reasoning = e.GetProperty("reasoning").GetInt64(), Model = e.GetProperty("model").GetString(),
                Provider = e.GetProperty("provider").GetString(), Fast = e.GetProperty("fast").GetBoolean(),
                Final = e.GetProperty("final").GetBoolean(), EstimatedReasoning = e.GetProperty("estimatedReasoning").GetBoolean(),
            };
            Assert.True(want.ToString() == actual.ToString(), $"{relative} {r.Key}:\n want {want}\n got  {actual}");
            Assert.Equal((parser.Source, parser.AgentId), (r.Source, r.AgentId));
        }

        ParserFixtureTests.AssertModes(expected, relative, parser.Modes, responses, parser.SessionModes);
        ParserFixtureTests.AssertActions(expected, relative, parser.WorkActions);
    }

    [Theory]
    [MemberData(nameof(FileNames))]
    public void NoSessionHasAParent(string relative)
    {
        var parents = ParentLinks.Resolve(Results.Value.Values.Select(r => AgentLink.Of(r.Parser)).ToList(), StringComparer.Ordinal);
        Assert.Equal(Expected.GetProperty("files").GetProperty(relative).GetProperty("parentFile").GetString(),
            parents.GetValueOrDefault(Results.Value[relative].Parser.AgentId));
    }

    [Fact]
    public void FirstEmissionOfEachKeyIsTheOnlyCompletion()
    {
        foreach (var (_, sink) in Results.Value.Values)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (response, isCompletion) in sink.Emissions)
            {
                Assert.Equal(seen.Add(response.Key), isCompletion);
            }
        }
    }

    [Fact]
    public void DiscoveryAndTheWatcherFindTheSameThreadLogs()
    {
        foreach (var location in Expected.GetProperty("discover").EnumerateObject())
        {
            var root = FixtureLocator.PathOf(location.Name);
            var wanted = location.Value.EnumerateArray().Select(e => e.GetString()!).ToList();
            var found = TranscriptDiscovery.Enumerate(root, TranscriptNaming.QianwenGoSession).Select(f => Relative(f.Path))
                .Order(StringComparer.Ordinal).ToList();
            Assert.Equal(wanted, found);
            Assert.All(wanted, w => Assert.True(TranscriptDiscovery.IsAcceptablePath(root, FixtureLocator.PathOf(w), TranscriptNaming.QianwenGoSession), w));
            Assert.All(Expected.GetProperty("notTranscripts").EnumerateArray().Select(e => e.GetString()!),
                stray => Assert.False(TranscriptDiscovery.IsAcceptablePath(root, FixtureLocator.PathOf(stray), TranscriptNaming.QianwenGoSession), stray));
        }
    }

    [Fact]
    public void AProjectsFolderIsReadAsOneAccount()
    {
        foreach (var location in Expected.GetProperty("projectsFolder").EnumerateObject())
        {
            var root = FixtureLocator.FixturesDirectory + Path.DirectorySeparatorChar
                + location.Name.Replace('/', Path.DirectorySeparatorChar);
            var found = TranscriptDiscovery.Enumerate(root, TranscriptNaming.QianwenGoSession);
            var underAccount = found.Count > 0 && found.All(f => Relative(f.Path).StartsWith("qianwen/qwen-agent/u-5f2c9e/projects/", StringComparison.Ordinal))
                && found.Count == Expected.GetProperty("discover").GetProperty("qianwen/qwen-agent/u-5f2c9e/projects").GetArrayLength();
            Assert.True(location.Value.GetBoolean() == underAccount, location.Name);
        }
    }

    [Fact]
    public void TextWeightsFollowTheDesktopApp()
    {
        foreach (var entry in Expected.GetProperty("weights").EnumerateObject())
        {
            Assert.True(entry.Value.GetInt32() == QianwenGoReasoning.Weight(Encoding.UTF8.GetBytes(entry.Name)),
                $"{string.Join(' ', entry.Name.Select(c => ((int)c).ToString("X4")))}: got {QianwenGoReasoning.Weight(Encoding.UTF8.GetBytes(entry.Name))}");
        }
    }

    private static string Relative(string path) =>
        Path.GetRelativePath(FixtureLocator.FixturesDirectory, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>Reads each file the way the app and the history analysis do: whole, through the tailer, one shared deduper.</summary>
    private static Dictionary<string, (QianwenGoParser, RecordingSink)> RunAll()
    {
        var deduper = new Deduper();
        var results = new Dictionary<string, (QianwenGoParser, RecordingSink)>(StringComparer.Ordinal);
        foreach (var element in Expected.GetProperty("order").EnumerateArray())
        {
            var relative = element.GetString()!;
            var path = FixtureLocator.PathOf(relative);
            var parser = new QianwenGoParser(path, deduper);
            parser.ReadWholeFile();
            var sink = new RecordingSink();
            var batch = parser.NewBatch();
            new FileTailer(path).ReadAppended(batch);
            batch.ApplyTo(sink);
            results[relative] = (parser, sink);
        }

        return results;
    }
}
