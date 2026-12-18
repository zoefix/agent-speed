import AppKit
import Foundation
import Testing
@testable import AgentSpeed

/// Every surface offers sharing near the top of its menu, with the share symbol and one entry per card kind (SHARE 7).
@Suite("Share entries")
@MainActor
struct ShareEntryTests {
    private static func model() -> AppModel {
        _ = NSApplication.shared
        let suite = "ShareEntryTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite) ?? .standard
        defaults.removePersistentDomain(forName: suite)
        return AppModel(
            settings: AppSettings(defaults: defaults),
            updates: UpdateController(configuration: .current(environment: [:]), store: UpdateStore(defaults: defaults))
        )
    }

    private func expectShareItem(_ menu: NSMenu, within first: Int, model: AppModel, _ comment: Comment) {
        let title = model.l10n("share.menu")
        let index = menu.items.firstIndex { $0.title == title }
        #expect(index.map { $0 < first } == true, comment)
        guard let index else { return }
        let item = menu.items[index]
        #expect(item.image != nil, comment)
        let kinds = item.submenu?.items.filter { !$0.isSeparatorItem }.map(\.title)
        #expect(kinds == ShareKind.allCases.map { model.l10n(ShareMenu.titleKey($0)) }, comment)
    }

    @Test func quickOrbAndBoardMenusLeadWithShare() throws {
        let model = Self.model()
        expectShareItem(MenuFactory.quickMenu(model: model), within: 4, model: model, "quick menu")
        let orb = try #require(model.orbs.orbs.first?.id ?? model.orbs.add(copying: nil))
        expectShareItem(MenuFactory.orbContextMenu(model: model, orbId: orb), within: 3, model: model, "orb menu")
        let board = try #require(model.boards.add())
        expectShareItem(BoardMenus.contextMenu(model: model, boardId: board), within: 3, model: model, "board menu")
    }
}
