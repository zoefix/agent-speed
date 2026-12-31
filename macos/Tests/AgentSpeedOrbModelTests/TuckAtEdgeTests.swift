import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeedOrbModel

/// DESIGN 2b and 2c Data model `tuckAtEdge`: off for a new orb or board and for one saved by an earlier version, tolerant
/// of a value that is not a boolean, persisted, copied by Add, Duplicate and Split, kept by the target of a Merge, and
/// in the board's context menu.
@Suite("Tuck at edge switch")
struct TuckAtEdgeTests {
    static let detected = OrbAvailability(detected: [.codex, .claudeCode, .gemini])

    static func orb(_ json: String) throws -> OrbConfig {
        try JSONDecoder().decode(OrbConfig.self, from: Data(json.utf8))
    }

    static func board(_ json: String) throws -> BoardConfig {
        try JSONDecoder().decode(BoardConfig.self, from: Data(json.utf8))
    }

    @Test func savedWithoutTheSwitchNothingTucks() throws {
        let orbs = #"{"version":1,"orbs":[{"id":"a","hideWhenIdle":true,"allSpaces":false,"visible":true}],"#
            + #""layouts":{"D":{"a":{"display":"D","xAnchor":"high","x":12,"yAnchor":"fraction","y":0.3,"tuckEdge":"right"}}}}"#
        let document = try #require(OrbsDocument(data: Data(orbs.utf8)))
        let orb = try #require(document.orb("a"))
        #expect(!orb.tuckAtEdge && orb.hideWhenIdle && !orb.allSpaces)
        #expect(document.entry(orb: "a", arrangement: "D")?.record.tuckEdge == .right, "the edge a drag chose is only remembered")
        #expect(try !Self.board(#"{"id":"b","style":"neon","fadeWhenIdle":true}"#).tuckAtEdge)
        #expect(!OrbConfig(id: "x").tuckAtEdge && !OrbConfig.makeDefault(id: "y").tuckAtEdge && !BoardConfig(id: "z").tuckAtEdge)
    }

    @Test func aValueThatIsNotABooleanReadsAsOff() throws {
        for value in [#""yes""#, #""true""#, "1", "null", "[]", "{}"] {
            #expect(try !Self.orb(#"{"id":"a","tuckAtEdge":\#(value)}"#).tuckAtEdge)
            #expect(try !Self.board(#"{"id":"b","tuckAtEdge":\#(value)}"#).tuckAtEdge)
        }
        #expect(try Self.orb(#"{"id":"a","tuckAtEdge":true}"#).tuckAtEdge)
        #expect(try Self.board(#"{"id":"b","tuckAtEdge":true}"#).tuckAtEdge)
    }

    @Test func theSwitchPersists() throws {
        var orbs = OrbsDocument(orbs: [OrbConfig(id: "a"), OrbConfig(id: "b")])
        orbs = OrbEditing.setToggle(\.tuckAtEdge, true, of: "b", in: orbs)
        let orbsJSON = try #require(String(data: orbs.data(), encoding: .utf8))
        #expect(orbsJSON.contains(#""tuckAtEdge":true"#) && orbsJSON.contains(#""tuckAtEdge":false"#))
        #expect(OrbsDocument(data: orbs.data()) == orbs)

        var boards = BoardsDocument.empty
        boards.add(id: "a")
        boards.add(id: "b")
        boards.setTuckAtEdge(true, of: "b")
        boards.setTuckAtEdge(true, of: "missing")
        let boardsJSON = try #require(String(data: boards.data(), encoding: .utf8))
        #expect(boardsJSON.contains(#""tuckAtEdge":true"#) && boardsJSON.contains(#""tuckAtEdge":false"#))
        let restored = try #require(BoardsDocument(data: boards.data()))
        #expect(restored == boards && restored.board("b")?.tuckAtEdge == true && restored.board("a")?.tuckAtEdge == false)
    }

    @Test func addDuplicateAndSplitCopyItAndMergeKeepsTheTargets() throws {
        let template = OrbConfig(id: "a", sources: .explicit([.codex, .claudeCode]), tuckAtEdge: true)
        let doc = OrbsDocument(orbs: [template, OrbConfig(id: "b")])
        let added = try #require(OrbEditing.add(to: doc, copying: "a", availability: Self.detected, newId: "n"))
        #expect(added.orb("n")?.tuckAtEdge == true)
        let plain = try #require(OrbEditing.add(to: doc, copying: "b", availability: Self.detected, newId: "n"))
        #expect(plain.orb("n")?.tuckAtEdge == false)
        let duplicated = try #require(OrbEditing.duplicate("a", in: doc, newId: "c"))
        #expect(duplicated.orb("c")?.tuckAtEdge == true)
        let split = try #require(OrbEditing.split("a", in: doc, availability: Self.detected, newIds: ["s1"]))
        #expect(split.document.orb("a")?.tuckAtEdge == true && split.document.orb("s1")?.tuckAtEdge == true)
        #expect(try #require(OrbEditing.merge(doc, keeping: "a")).orb("a")?.tuckAtEdge == true)
        #expect(try #require(OrbEditing.merge(doc, keeping: "b")).orb("b")?.tuckAtEdge == false)
        // A new board copies nothing.
        var boards = BoardsDocument.empty
        boards.add(id: "a")
        boards.setTuckAtEdge(true, of: "a")
        let fresh = boards.add(id: "b")
        #expect(fresh?.tuckAtEdge == false)
    }

    @Test func theBoardMenuOffersItAfterClickThrough() throws {
        var document = BoardsDocument.empty
        document.add(id: "b")
        document.setTuckAtEdge(true, of: "b")
        let items = BoardMenuModel.context(try #require(document.board("b")), document: document)
        let index = try #require(items.firstIndex(of: .toggle(.tuck, on: true)))
        #expect(items[index - 1] == .toggle(.clickThrough, on: false) && items[index - 2] == .toggle(.alwaysOnTop, on: true))
        #expect(BoardMenuModel.Toggle.tuck.rawValue == "menu.tuck")
    }
}
