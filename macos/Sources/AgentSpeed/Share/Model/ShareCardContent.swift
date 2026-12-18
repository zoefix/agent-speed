import AgentSpeedCore
import CoreGraphics
import Foundation

/// The character a card shows (SHARE 4), already composed.
struct ShareCharacterArt: Equatable {
    let id: String
    let image: CGImage
    let accent: RGBColor
    /// The caption under her; artist credits stay in Settings and the README, never on the card.
    let name: String

    static func == (lhs: ShareCharacterArt, rhs: ShareCharacterArt) -> Bool {
        lhs.id == rhs.id && lhs.image === rhs.image && lhs.name == rhs.name
    }
}

/// Everything a card prints, in words (SHARE 5). Built on the main actor, drawn by `ShareCardView`.
struct ShareCardContent: Equatable {
    struct Champion: Equatable {
        let eyebrow: String
        let name: String
        let tint: RGBColor
        let title: ShareTitle?
    }

    struct Row: Equatable, Identifiable {
        var id: String { name }
        let name: String
        let tint: RGBColor
        let value: String
        let detail: String?
        /// Share of the card's whole, 0…1, for the bar.
        let fraction: Double
    }

    struct Stat: Equatable, Identifiable {
        var id: String { label }
        let label: String
        let value: String
    }

    let kind: String
    let range: String
    let isEmpty: Bool
    let emptyText: String
    let heroEyebrow: String
    let hero: ShareNumbers.Compact
    let exact: String
    let cost: String?
    let champion: Champion?
    let rowsTitle: String
    /// The rows at four, three and two lines: the card keeps the most that fit beside a long title.
    let rowSets: [[Row]]
    var rows: [Row] { rowSets.first ?? [] }
    let stats: [Stat]
    let footer: String
    let address: String
    /// The glow when no character is shown: the champion's color.
    let tint: RGBColor
}

@MainActor
enum ShareCardText {
    static let address = "github.com/zoefix/agent-speed"

    static func content(_ report: ShareReport, title: ShareTitle?, l10n: Localizer, cost: CostDisplay, showsCost: Bool,
                        today: DayKey) -> ShareCardContent {
        let language = l10n.language
        let champion = report.champion
        let isAgentCard = report.source != nil
        let rowSets = [4, 3, 2].map { limit in
            isAgentCard ? modelRows(report, limit: limit, l10n: l10n, cost: cost, showsCost: showsCost)
                : agentRows(report, limit: limit, l10n: l10n, cost: cost, showsCost: showsCost)
        }
        let tint = champion?.tint ?? RGBColor(hex: 0x8B93FF)
        return ShareCardContent(
            kind: kindText(report, l10n: l10n),
            range: rangeText(report, l10n: l10n, today: today),
            isEmpty: report.isEmpty,
            emptyText: l10n("share.empty"),
            heroEyebrow: l10n("share.card.tokens"),
            hero: ShareNumbers.compact(report.tokens, language: language),
            exact: l10n("share.card.exact", ShareNumbers.grouped(report.tokens)),
            cost: showsCost && report.costMicroUsd > 0 ? l10n("share.card.cost", cost.amountText(microUsd: report.costMicroUsd)) : nil,
            champion: champion.map {
                ShareCardContent.Champion(eyebrow: l10n(isAgentCard ? "share.card.champion.agent" : "share.card.champion.\(report.period.kind.rawValue)"),
                         name: l10n($0.titleKey), tint: $0.tint, title: title)
            },
            rowsTitle: l10n(isAgentCard ? "share.card.models" : "share.card.agents"),
            rowSets: rowSets,
            stats: stats(report, l10n: l10n, today: today),
            footer: l10n("share.card.footer"),
            address: address,
            tint: tint
        )
    }

    static func kindText(_ report: ShareReport, l10n: Localizer) -> String {
        report.period.kind == .career ? l10n("share.card.career") : l10n(report.period.kind.titleKey)
    }

    /// The period as the card dates it: `2026/12/18（週五）`, `2026/12/14 – 12/20`, `2026年12月`, `2026`, or for a
    /// career `2025/06/01 起 · 第 563 天`.
    static func rangeText(_ report: ShareReport, l10n: Localizer, today: DayKey) -> String {
        let language = l10n.language
        let range = report.period.range
        switch report.period.kind {
        case .day:
            return HistoryDates.string(range.start, .date, language: language) + " "
                + HistoryDates.string(range.start, .weekday, language: language)
        case .week:
            let end = range.start.year == range.end.year
                ? HistoryDates.string(range.end, .monthDay, language: language)
                : HistoryDates.string(range.end, .date, language: language)
            return HistoryDates.string(range.start, .date, language: language) + " – " + end
        case .month:
            return HistoryDates.string(range.start, .yearMonth, language: language)
        case .year:
            return String(range.start.year)
        case .career:
            let first = report.firstDay ?? range.start
            return l10n("share.card.since", HistoryDates.string(first, .date, language: language),
                        ShareNumbers.grouped(today.ordinal - first.ordinal + 1))
        }
    }

