import CoreGraphics
import Foundation
import Testing
@testable import AgentSpeedOrbModel

/// DESIGN 2 *Tuck into the edge*: which edge a window tucks into, where its handle and the handle's pointer target are,
/// always inside the usable area of its own display, and how the window shrinks into the handle.
@Suite("Edge tuck geometry")
struct EdgeTuckGeometryTests {
    /// The usable area of a display left of the main one, smaller than the display on every side.
    static let area = CGRect(x: -1400, y: -780, width: 1360, height: 710)
    static let half: CGFloat = 74

    /// A window `distance` from `edge`, in the middle of it.
    static func center(at edge: OrbDockedEdge, distance: CGFloat) -> CGPoint {
        switch edge {
        case .left: CGPoint(x: area.minX + half + distance, y: area.midY)
        case .right: CGPoint(x: area.maxX - half - distance, y: area.midY)
        case .top: CGPoint(x: area.midX, y: area.maxY - half - distance)
        case .bottom: CGPoint(x: area.midX, y: area.minY + half + distance)
        }
    }

    // MARK: Which edge

    @Test(arguments: OrbDockedEdge.allCases)
    func aDragChoosesTheEdgeItSnapsTo(edge: OrbDockedEdge) {
        for distance in [CGFloat(24.01), 24, 12, 1, -10] {
            let released = Self.center(at: edge, distance: distance)
            let resting = OrbSnap.snapped(released, radius: Self.half, in: Self.area)
            let chosen = EdgeTuckGeometry.chosenEdge(released: released, resting: resting, half: Self.half, visible: Self.area)
            #expect(chosen == (distance <= 24 ? edge : nil), "released \(distance) pt from the \(edge.rawValue) edge")
        }
    }

    @Test func inACornerTheNearerEdgeWinsUnlessTheWindowRestsElsewhere() {
        let released = CGPoint(x: Self.area.minX + 84, y: Self.area.maxY - 75)
        let resting = OrbSnap.snapped(released, radius: Self.half, in: Self.area)
        func chosen(_ resting: CGPoint) -> OrbDockedEdge? {
            EdgeTuckGeometry.chosenEdge(released: released, resting: resting, half: Self.half, visible: Self.area)
        }
        #expect(chosen(resting) == .top)
        #expect(chosen(CGPoint(x: Self.area.midX, y: Self.area.midY)) == nil, "another window kept it from the corner")
        #expect(chosen(CGPoint(x: resting.x, y: Self.area.midY)) == .left, "pushed down along the left edge")
    }

    @Test func theChosenEdgeCountsWhileTheWindowIsDockedThere() {
        let corner = CGPoint(x: Self.area.maxX - 12 - Self.half, y: Self.area.maxY - 12 - Self.half)
        func edge(_ chosen: OrbDockedEdge?, _ center: CGPoint) -> OrbDockedEdge? {
            EdgeTuckGeometry.edge(chosen: chosen, center: center, half: Self.half, visible: Self.area)
        }
        #expect(edge(.top, corner) == .top)
        #expect(edge(nil, corner) == .right, "left and right come before top and bottom")
        #expect(edge(.left, corner) == .right, "it is not docked there any more")
        #expect(edge(nil, Self.center(at: .bottom, distance: 24)) == .bottom)
        #expect(edge(.bottom, CGPoint(x: Self.area.midX, y: Self.area.midY)) == nil)
        #expect(edge(nil, OrbSnap.defaultCenter(radius: Self.half, in: Self.area)) == .right, "the default corner is docked")
    }

    // MARK: The handle

