using System.Text.Json.Nodes;
using AgentSpeed.Core;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Settings.Orbs;

namespace AgentSpeed.Presentation.Tests;

/// <summary>
/// DESIGN 2b, Data model <c>tuckAtEdge</c>: off for a new orb and for one saved by an earlier version, a boolean or off,
/// persisted with the orb, copied by Add, Duplicate and Split, and the target's kept by Merge.
/// </summary>
public class OrbTuckAtEdgeTests
{
    private const string IdA = "6F1C2A9E-0000-4000-8000-00000000000A";
    private const string IdB = "6F1C2A9E-0000-4000-8000-00000000000B";

    private static readonly SourceSet Two = SourceSet.Create([SourceKind.Codex, SourceKind.ClaudeCode]);

    private static AppSettings Read(string orbsJson) => SettingsSerializer.Deserialize("{ \"orbs\": " + orbsJson + " }");

    private static Func<string> Ids(params string[] ids)
    {
        var queue = new Queue<string>(ids);
        return () => queue.Count > 0 ? queue.Dequeue() : Guid.NewGuid().ToString();
    }

    [Fact]
    public void ANewOrbAndOneFromAnEarlierVersionDoNotTuck()
    {
        Assert.False(Assert.Single(AppSettings.Default.Orbs.Orbs).TuckAtEdge);
        Assert.False(new OrbDefinition(IdA).TuckAtEdge);

        var settings = Read("{ \"version\": 1, \"orbs\": [ { \"id\": \"" + IdA + "\", \"hideWhenIdle\": true, \"allSpaces\": false } ], " +
            "\"layouts\": { \"D\": { \"" + IdA + "\": { \"display\": \"D\", \"xAnchor\": \"high\", \"x\": 12, \"yAnchor\": \"fraction\", \"y\": 0.3, " +
            "\"tuckEdge\": \"right\" } } } }");
        var orb = settings.Orbs.Find(IdA)!;
        Assert.False(orb.TuckAtEdge);
        Assert.True(orb.HideWhenIdle);
        Assert.False(orb.AllSpaces);

        // The edge a drag chose is only remembered.
        Assert.Equal(OrbEdge.Right, settings.Orbs.RecordFor("D", IdA)!.Value.TuckEdge);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void AValueThatIsNotABooleanReadsAsOff(string value)
    {
        var settings = Read("{ \"version\": 1, \"orbs\": [ { \"id\": \"" + IdA + "\", \"tuckAtEdge\": " + value + " } ] }");

        Assert.False(settings.Orbs.Find(IdA)!.TuckAtEdge);
    }

    [Fact]
    public void TheSwitchRoundTripsWithItsOrb()
    {
        var document = new OrbsDocument([new OrbDefinition(IdA), new OrbDefinition(IdB)]);
        var tucking = OrbEditing.SetTuckAtEdge(document, IdB, true);
        Assert.Same(tucking, OrbEditing.SetTuckAtEdge(tucking, "missing", true));

        var json = SettingsSerializer.Serialize(AppSettings.Default with { Orbs = tucking });
        var orbs = JsonNode.Parse(json)!["orbs"]!["orbs"]!;
        Assert.False(orbs[0]!["tuckAtEdge"]!.GetValue<bool>());
        Assert.True(orbs[1]!["tuckAtEdge"]!.GetValue<bool>());

        var back = SettingsSerializer.Deserialize(json).Orbs;
        Assert.Equal(tucking, back);
        Assert.False(back.Find(IdA)!.TuckAtEdge);
        Assert.True(back.Find(IdB)!.TuckAtEdge);
        Assert.False(OrbEditing.SetTuckAtEdge(back, IdB, false).Find(IdB)!.TuckAtEdge);
    }

    [Fact]
    public void AddDuplicateAndSplitCopyItAndMergeKeepsTheTargets()
    {
        var tucking = new OrbDefinition("t") { TuckAtEdge = true, Sources = OrbSources.All };
        var plain = new OrbDefinition("p");
        var document = new OrbsDocument([tucking, plain]);

        Assert.True(OrbEditing.Add(document, "t", Two, Ids("added"))!.Document.Find("added")!.TuckAtEdge);
        Assert.False(OrbEditing.Add(document, "p", Two, Ids("added"))!.Document.Find("added")!.TuckAtEdge);
        Assert.True(OrbEditing.Duplicate(document, "t", Ids("copy"))!.Document.Find("copy")!.TuckAtEdge);

        var split = OrbEditing.Split(document, "t", Two, Ids("c1"))!.Document;
        Assert.True(split.Find("t")!.TuckAtEdge);
        Assert.True(split.Find("c1")!.TuckAtEdge);

        Assert.True(Assert.Single(OrbEditing.Merge(document, "t")!.Orbs).TuckAtEdge);
        Assert.False(Assert.Single(OrbEditing.Merge(document, "p")!.Orbs).TuckAtEdge);
    }
}
