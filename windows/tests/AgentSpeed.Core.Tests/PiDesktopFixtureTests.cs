using System.Text.Json;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Pi;

namespace AgentSpeed.Core.Tests;

/// <summary>pi-desktop-expected.json (METRICS 4.13 <i>PI-Desktop</i>), like the reference's checks: every case the document lists.</summary>
public sealed class PiDesktopFixtureTests : IDisposable
{
    private static readonly Lazy<JsonElement> Document = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(FixtureLocator.PathOf("pi-desktop-expected.json"))).RootElement.Clone());

    private readonly TempDirectory _temp = new();

    private static JsonElement Expected => Document.Value;

    private static IEnumerable<string> Order => Expected.GetProperty("order").EnumerateArray().Select(e => e.GetString()!);

    public void Dispose() => _temp.Dispose();

    public static TheoryData<string> DataFolders()
    {
        var data = new TheoryData<string>();
        foreach (var c in Document.Value.GetProperty("dataFolders").EnumerateArray())
        {
            data.Add(c.GetProperty("why").GetString()!);
        }

        return data;
    }

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var name in Document.Value.GetProperty("order").EnumerateArray())
        {
            data.Add(name.GetString()!);
        }

        return data;
    }

    public static TheoryData<int> Traces()
    {
        var data = new TheoryData<int>();
        for (var i = 0; i < Document.Value.GetProperty("traces").GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(DataFolders))]
    public void TheDataFolderFollowsTheVariableThenThePointer(string why)
    {
        var c = Expected.GetProperty("dataFolders").EnumerateArray().Single(x => x.GetProperty("why").GetString() == why);
        var platform = c.GetProperty("platform").GetString();
        var (windows, macOS) = (platform == "windows", platform == "macos");
        var home = c.GetProperty("home").GetString()!;
        var env = c.GetProperty("env");
        string? Variable(string name) => env.TryGetProperty(name, out var value) ? value.GetString() : null;

        Assert.Equal(c.GetProperty("pointerPath").GetString(), PiDesktopPaths.PointerPath(Variable, windows, macOS, home));
        Assert.Equal(c.GetProperty("data").GetString(), PiDesktopPaths.DataFolder(Variable, windows, home, c.GetProperty("pointer")));
    }

    [Fact]
    public void AUserLocationNamesItsRoot()
    {
        foreach (var location in Expected.GetProperty("locations").EnumerateObject())
        {
            Assert.Equal(location.Value.GetString(), Relative(LocationRoots.User(LocationFolder.Pi, FixtureLocator.PathOf(location.Name))));
        }

        // A data folder and its sessions folder are one location (METRICS 2.1 Editing 2).
        var data = FixtureLocator.PathOf("pi-desktop/data");
        var lists = LocationLists.Automatic.Add(data, LocationFolder.Pi, [_temp.Combine("elsewhere")]).Lists;
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(Path.Combine(data, "sessions"), LocationFolder.Pi, [_temp.Combine("elsewhere")]).Outcome);
    }

    [Fact]
    public void DiscoveryFindsTheTranscriptsAndNoneOfTheirNeighbours()
    {
        foreach (var location in Expected.GetProperty("discover").EnumerateObject())
        {
            var root = LocationRoots.User(LocationFolder.Pi, FixtureLocator.PathOf(location.Name));
            var found = TranscriptDiscovery.Enumerate(root, TranscriptNaming.PiSession).Select(f => Relative(f.Path)).Order(StringComparer.Ordinal);
            Assert.Equal(location.Value.EnumerateArray().Select(e => e.GetString()!), found);
            Assert.All(location.Value.EnumerateArray(),
                name => Assert.True(TranscriptDiscovery.IsAcceptablePath(root, FixtureLocator.PathOf(name.GetString()!), TranscriptNaming.PiSession)));
            Assert.All(Expected.GetProperty("strays").EnumerateArray(),
                name => Assert.False(TranscriptDiscovery.IsAcceptablePath(root, FixtureLocator.PathOf(name.GetString()!), TranscriptNaming.PiSession)));
        }
    }

    [Fact]
    public void TheFirstLineDecidesTheFormat()
    {
        foreach (var file in Expected.GetProperty("formats").EnumerateObject())
        {
            var parser = (PiParser)ParserFixtureTests.ParseFixture(file.Name, new Deduper(), new RecordingSink(), maxLines: 1);
            Assert.True(file.Value.GetBoolean() == parser.IsDesktop, file.Name);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void AFileReadThroughItsTailerMatches(string relative)
    {
        var expected = Expected.GetProperty("files").GetProperty(relative);
        var sink = new RecordingSink();
        var parser = Read(PiParser.ForPath(FixtureLocator.PathOf(relative), Before(relative)), 0, StartAlignment.None, sink);
        TakeSession(parser);

        Assert.Equal(SourceKind.Pi, parser.Source);
        Assert.Equal(expected.GetProperty("project").GetString(), parser.Project);
        Assert.Equal(expected.GetProperty("model").GetString(), parser.Model);
        Assert.Equal(expected.GetProperty("isSubagent").GetBoolean(), parser.IsSubagent);
        Assert.Null(expected.GetProperty("parentFile").GetString());
        Assert.Null(parser.ParentPath);
        Assert.Equal(expected.GetProperty("phase").GetString(), ParserFixtureTests.PhaseName(parser.Phase));
        Assert.Equal(ParserFixtureTests.NullableLong(expected.GetProperty("inFlightStartMs")), parser.InFlightStartMs);
        Assert.Equal(ParserFixtureTests.NullableLong(expected.GetProperty("lastLineMs")), parser.LastLineMs);
        Assert.Equal(expected.GetProperty("malformedLines").GetInt64(), parser.MalformedLines);
        if (expected.TryGetProperty("phaseSinceMs", out var since))
        {
            Assert.Equal(ParserFixtureTests.NullableLong(since), parser.PhaseSinceMs);
        }

        ParserFixtureTests.AssertResponses(expected, relative, parser, sink.Latest);
        ParserFixtureTests.AssertModes(expected, relative, parser.Modes, sink.Latest, parser.SessionModes);
        ParserFixtureTests.AssertActions(expected, relative, parser.WorkActions);
    }

    [Theory]
    [MemberData(nameof(Traces))]
    public void TheWorkStateFollowsTheLanes(int index)
    {
        var trace = Expected.GetProperty("traces")[index];
        var relative = trace.GetProperty("file").GetString()!;
        var parser = ParserFixtureTests.ParseFixture(relative, Before(relative), new RecordingSink(), trace.GetProperty("afterLine").GetInt32());

        Assert.Equal(
            (trace.GetProperty("phase").GetString()!, ParserFixtureTests.NullableLong(trace.GetProperty("phaseSinceMs")),
                ParserFixtureTests.NullableLong(trace.GetProperty("inFlightStartMs"))),
            (ParserFixtureTests.PhaseName(parser.Phase), parser.PhaseSinceMs, parser.InFlightStartMs));
    }

    [Fact]
    public void ReadingFromAnOffsetTakesTheFirstLineFirst()
    {
        foreach (var tail in Expected.GetProperty("tailReads").EnumerateArray())
        {
            var relative = tail.GetProperty("file").GetString()!;
            var sink = new RecordingSink();
            var parser = Read(PiParser.ForPath(FixtureLocator.PathOf(relative), Before(relative)), tail.GetProperty("offset").GetInt64(),
                StartAlignment.SkipToNextLine, sink);

            Assert.True(parser.IsDesktop);
            Assert.Equal(tail.GetProperty("responseKeys").EnumerateArray().Select(k => k.GetString()!), sink.Latest.Select(r => r.Key));
            Assert.Equal(tail.GetProperty("phase").GetString(), ParserFixtureTests.PhaseName(parser.Phase));
            Assert.Equal(ParserFixtureTests.NullableLong(tail.GetProperty("inFlightStartMs")), parser.InFlightStartMs);
            Assert.Equal(ParserFixtureTests.NullableLong(tail.GetProperty("lastLineMs")), parser.LastLineMs);
        }
    }

    /// <summary>
    /// A transcript replaced while the app runs: the tailer starts over, the same keys merge, the actions carry on, and neither a response
    /// nor a tool result counts twice.
    /// </summary>
    [Fact]
    public void AReplacedTranscriptMergesByKey()
    {
        foreach (var rewrite in Expected.GetProperty("rewrites").EnumerateArray())
        {
            var relative = rewrite.GetProperty("file").GetString()!;
            var path = _temp.Combine(Path.GetFileName(relative));
            File.WriteAllBytes(path, File.ReadAllBytes(FixtureLocator.PathOf(rewrite.GetProperty("before").GetString()!)));
            var parser = PiParser.ForPath(path, Before(relative));
            var results = new ResultCollector();
            parser.CallSink = results;
            var tailer = new FileTailer(path);
            var sink = new RecordingSink();
            Assert.False(Append(parser, tailer, sink));
            Assert.Equal(rewrite.GetProperty("phaseBefore").GetString(), ParserFixtureTests.PhaseName(parser.Phase));

            var next = _temp.Combine("next.tmp");
            File.WriteAllBytes(next, File.ReadAllBytes(FixtureLocator.PathOf(relative)));
            File.Move(next, path, overwrite: true);
            Assert.True(Append(parser, tailer, sink));

            Assert.True(parser.IsDesktop);
            Assert.Equal(rewrite.GetProperty("phase").GetString(), ParserFixtureTests.PhaseName(parser.Phase));
            Assert.Equal(rewrite.GetProperty("model").GetString(), parser.Model);
            ParserFixtureTests.AssertResponses(rewrite, relative, parser, sink.Latest);
            Assert.Equal(sink.Latest.Count, sink.Emissions.Count(e => e.IsCompletion));
            ParserFixtureTests.AssertActions(rewrite, relative, parser.WorkActions);
            Assert.Equal(rewrite.GetProperty("toolResults").GetInt32(), results.Results.Count);
        }
    }

    private static string Relative(string path) =>
        Path.GetRelativePath(FixtureLocator.FixturesDirectory, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The dedupe set after every file before <paramref name="relative"/> was read, in the document's order.</summary>
    private static Deduper Before(string relative)
    {
        var deduper = new Deduper();
        foreach (var name in Order.TakeWhile(name => name != relative))
        {
            ParserFixtureTests.ParseFixture(name, deduper, new RecordingSink());
        }

        return deduper;
    }

    private static PiParser Read(PiParser parser, long offset, StartAlignment alignment, IResponseSink sink)
    {
        var tailer = new FileTailer(parser.AgentId);
        tailer.StartAt(offset, alignment);
        Append(parser, tailer, sink);
        return parser;
    }

    /// <summary>One read as the monitor does it; true when the file was replaced.</summary>
    private static bool Append(PiParser parser, FileTailer tailer, IResponseSink sink)
    {
        var batch = parser.NewBatch();
        parser.PrepareBatch(batch, tailer.Offset);
        var replaced = tailer.ReadAppended(batch).WasReset;
        if (replaced)
        {
            parser.Reset();
        }

        batch.ApplyTo(sink);
        return replaced;
    }

    private static void TakeSession(PiParser parser)
    {
        if (parser.IsDesktop)
        {
            var store = new PiDesktopStore(PiDesktopPaths.DatabaseOf(parser.AgentId));
            store.Refresh([PiDesktopPaths.SessionId(parser.AgentId)]);
            parser.DesktopSession = store.Of(PiDesktopPaths.SessionId(parser.AgentId));
        }
    }
}