    @Test(arguments: OrbDockedEdge.allCases)
    func theHandleIsFlushWithItsEdgeAndLevelWithTheWindow(edge: OrbDockedEdge) {
        let center = Self.center(at: edge, distance: 12)
        let handle = EdgeTuckGeometry.handle(at: edge, center: center, visible: Self.area)
        let target = EdgeTuckGeometry.target(at: edge, center: center, visible: Self.area)
        #expect(handle.size == (edge.isVertical ? CGSize(width: 10, height: 56) : CGSize(width: 56, height: 10)))
        #expect(target.size == (edge.isVertical ? CGSize(width: 16, height: 68) : CGSize(width: 68, height: 16)))
        #expect(target.contains(handle) && Self.area.contains(target))
        let window = EdgeTuckGeometry.handleWindow(at: edge, center: center, visible: Self.area, margin: 12)
        #expect(window.contains(handle) && Self.area.contains(window), "its shadow never reaches another display")
        for rect in [handle, target, window] {
            switch edge {
            case .left: #expect(rect.minX == Self.area.minX && abs(rect.midY - center.y) <= 0.5)
            case .right: #expect(rect.maxX == Self.area.maxX && abs(rect.midY - center.y) <= 0.5)
            case .top: #expect(rect.maxY == Self.area.maxY && abs(rect.midX - center.x) <= 0.5)
            case .bottom: #expect(rect.minY == Self.area.minY && abs(rect.midX - center.x) <= 0.5)
            }
        }
        // The way from the handle to the window counts as the window.
        let corridor = EdgeTuckGeometry.corridor(at: edge, center: center, visible: Self.area)
        #expect(corridor.contains(target) && EdgeTuckGeometry.covers(corridor, center))
    }

    @Test func theHandleStaysInsideAnAreaSmallerThanItself() {
        let tiny = CGRect(x: 0, y: 0, width: 200, height: 40)
        let handle = EdgeTuckGeometry.handle(at: .left, center: CGPoint(x: 20, y: 20), visible: tiny)
        #expect(tiny.contains(handle) && handle.height == 40)
    }

    @Test func aPointerPushedToTheEndOfADisplayIsStillOnTheTarget() {
        let center = Self.center(at: .top, distance: 12)
        let target = EdgeTuckGeometry.target(at: .top, center: center, visible: Self.area)
        #expect(EdgeTuckGeometry.covers(target, CGPoint(x: center.x, y: Self.area.maxY)))
        #expect(!EdgeTuckGeometry.covers(target, CGPoint(x: center.x, y: Self.area.maxY + 0.5)))
        #expect(!EdgeTuckGeometry.covers(target, CGPoint(x: center.x, y: Self.area.maxY - 16.5)))
    }

    /// Windows keep 12 pt apart, so neither their handles nor the areas in which those answer ever meet: the smallest
    /// orbs and a board around a corner, each docked closer to its edge or farther from it.
    @Test func handlesOfWindowsThatKeepApartNeverOverlap() {
        let area = Self.area
        let small = CGFloat(OrbSizes.range.lowerBound) / 2
        let board = CGFloat(BoardSize.small.side) / 2
        func target(_ edge: OrbDockedEdge, _ center: CGPoint) -> CGRect {
            EdgeTuckGeometry.target(at: edge, center: center, visible: area)
        }
        for inset in [CGFloat(0), 12, 24] {
            let corner = CGPoint(x: area.maxX - inset - small, y: area.maxY - inset - small)
            for otherInset in [CGFloat(0), 12, 24] {
                // As close below it as the 12 pt gap allows: nearer along the edge when one is docked farther in.
                let across = inset - otherInset
                let along = ((2 * small + 12) * (2 * small + 12) - across * across).squareRoot()
                let below = CGPoint(x: area.maxX - otherInset - small, y: corner.y - along)
                let beside = CGPoint(x: min(corner.x, below.x) - small - 12 - board, y: area.maxY - otherInset - board)
                let orbs = [corner, below].map { FloatingShape(OrbDisc(center: $0, radius: small)) }
                let square = FloatingShape.board(center: beside, side: 2 * board, corner: 20)
                #expect(FloatingPlacement.isFree(orbs[1], others: [orbs[0]]) && FloatingPlacement.isFree(square, others: orbs))
                let others = [target(.right, below), target(.top, beside)]
                #expect(!others[0].intersects(others[1]))
                // The orb in the corner may go either way.
                for mine in [target(.right, corner), target(.top, corner)] {
                    #expect(others.allSatisfy { !$0.intersects(mine) }, "\(inset) pt and \(otherInset) pt from the edge")
                }
            }
        }
    }

