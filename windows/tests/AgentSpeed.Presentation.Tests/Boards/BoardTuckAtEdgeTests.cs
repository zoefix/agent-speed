using System.Text.Json.Nodes;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Settings.Boards;

namespace AgentSpeed.Presentation.Tests.Boards;

/// <summary>DESIGN 2c, Data model <c>tuckAtEdge</c>: off for a new board and for one saved by an earlier version, persisted with the board.</summary>
public class BoardTuckAtEdgeTests
{
    private const string IdA = "B0A2D000-0000-4000-8000-00000000000A";
    private const string IdB = "B0A2D000-0000-4000-8000-00000000000B";

    private static AppSettings Read(string boardsJson) => SettingsSerializer.Deserialize("{ \"boards\": " + boardsJson + " }");

    [Fact]
    public void ANewBoardAndOneFromAnEarlierVersionDoNotTuck()
    {
        var settings = Read("{ \"version\": 1, \"boards\": [ { \"id\": \"" + IdA + "\", \"style\": \"neon\", \"fadeWhenIdle\": true } ] }");
        var board = settings.Boards.Find(IdA)!;
        Assert.False(board.TuckAtEdge);
        Assert.True(board.FadeWhenIdle);

        // A new board copies nothing from the ones there are.
        var added = BoardEditing.SetTuckAtEdge(settings.Boards, IdA, true).Add(IdB);
        Assert.NotNull(added);
        Assert.False(added.Value.Board.TuckAtEdge);
        Assert.True(added.Value.Document.Find(IdA)!.TuckAtEdge);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("[]")]
    public void AValueThatIsNotABooleanReadsAsOff(string value)
    {
        var settings = Read("{ \"version\": 1, \"boards\": [ { \"id\": \"" + IdA + "\", \"tuckAtEdge\": " + value + " } ] }");

        Assert.False(settings.Boards.Find(IdA)!.TuckAtEdge);
    }

    [Fact]
    public void TheSwitchRoundTripsWithItsBoard()
    {
        var document = new BoardsDocument([new BoardDefinition(IdA), new BoardDefinition(IdB)]);
        var tucking = BoardEditing.SetTuckAtEdge(document, IdB, true);
        Assert.Same(tucking, BoardEditing.SetTuckAtEdge(tucking, "missing", true));

        var json = SettingsSerializer.Serialize(AppSettings.Default with { Boards = tucking });
        var boards = JsonNode.Parse(json)!["boards"]!["boards"]!;
        Assert.False(boards[0]!["tuckAtEdge"]!.GetValue<bool>());
        Assert.True(boards[1]!["tuckAtEdge"]!.GetValue<bool>());

        var back = SettingsSerializer.Deserialize(json).Boards;
        Assert.Equal(tucking, back);
        Assert.False(back.Find(IdA)!.TuckAtEdge);
        Assert.True(back.Find(IdB)!.TuckAtEdge);
        Assert.False(BoardEditing.SetTuckAtEdge(back, IdB, false).Find(IdB)!.TuckAtEdge);
    }
}
