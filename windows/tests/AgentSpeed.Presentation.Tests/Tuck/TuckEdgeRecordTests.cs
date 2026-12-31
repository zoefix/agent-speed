using System.Text.Json.Nodes;
using AgentSpeed.Presentation.Boards;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Settings.Boards;
using AgentSpeed.Presentation.Settings.Orbs;

namespace AgentSpeed.Presentation.Tests.Tuck;

/// <summary>
/// DESIGN 2b, Data model <c>layouts</c>: the edge a drag chose (<c>tuckEdge</c>) stays with the position, and a window that
/// tucks stays docked when it takes another size.
/// </summary>
public class TuckEdgeRecordTests
{
    private const string IdA = "7C1C2A9E-0000-4000-8000-00000000000A";
    private const string IdB = "7C1C2A9E-0000-4000-8000-00000000000B";
    private const double R = 74;

    private static readonly OrbDisplay Main = new("MAIN", new RectD(0, 0, 1920, 1040), 1, true);
    private static readonly OrbDisplay Side = new("SIDE", new RectD(1920, 0, 2560, 1400), 1.5, false);
    private static readonly PointD Corner = new(1920 - 12 - R, 12 + R);

    private static OrbsDocument Orbs() => new([new OrbDefinition(IdA), new OrbDefinition(IdB)]);

    private static BoardsDocument Boards() => new([new BoardDefinition(IdA), new BoardDefinition(IdB)]);

    private static OrbEdge? EdgeOf(OrbLayoutResult result, string id) => result.Document.RecordFor(result.Arrangement, id)!.Value.TuckEdge;

    [Fact]
    public void TheChosenEdgeIsWrittenWithThePositionAndLeftOutWithoutOne()
    {
        var orbs = OrbArrangement.Commit(Orbs(), [Main], IdA, Corner, OrbEdge.Top);
        orbs = OrbArrangement.Commit(orbs, [Main], IdB, new PointD(600, 500));
        var boards = BoardArrangement.Commit(Boards(), [Main], IdA, new PointD(182, 500), OrbEdge.Left);
        boards = BoardArrangement.Commit(boards, [Main], IdB, new PointD(1200, 500));

        var json = SettingsSerializer.Serialize(AppSettings.Default with { Orbs = orbs, Boards = boards });
        var root = JsonNode.Parse(json)!;
        Assert.Equal("top", (string)root["orbs"]!["layouts"]!["MAIN"]![IdA]!["tuckEdge"]!);
        Assert.False(root["orbs"]!["layouts"]!["MAIN"]![IdB]!.AsObject().ContainsKey("tuckEdge"));
        Assert.Equal("left", (string)root["boards"]!["layouts"]!["MAIN"]![IdA]!["tuckEdge"]!);
        Assert.False(root["boards"]!["layouts"]!["MAIN"]![IdB]!.AsObject().ContainsKey("tuckEdge"));

        var back = SettingsSerializer.Deserialize(json);
        Assert.Equal(orbs, back.Orbs);
        Assert.Equal(boards, back.Boards);
        Assert.Equal(OrbEdge.Top, back.Orbs.RecordFor("MAIN", IdA)!.Value.TuckEdge);
        Assert.Equal(OrbEdge.Left, back.Boards.RecordFor("MAIN", IdA)!.Value.TuckEdge);
    }

    [Theory]
    [InlineData("\"middle\"")]
    [InlineData("\"Top\"")]
    [InlineData("3")]
    [InlineData("null")]
    public void AnUnknownEdgeReadsAsNone(string value)
    {
        var settings = SettingsSerializer.Deserialize("{ \"orbs\": { \"version\": 1, \"orbs\": [ { \"id\": \"" + IdA + "\" } ], \"layouts\": { \"MAIN\": { \"" +
            IdA + "\": { \"display\": \"MAIN\", \"xAnchor\": \"low\", \"x\": 12, \"yAnchor\": \"fraction\", \"y\": 0.5, \"tuckEdge\": " + value + " } } } } }");

        Assert.Equal(new OrbPositionRecord("MAIN", OrbAxis.Low(12), OrbAxis.Fraction(0.5)), settings.Orbs.RecordFor("MAIN", IdA));
    }

    [Fact]
    public void AValueOutsideTheEdgesDoesNotSurviveValidation()
    {
        var record = new OrbPositionRecord("MAIN", OrbAxis.Low(12), OrbAxis.Low(12));
        Assert.Null((record with { TuckEdge = (OrbEdge)9 }).Validated()!.Value.TuckEdge);
        Assert.Equal(OrbEdge.Bottom, (record with { TuckEdge = OrbEdge.Bottom }).Validated()!.Value.TuckEdge);
    }

