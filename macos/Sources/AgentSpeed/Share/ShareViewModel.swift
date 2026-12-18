import AgentSpeedCore
import AppKit
import Observation
import SwiftUI

/// State of the share window (SHARE 7): which card, its title draw and character, and the export actions.
@MainActor
@Observable
final class ShareViewModel {
    static let kindKey = "shareKind"
    static let showsCostKey = "shareShowsCost"

    /// What a card's title is remembered by while the window is open: rerolling changes only that card.
    struct CardKey: Hashable {
        let language: AppLanguage
        let kind: ShareKind
        let offset: Int
        let source: SourceKind?
    }

    enum CharacterState: Equatable {
        case none
        case ready(ShareCharacterArt)
        case downloading(name: String, progress: Double)
    }

    let store: HistoryStore
    let l10n: Localizer
    let cost: CostDisplay
    let characters: CharacterLibrary
    let accessibility: AccessibilityState
    private let storage: UserDefaults
    private let deck: ShareTitleDeck

    private(set) var kind: ShareKind
    private(set) var offset = 0
    /// The career card shown: nil for the overview, else one agent's.
    private(set) var careerSource: SourceKind?
    private(set) var showsCost: Bool
    private(set) var report: ShareReport
    private(set) var content: ShareCardContent
    private(set) var character = CharacterState.none
    /// Agents with usage, most tokens first: the career cards after the overview.
    private(set) var careerAgents: [SourceKind] = []
    private(set) var notice: String?

    @ObservationIgnored private var titles: [CardKey: ShareTitle] = [:]
    @ObservationIgnored private var failedDownloads: Set<String> = []
    @ObservationIgnored private var requestedDownloads: Set<String> = []
    @ObservationIgnored private var dataLoop: ObservationLoop?
    @ObservationIgnored private var noticeTask: Task<Void, Never>?
    var isOpen = true {
        didSet { if isOpen { rebuild() } }
    }

    init(store: HistoryStore, l10n: Localizer, cost: CostDisplay, characters: CharacterLibrary, accessibility: AccessibilityState,
         storage: UserDefaults) {
        self.store = store
        self.l10n = l10n
        self.cost = cost
        self.characters = characters
        self.accessibility = accessibility
        self.storage = storage
        deck = ShareTitleDeck(storage: storage)
        let kind = storage.string(forKey: Self.kindKey).flatMap(ShareKind.init(rawValue:)) ?? .week
        let showsCost = storage.object(forKey: Self.showsCostKey) as? Bool ?? true
        self.kind = kind
        self.showsCost = showsCost
        let today = Self.today
        let period = SharePeriods.period(kind, offset: 0, today: today, firstWeekday: HistoryDates.calendar.firstWeekday,
                                         firstDay: ShareReportBuilder.firstDay(store.days))
        let report = ShareReport(period: period, source: nil)
        self.report = report
        content = ShareCardText.content(report, title: nil, l10n: l10n, cost: cost, showsCost: showsCost, today: today)
        dataLoop = ObservationLoop { [weak self] in
            guard let self else { return }
            _ = self.store.days
            _ = self.l10n.language
            _ = self.cost.currency
            _ = self.cost.rate
            _ = self.cost.prices.table
            _ = self.characters.installed
            _ = self.characters.catalog
            _ = self.characters.downloads
            _ = self.characters.errors
            self.rebuild()
        }
    }

    private static var today: DayKey { DayKey(Date(), calendar: HistoryDates.calendar) }

    // MARK: Choices

    func select(kind: ShareKind) {
        guard kind != self.kind else { return }
        self.kind = kind
        offset = 0
        careerSource = nil
        storage.set(kind.rawValue, forKey: Self.kindKey)
        rebuild()
    }

    func step(_ delta: Int) {
        guard kind != .career else { return }
        let next = min(0, offset + delta)
        guard next != offset, delta > 0 || canGoEarlier else { return }
        offset = next
        rebuild()
    }

    var canGoEarlier: Bool { SharePeriods.hasEarlier(report.period, firstDay: ShareReportBuilder.firstDay(store.days)) }
    var canGoLater: Bool { kind != .career && offset < 0 }

    func select(careerSource: SourceKind?) {
        guard careerSource != self.careerSource else { return }
        self.careerSource = careerSource
        rebuild()
    }

    func setShowsCost(_ shows: Bool) {
        guard shows != showsCost else { return }
        showsCost = shows
        storage.set(shows, forKey: Self.showsCostKey)
        rebuild()
    }

    /// Draws a new title for the card shown.
    func reroll() {
        titles[cardKey] = deck.draw(l10n.language)
        rebuild()
    }

    /// `本週`, `上週`, or the dates of an older period.
    var periodLabel: String {
        if kind == .career { return ShareCardText.rangeText(report, l10n: l10n, today: Self.today) }
        if offset == 0 || offset == -1 { return l10n("share.period.\(kind.rawValue).\(-offset)") }
        return ShareCardText.rangeText(report, l10n: l10n, today: Self.today)
    }

    var isBusy: Bool {
        if case .downloading = character { return true }
        return false
    }

