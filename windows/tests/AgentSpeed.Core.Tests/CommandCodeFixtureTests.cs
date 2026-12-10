using AgentSpeed.Core.CommandCode;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// parser-expected.json <c>commandCode</c> (METRICS 4.22): the traces, the tail read, the discovery and the roots of the reference's
/// <c>check_commandcode_roots</c>; the files themselves run with every other fixture in <see cref="ParserFixtureTests"/>.
/// </summary>
public sealed class CommandCodeFixtureTests
{
    public static TheoryData<string, int, string, long?> Traces()
    {
        var data = new TheoryData<string, int, string, long?>();
        foreach (var trace in CommandCodeFixture.Expected.GetProperty("traces").EnumerateArray())
        {
            data.Add(trace.GetProperty("file").GetString()!, trace.GetProperty("afterLine").GetInt32(), trace.GetProperty("phase").GetString()!,
                ParserFixtureTests.NullableLong(trace.GetProperty("inFlightStartMs")));
        }

        return data;
    }

    [Fact]
    public void EveryTraceAndTailReadIsListed() =>
        Assert.Equal((18, 1), (Traces().Count, CommandCodeFixture.Expected.GetProperty("tailReads").GetArrayLength()));

    [Theory]
    [MemberData(nameof(Traces))]
    public void PhaseAfterLineMatchesTrace(string file, int afterLine, string phase, long? inFlightStartMs)
    {
        var parser = ParserFixtureTests.ParseFixture(file, ReadFilesBefore(file), new RecordingSink(), afterLine);

        Assert.Equal((phase, inFlightStartMs), (ParserFixtureTests.PhaseName(parser.Phase), parser.InFlightStartMs));
    }

    /// <summary>A file that grows after startup is read from a byte offset: its header comes from its first line first.</summary>
    [Fact]
    public void ReadingFromAnOffsetTakesTheHeaderFirst()
    {
        var expected = CommandCodeFixture.Expected.GetProperty("tailReads")[0];
        var file = expected.GetProperty("file").GetString()!;
        var path = FixtureLocator.PathOf(file);
        var parser = new CommandCodeParser(path, ReadFilesBefore(file));
        var tailer = new FileTailer(path);
        var sink = new RecordingSink();

        tailer.StartAt(expected.GetProperty("offset").GetInt64(), StartAlignment.SkipPartialLine);
        var batch = parser.NewBatch();
        parser.PrepareBatch(batch, tailer.Offset);
        tailer.ReadAppended(batch);
        batch.ApplyTo(sink);

        Assert.Equal(expected.GetProperty("project").GetString(), parser.Project);
        Assert.Equal(expected.GetProperty("phase").GetString(), ParserFixtureTests.PhaseName(parser.Phase));
        Assert.Equal(ParserFixtureTests.NullableLong(expected.GetProperty("inFlightStartMs")), parser.InFlightStartMs);
        Assert.Equal(ParserFixtureTests.NullableLong(expected.GetProperty("lastLineMs")), parser.LastLineMs);
        Assert.Equal(expected.GetProperty("responseKeys").EnumerateArray().Select(k => k.GetString()!), sink.Latest.Select(r => r.Key));
    }

