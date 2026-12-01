using System.Text;
using AgentSpeed.Core.Gemini;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

public sealed class CodelyTests
{
    [Fact]
    public void TheChildKnowsItsModelBeforeTheFirstResponse()
    {
        var path = FixtureLocator.PathOf("codely/tmp/project/chats/child.jsonl");
        var parser = new GeminiParser(path, new Deduper(), codely: true);
        var sink = new RecordingSink();
        foreach (var line in File.ReadLines(path).Take(3))
        {
            parser.Feed(Encoding.UTF8.GetBytes(line), sink);
        }

        Assert.True(parser.IsSubagent);
        Assert.Equal(AgentPhase.Generating, parser.Phase);
        Assert.Equal("codely-core", parser.Model);
        Assert.Empty(sink.Latest);
    }

    [Fact]
    public void JournalUpsertsCallsAndLinksItsChild()
    {
        var root = FixtureLocator.PathOf("codely/tmp");
        var main = Path.Combine(root, "project", "chats", "root.jsonl");
        var child = Path.Combine(root, "project", "chats", "child.jsonl");
        var deduper = new Deduper();
        var parentParser = new GeminiParser(main, deduper, codely: true);
        var childParser = new GeminiParser(child, deduper, codely: true);

        static RecordingSink Read(string file, GeminiParser parser)
        {
            var sink = new RecordingSink();
            foreach (var line in File.ReadLines(file))
            {
                parser.Feed(Encoding.UTF8.GetBytes(line), sink);
            }

            return sink;
        }

        var responses = Read(main, parentParser).Emissions;
        Assert.Equal(["codely:call", "codely:call", "codely:answer"], responses.Select(e => e.Response.Key));
        Assert.Equal([true, false, true], responses.Select(e => e.IsCompletion));
        Assert.Equal([105L, 115L, 120L], responses.Select(e => e.Response.Tokens.Input));
        Assert.Equal([53L, 53L, 10L], responses.Select(e => e.Response.Tokens.Output));
        Assert.All(responses, item =>
        {
            Assert.Equal(SourceKind.Codely, item.Response.Source);
            Assert.Equal(item.Response.EndMs - 2000, item.Response.StartMs);
            Assert.Null(item.Response.FirstMs);
        });
        Assert.Equal(AgentPhase.Idle, parentParser.Phase);
        Assert.Equal(0, parentParser.MalformedLines);
        Assert.Equal("codely:child-answer", Assert.Single(Read(child, childParser).Latest).Key);
        Assert.True(childParser.IsSubagent);

        var links = ParentLinks.Resolve([AgentLink.Of(parentParser), AgentLink.Of(childParser)], LocationPaths.Comparer);
        Assert.Equal(main, links[child]);
        Assert.Equal(new[] { child, main }, GeminiDiscovery.Enumerate(root, codely: true).Select(f => f.Path).Order());
    }
}
