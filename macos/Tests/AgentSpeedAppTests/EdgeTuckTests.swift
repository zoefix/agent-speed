import AgentSpeedOrbModel
import AppKit
import Testing
@testable import AgentSpeed

@MainActor
@Suite(.serialized)
struct EdgeTuckTests {
    private let area = CGRect(x: -1400, y: -780, width: 1360, height: 710)

    @Test func thresholdAndHandleRespectUsableEdges() {
        let half: CGFloat = 74
        for edge in OrbDockedEdge.allCases {
            let tab = EdgeTuck.frame(edge: edge, center: CGPoint(x: area.midX, y: area.midY), visible: area)
            #expect(area.contains(tab))
            #expect(tab.size == (edge.isVertical ? CGSize(width: 16, height: 44) : CGSize(width: 44, height: 16)))
            var raw = CGPoint(x: area.midX, y: area.midY)
            for distance in [24.01, 24, 1, -10] {
                switch edge {
                case .left: raw.x = area.minX + half + distance
                case .right: raw.x = area.maxX - half - distance
                case .top: raw.y = area.maxY - half - distance
                case .bottom: raw.y = area.minY + half + distance
                }
                let target = OrbSnap.snapped(raw, radius: half, in: area)
                #expect(EdgeTuck.edge(raw: raw, target: target, half: half, visible: area) == (distance <= 24 ? edge : nil))
            }
        }
    }

    @Test func closestCornerEdgeWinsUnlessDisplaced() {
        let raw = CGPoint(x: area.minX + 84, y: area.maxY - 75)
        let target = OrbSnap.snapped(raw, radius: 74, in: area)
        #expect(EdgeTuck.edge(raw: raw, target: target, half: 74, visible: area) == .top)
        #expect(EdgeTuck.edge(raw: raw, target: CGPoint(x: area.midX, y: area.midY), half: 74, visible: area) == nil)
        let screens = [OrbSnapScreen(frame: CGRect(x: 0, y: 0, width: 1200, height: 900), visibleFrame: .zero),
                       OrbSnapScreen(frame: area.insetBy(dx: -20, dy: -30), visibleFrame: area)]
        #expect(OrbSnap.screenIndex(for: target, in: screens) == 1)
    }

    @Test func onlyExplicitDockingSurvivesRestartAndResize() throws {
        let display = OrbDisplayInfo(key: "external", visible: area)
        let id = UUID().uuidString
        var document = OrbsDocument.fresh(id: id)
        for style in OrbStyleKind.allCases {
            let orb = OrbConfig(id: id, style: style, size: 196)
            var record = OrbPositionRecord.defaultCorner
            for edge: OrbDockedEdge? in [nil, .top] {
                record.tuckEdge = edge
                document.setEntry(OrbLayoutEntry(display: display.key, record: record), orb: id, arrangement: display.key)
                let data = try JSONEncoder().encode(document)
                let restored = try JSONDecoder().decode(OrbsDocument.self, from: data)
                let result = try #require(OrbLaunchPlacement.placement(of: orb, document: restored, arrangement: "new",
                                                                      displays: [display], main: display.key, primary: display))
                #expect(result.edge == edge)
                let expected = area.maxY - 24 - CGFloat(orb.footprintDiameter) / 2
                #expect(abs(result.center.y - expected) < 0.001)
            }
        }
    }
}