    var canExport: Bool { !report.isEmpty && !isBusy }

    // MARK: Building

    private var cardKey: CardKey {
        CardKey(language: l10n.language, kind: kind, offset: offset, source: kind == .career ? careerSource : nil)
    }

    private func rebuild() {
        guard isOpen else { return }
        let today = Self.today
        let usage = store.days
        let firstDay = ShareReportBuilder.firstDay(usage, source: kind == .career ? careerSource : nil)
        let period = SharePeriods.period(kind, offset: offset, today: today, firstWeekday: HistoryDates.calendar.firstWeekday,
                                         firstDay: firstDay)
        let prices = cost.prices.book.current
        if kind == .career {
            let overall = ShareReportBuilder.build(usage, period: period, today: today, prices: prices)
            careerAgents = overall.agents.map(\.source)
            if let source = careerSource, !careerAgents.contains(source) { careerSource = nil }
        }
        let report = ShareReportBuilder.build(usage, period: period, source: kind == .career ? careerSource : nil,
                                              today: today, prices: prices)
        let key = cardKey
        if titles[key] == nil, !report.isEmpty { titles[key] = deck.draw(l10n.language) }
        let content = ShareCardText.content(report, title: titles[key], l10n: l10n, cost: cost, showsCost: showsCost, today: today)
        if report != self.report { self.report = report }
        if content != self.content { self.content = content }
        let character = resolveCharacter(report)
        if character != self.character { self.character = character }
    }

    /// The character of the vendor that used the most (SHARE 4): installed, else downloaded now (checked against the
    /// catalog's size and SHA-256 like any pack), skipping packs the user set aside.
    private func resolveCharacter(_ report: ShareReport) -> CharacterState {
        guard !report.isEmpty else { return .none }
        var vendors = report.vendors.map(\.vendor)
        if let champion = report.champion, let fallback = CharacterVendors.fallback(for: champion), !vendors.contains(fallback) {
            vendors.append(fallback)
        }
        for vendor in vendors {
            if let pack = characters.installed.first(where: { $0.manifest.vendors.contains(vendor) }),
               let art = art(for: pack) {
                return .ready(art)
            }
            guard let entry = characters.catalog?.characters.first(where: { $0.vendors.contains(vendor) }),
                  !characters.setAside.contains(entry.id), !failedDownloads.contains(entry.id) else { continue }
            let name = Self.name(entry.name, language: l10n.language)
            if let download = characters.downloads[entry.id] {
                return .downloading(name: name, progress: download.progress)
            }
            if requestedDownloads.contains(entry.id) {
                // Asked for once and nothing is in flight, yet it is not installed: it failed; try the next vendor.
                failedDownloads.insert(entry.id)
                continue
            }
            guard characters.networkEnabled() else { continue }
            requestedDownloads.insert(entry.id)
            // Started after this pass: the pass runs inside observation tracking and must not change what it tracks.
            Task { @MainActor [characters] in characters.download(entry) }
            return .downloading(name: name, progress: 0)
        }
        return .none
    }

    private func art(for pack: InstalledCharacter) -> ShareCharacterArt? {
        guard let image = ShareCharacterStill.image(for: pack) else { return nil }
        let manifest = pack.manifest
        let accent = manifest.accentRGB.map { RGBColor(red: $0.r, green: $0.g, blue: $0.b) } ?? RGBColor(hex: 0x8B93FF)
        return ShareCharacterArt(id: pack.id, image: image, accent: accent, name: Self.name(manifest.name, language: l10n.language))
    }

    static func name(_ names: CharacterNames, language: AppLanguage) -> String {
        switch language {
        case .zhHant: names.zhHant
        case .zhHans: names.zhHans
        case .en: names.en
        case .ja: names.ja
        }
    }

    // MARK: Export

    var art: ShareCharacterArt? {
        if case .ready(let art) = character { return art }
        return nil
    }

    func renderImage() -> CGImage? {
        ShareExport.render(content: content, character: art)
    }

    func copy() {
        guard canExport, let image = renderImage() else { return }
        ShareExport.copy(image)
        show(notice: l10n("share.copied"))
    }

    func save(from window: NSWindow?) {
        guard canExport, let image = renderImage() else { return }
        ShareExport.save(image, suggestedName: fileName, from: window) { [weak self] saved in
            if saved, let self { self.show(notice: self.l10n("share.saved")) }
        }
    }

    func share(from view: NSView) {
        guard canExport, let image = renderImage() else { return }
        ShareExport.share(image, fileName: fileName, from: view)
    }

    var fileName: String {
        let range = report.period.range
        let stamp = kind == .career ? range.end.description : range.start.description
        let label = kind == .career && careerSource != nil ? l10n(careerSource!.titleKey) : ShareCardText.kindText(report, l10n: l10n)
        return ShareExport.safeFileName(l10n("share.file", label, stamp)) + ".png"
    }

    private func show(notice text: String) {
        notice = text
        noticeTask?.cancel()
        noticeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(2.6))
            guard !Task.isCancelled else { return }
            self?.notice = nil
        }
    }
}