    /// <summary>Session files one folder down only: no sidecars, temps, nested or stray files, no <c>.trash</c>, nothing outside <c>projects</c>.</summary>
    [Fact]
    public void DiscoveryFindsSessionFilesOnly()
    {
        var found = TranscriptDiscovery.Enumerate(CommandCodeFixture.Root, Families.Naming(RootFamily.CommandCode))
            .Select(f => Path.GetRelativePath(FixtureLocator.FixturesDirectory, f.Path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

        Assert.Equal(CommandCodeFixture.Expected.GetProperty("discover").EnumerateArray().Select(d => d.GetString()!), found);
        Assert.Equal(TranscriptNaming.CommandCodeSession, Families.Naming(RootFamily.CommandCode));
        Assert.Equal(FixtureLocator.PathOf("commandcode/projects"), CommandCodeFixture.Root);
    }

    [Fact]
    public void WatcherPathsFollowTheDiscoveryRules()
    {
        var root = CommandCodeFixture.Root;
        string P(string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        bool Accepted(string relative) => TranscriptDiscovery.IsAcceptablePath(root, P(relative), TranscriptNaming.CommandCodeSession);

        Assert.True(Accepted("users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.jsonl"));
        Assert.False(Accepted("users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.checkpoints.jsonl"));
        Assert.False(Accepted("users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.prompts.jsonl"));
        Assert.False(Accepted("users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.jsonl.4242.tmp"));
        Assert.False(Accepted("users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13/nested.jsonl"));
        Assert.False(Accepted("users-dev-projects-lumen/.jsonl"));
        Assert.False(Accepted(".trash/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.jsonl"));
        Assert.False(Accepted("stray.jsonl"));
        Assert.False(TranscriptDiscovery.IsAcceptablePath(root, FixtureLocator.PathOf("commandcode/history.jsonl"), TranscriptNaming.CommandCodeSession));
    }

    [Fact]
    public void EveryFixtureFileIsAMainCommandCodeSessionWithoutAParent()
    {
        var files = ParserFixtureTests.Expected.GetProperty("files").EnumerateObject()
            .Where(f => f.Name.StartsWith("commandcode/", StringComparison.Ordinal)).ToList();

        Assert.Equal(6, files.Count);
        Assert.All(files, f => Assert.Equal(("commandCode", false), (f.Value.GetProperty("source").GetString(), f.Value.GetProperty("isSubagent").GetBoolean())));
        Assert.All(files, f => Assert.Null(f.Value.GetProperty("parentFile").GetString()));
    }

    /// <summary>The cases of the reference's <c>check_commandcode_roots</c>, then the same rules with Windows paths.</summary>
    [Theory]
    [InlineData(null, null, "/home/dev/.commandcode/projects")]
    [InlineData("/srv/h", null, "/srv/h/.commandcode/projects")]
    [InlineData(" \t", null, "/home/dev/.commandcode/projects")]
    [InlineData("/x", "/home/dev/.commandcode", "/home/dev/.commandcode/projects")]
    [InlineData(null, "/home/dev/cc/projects", "/home/dev/cc/projects")]
    [InlineData("", null, "/home/dev/.commandcode/projects")]
    [InlineData("\u001c\u00a0\u3000\n", null, "/home/dev/.commandcode/projects")]
    [InlineData("/srv/h/", null, "/srv/h/.commandcode/projects")]
    [InlineData(null, "/home/dev/cc/", "/home/dev/cc/projects")]
    [InlineData(null, "/home/dev/Projects", "/home/dev/Projects/projects")]
    public void TheRootIsBelowHomeOrTheChosenConfigFolder(string? home, string? setting, string root)
    {
        Func<string, string?> environment = key => key == CommandCodePaths.HomeVariable ? home : null;
        var actual = setting is null
            ? CommandCodePaths.AutomaticRoot(environment, windows: false, "/home/dev")
            : LocationPaths.ProjectsOf(setting, windows: false);

        Assert.Equal(root, actual);
    }

    [Theory]
    [InlineData(null, null, @"C:\Users\me\.commandcode\projects")]
    [InlineData(@"D:\msys64\home\me", null, @"D:\msys64\home\me\.commandcode\projects")]
    [InlineData("C:/msys64/home/me", null, @"C:/msys64/home/me\.commandcode\projects")]
    [InlineData("  ", null, @"C:\Users\me\.commandcode\projects")]
    [InlineData(null, @"D:\cc\", @"D:\cc\projects")]
    [InlineData(null, @"D:\cc\Projects", @"D:\cc\Projects")]
    public void WindowsPathsFollowTheSameRules(string? home, string? setting, string root)
    {
        Func<string, string?> environment = key => key == CommandCodePaths.HomeVariable ? home : null;
        var actual = setting is null
            ? CommandCodePaths.AutomaticRoot(environment, windows: true, @"C:\Users\me")
            : LocationPaths.ProjectsOf(setting, windows: true);

        Assert.Equal(root, actual);
    }

    private static Deduper ReadFilesBefore(string file)
    {
        var deduper = new Deduper();
        foreach (var relative in ParserFixtureTests.Expected.GetProperty("order").EnumerateArray().Select(e => e.GetString()!).TakeWhile(r => r != file))
        {
            ParserFixtureTests.ParseFixture(relative, deduper, new RecordingSink());
        }

        return deduper;
    }
}