    // MARK: Motion

    @Test func theWindowShrinksIntoTheHandleAndFadesInTheLastThird() {
        let body = CGRect(x: 100, y: 300, width: 148, height: 148)
        let handle = CGRect(x: 90, y: 346, width: 10, height: 56)
        func frame(_ progress: CGFloat) -> EdgeTuckFrame {
            EdgeTuckFrame(progress: progress, body: body, handle: handle, crossfade: false)
        }
        #expect(frame(0) == EdgeTuckFrame(progress: 0, body: body, handle: handle, crossfade: true))
        #expect(frame(0).rect == body && frame(0).windowAlpha == 1 && frame(0).handleAlpha == 0)
        #expect(frame(1).rect == handle && frame(1).windowAlpha == 0 && frame(1).handleAlpha == 1)
        // The fold's progress is the square of the time: two thirds of the time are four ninths of the way.
        #expect(frame(4.0 / 9).windowAlpha == 1)
        #expect(abs(frame(13.0 / 18).windowAlpha - 0.5) < 0.001)
        var last = body.minX
        for step in 1...20 {
            let rect = frame(CGFloat(step) / 20).rect
            #expect(rect.minX >= handle.minX && rect.minX <= last, "never past the edge")
            last = rect.minX
        }
        // The spring that brings it out swings past its place, away from the edge, at full opacity.
        #expect(frame(-0.02).rect.minX > body.minX && frame(-0.02).windowAlpha == 1 && frame(-0.02).handleAlpha == 0)
    }

    @Test func reduceMotionOnlyCrossfades() {
        let body = CGRect(x: 100, y: 300, width: 148, height: 148)
        let frame = EdgeTuckFrame(progress: 0.25, body: body, handle: CGRect(x: 90, y: 346, width: 10, height: 56), crossfade: true)
        #expect(frame.rect == body && frame.windowAlpha == 0.75 && frame.handleAlpha == 0.25)
    }

    // MARK: The chosen edge in the document

    @Test func onlyAChosenEdgeSurvivesARestartAndANewSize() throws {
        let display = OrbDisplayInfo(key: "external", visible: Self.area)
        let id = UUID().uuidString
        var document = OrbsDocument.fresh(id: id)
        for style in OrbStyleKind.allCases {
            let orb = OrbConfig(id: id, style: style, size: 196)
            var record = OrbPositionRecord.defaultCorner
            for edge: OrbDockedEdge? in [nil, .top] {
                record.tuckEdge = edge
                document.setEntry(OrbLayoutEntry(display: display.key, record: record), orb: id, arrangement: display.key)
                let restored = try #require(OrbsDocument(data: document.data()))
                let result = try #require(OrbLaunchPlacement.placement(of: orb, document: restored, arrangement: "new",
                                                                       displays: [display], main: display.key, primary: display))
                #expect(result.edge == edge)
                let expected = Self.area.maxY - 24 - CGFloat(orb.footprintDiameter) / 2
                #expect(abs(result.center.y - expected) < 0.001)
            }
        }
    }

    @Test func anUnknownEdgeReadsAsNone() throws {
        let json = #"{"xAnchor":"low","x":12,"yAnchor":"fraction","y":0.5,"tuckEdge":"middle"}"#
        let record = try JSONDecoder().decode(OrbPositionRecord.self, from: Data(json.utf8))
        #expect(record == OrbPositionRecord(x: .low(12), y: .fraction(0.5)) && record.tuckEdge == nil)
    }
}