    [Fact]
    public void ItStaysWhenAnotherWindowOrAnotherArrangementMovesTheWindow()
    {
        var document = OrbArrangement.Commit(Orbs(), [Main], IdA, Corner, OrbEdge.Top);
        document = OrbArrangement.Commit(document, [Main], IdB, Corner, OrbEdge.Right);

        // The later orb slides clear of the first one.
        var pushed = OrbArrangement.Resolve(document, [Main]);
        Assert.NotEqual(Corner, pushed.Locations[IdB].Center);
        Assert.Equal(OrbEdge.Top, EdgeOf(pushed, IdA));
        Assert.Equal(OrbEdge.Right, EdgeOf(pushed, IdB));

        Assert.Equal(OrbEdge.Top, EdgeOf(OrbArrangement.Resolve(document, [Main, Side]), IdA));
        Assert.Equal(OrbEdge.Top, EdgeOf(OrbArrangement.Resolve(document, [Side]), IdA));

        var boards = BoardArrangement.Commit(Boards(), [Main], IdA, new PointD(182, 500), OrbEdge.Left);
        var clear = BoardArrangement.Resolve(boards, [Main], [new OrbDisc(new PointD(182, 500), R)]);
        Assert.NotEqual(new PointD(182, 500), clear.Locations[IdA].Center);
        Assert.Equal(OrbEdge.Left, clear.Document.RecordFor(clear.Arrangement, IdA)!.Value.TuckEdge);
    }

    [Fact]
    public void ADragOrAMoveToAnotherPlaceForgetsIt()
    {
        var document = OrbArrangement.Commit(Orbs(), [Main], IdA, Corner, OrbEdge.Top);
        Assert.Null(OrbArrangement.Commit(document, [Main], IdA, new PointD(600, 500)).RecordFor("MAIN", IdA)!.Value.TuckEdge);
        Assert.Null(EdgeOf(OrbArrangement.MoveToNextCorner(document, [Main], null, IdA), IdA));
        Assert.Null(EdgeOf(OrbArrangement.ResetPosition(document, [Main], null, IdA), IdA));
    }

    [Fact]
    public void ADragChoosesAnEdgeOfTheDisplayItEndsOn()
    {
        var center = new PointD(1920 + 18 + 1.5 * R, 700);
        Assert.Equal(OrbEdge.Left, OrbArrangement.ChosenEdge([Main, Side], R, center with { X = center.X + 12 }, center));
        Assert.Null(OrbArrangement.ChosenEdge([Main, Side], R, center with { X = 2600 }, center));
        Assert.Null(OrbArrangement.ChosenEdge([], R, center, center));
    }

    [Fact]
    public void ATuckingOrbStaysDockedWithAnotherSize()
    {
        // 20 DIP from the right edge: docked for tucking, but farther in than the margin that a record is docked at.
        var center = new PointD(1920 - 20 - R, 520);
        var document = OrbArrangement.Commit(Orbs(), [Main], IdA, center, OrbEdge.Right);
        Assert.False(document.RecordFor("MAIN", IdA)!.Value.X.IsDocked);

        var kept = OrbArrangement.KeepDocked(document, [Main], IdA, center, 2 * R);
        var record = kept.RecordFor("MAIN", IdA)!.Value;
        Assert.Equal(OrbAxis.High(20), record.X);
        Assert.Equal(OrbAxis.Fraction(0.5), record.Y);
        Assert.Equal(OrbEdge.Right, record.TuckEdge);
        Assert.Equal(new PointD(1920 - 20 - 120, 520), OrbArrangement.Resolve(OrbEditing.SetSize(kept, IdA, 240), [Main]).Locations[IdA].Center);
    }

    [Fact]
    public void WhatIsDockedAlreadyOrRestsElsewhereKeepsItsRecord()
    {
        var docked = OrbArrangement.Commit(Orbs(), [Main], IdA, Corner, OrbEdge.Top);
        Assert.Same(docked, OrbArrangement.KeepDocked(docked, [Main], IdA, Corner, 2 * R));

        var free = OrbArrangement.Commit(Orbs(), [Main], IdA, new PointD(600, 500));
        Assert.Same(free, OrbArrangement.KeepDocked(free, [Main], IdA, new PointD(600, 500), 2 * R));
        Assert.Same(free, OrbArrangement.KeepDocked(free, [Main], IdB, new PointD(600, 500), 2 * R));
        Assert.Same(free, OrbArrangement.KeepDocked(free, [], IdA, new PointD(600, 500), 2 * R));
    }

    [Fact]
    public void ATuckingBoardStaysDockedWithAnotherSize()
    {
        var center = new PointD(20 + BoardPlacement.HalfSide(BoardSize.M, 1), 520);
        var document = BoardArrangement.Commit(Boards(), [Main], IdA, center, OrbEdge.Left);
        Assert.False(document.RecordFor("MAIN", IdA)!.Value.X.IsDocked);

        var kept = BoardArrangement.KeepDocked(document, [Main], IdA, center, BoardSize.M);
        Assert.Equal(OrbAxis.Low(20), kept.RecordFor("MAIN", IdA)!.Value.X);
        Assert.Equal(OrbEdge.Left, kept.RecordFor("MAIN", IdA)!.Value.TuckEdge);
        var resized = BoardArrangement.Resolve(BoardEditing.SetSize(kept, IdA, BoardSize.L), [Main], []);
        Assert.Equal(20 + BoardPlacement.HalfSide(BoardSize.L, 1), resized.Locations[IdA].Center.X, 6);
        Assert.Same(kept, BoardArrangement.KeepDocked(kept, [Main], IdA, center, BoardSize.M));
    }
}