    private static func agentRows(_ report: ShareReport, limit maxRows: Int, l10n: Localizer, cost: CostDisplay,
                                  showsCost: Bool) -> [ShareCardContent.Row] {
        let top = report.tokens
        var rows = report.agents.prefix(report.agents.count > maxRows ? maxRows - 1 : maxRows).map { agent in
            row(name: l10n(agent.source.titleKey), tint: agent.source.tint, tokens: agent.tokens, top: top,
                costMicroUsd: showsCost ? agent.costMicroUsd : 0, l10n: l10n, cost: cost)
        }
        if report.agents.count > maxRows {
            let rest = report.agents.dropFirst(maxRows - 1)
            let tokens = rest.reduce(0) { $0 + $1.tokens }
            let spent = rest.reduce(Int64(0)) { $0 + $1.costMicroUsd }
            rows.append(row(name: l10n("share.card.others", rest.count), tint: RGBColor(hex: 0x8A8F9E), tokens: tokens, top: top,
                            costMicroUsd: showsCost ? spent : 0, l10n: l10n, cost: cost))
        }
        return rows
    }

    private static func modelRows(_ report: ShareReport, limit maxRows: Int, l10n: Localizer, cost: CostDisplay,
                                  showsCost: Bool) -> [ShareCardContent.Row] {
        let models = report.models.sorted { ($0.output, $0.costMicroUsd) > ($1.output, $1.costMicroUsd) }
        let top = models.reduce(0) { $0 + $1.output }
        let tint = report.source?.tint ?? RGBColor(hex: 0x8A8F9E)
        var rows = models.prefix(models.count > maxRows ? maxRows - 1 : maxRows).enumerated().map { index, model in
            row(name: model.name.isEmpty ? l10n("share.card.unknownModel") : model.name,
                tint: tint.withAlpha(1 - Double(index) * 0.18), tokens: model.output, top: top,
                costMicroUsd: showsCost ? model.costMicroUsd : 0, l10n: l10n, cost: cost)
        }
        if models.count > maxRows {
            let rest = models.dropFirst(maxRows - 1)
            rows.append(row(name: l10n("share.card.others", rest.count), tint: RGBColor(hex: 0x8A8F9E),
                            tokens: rest.reduce(0) { $0 + $1.output }, top: top,
                            costMicroUsd: showsCost ? rest.reduce(Int64(0)) { $0 + $1.costMicroUsd } : 0, l10n: l10n, cost: cost))
        }
        return rows
    }

    private static func row(name: String, tint: RGBColor, tokens: Int, top: Int, costMicroUsd: Int64, l10n: Localizer,
                            cost: CostDisplay) -> ShareCardContent.Row {
        let compact = ShareNumbers.compact(tokens, language: l10n.language)
        return ShareCardContent.Row(
            name: name, tint: tint, value: compact.number + compact.unit,
            detail: costMicroUsd > 0 ? cost.amountText(microUsd: costMicroUsd) : nil,
            fraction: top > 0 ? min(1, max(0.015, Double(tokens) / Double(top))) : 0
        )
    }

    private static func stats(_ report: ShareReport, l10n: Localizer, today: DayKey) -> [ShareCardContent.Stat] {
        var stats: [ShareCardContent.Stat] = []
        let requests = ShareCardContent.Stat(label: l10n("share.stat.requests"), value: ShareNumbers.grouped(report.requests))
        let speed = report.averageSpeed.map {
            ShareCardContent.Stat(label: l10n("share.stat.speed"), value: "\(Int($0.rounded())) " + l10n("unit.tokS"))
        }
        switch report.period.kind {
        case .day:
            let output = ShareNumbers.compact(report.output, language: l10n.language)
            stats = [requests, ShareCardContent.Stat(label: l10n("share.stat.output"), value: output.number + output.unit)]
        case .week, .month, .year:
            let days = report.period.counted(today: today)?.count ?? 0
            stats = [requests, ShareCardContent.Stat(label: l10n("share.stat.activeDays"), value: "\(report.activeDays)/\(days)")]
        case .career:
            stats = [ShareCardContent.Stat(label: l10n("share.stat.activeDays"), value: ShareNumbers.grouped(report.activeDays)),
                     requests]
        }
        if let speed { stats.append(speed) }
        return stats
    }
}

extension RGBColor {
    func withAlpha(_ alpha: Double) -> RGBColor {
        RGBColor(red: red, green: green, blue: blue, alpha: max(0.25, min(1, alpha)))
    }
}
