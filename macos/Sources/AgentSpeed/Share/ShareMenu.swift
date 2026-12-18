import SwiftUI

/// The share entries every surface offers (SHARE 7): one item per card kind, with its symbol.
enum ShareMenu {
    static func titleKey(_ kind: ShareKind) -> String {
        kind == .career ? "share.card.career" : kind.titleKey
    }

    static func symbol(_ kind: ShareKind) -> String {
        switch kind {
        case .day: "sun.max"
        case .week: "calendar"
        case .month: "calendar.badge.clock"
        case .year: "sparkles"
        case .career: "trophy"
        }
    }
}

/// Right-click anywhere in the dashboard: the card kinds under a share section, one click to the card.
struct ShareContextMenu: View {
    let model: AppModel

    var body: some View {
        Section(model.l10n("share.menu")) {
            ForEach(ShareKind.allCases) { kind in
                Button {
                    model.commands?.showShare(kind: kind)
                } label: {
                    Label(model.l10n(ShareMenu.titleKey(kind)), systemImage: ShareMenu.symbol(kind))
                }
            }
        }
    }
}
