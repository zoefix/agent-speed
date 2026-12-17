import AgentSpeedCore
import AppKit
import SwiftUI

/// `AGENT_SPEED_PREVIEWS=qianwen`: Qianwen Go (METRICS 4.23, QUOTAS 9.11) — the score card with an estimated thinking
/// row beside a counted one, its Settings group (source, quota switch with its status lines, locations) in each state,
/// and the dashboard's row with the points on its first quota line; light and dark. The menu bar's `≈` is in the
/// `intelbar` group. No cache, process or network is read.
@MainActor
enum QianwenGoPreviews {
    static func render(model: AppModel, into directory: URL) {
        let now = QuotaController.nowMs()
        let settings = model.settings
        let savedLanguage = settings.language
        defer {
            settings.language = savedLanguage
            model.l10n.apply(savedLanguage)
        }
        settings.setEnabled(.qianwenGo, true)
        settings.quotaQianwenGo = true
        for language in [LanguagePreference.zhHant, .en] {
            settings.language = language
            model.l10n.apply(language)
            for dark in [false, true] {
                let suffix = "\(language.rawValue)-\(dark ? "dark" : "light")"
                writeCards(model, dark: dark, to: directory.appendingPathComponent("qianwen-perfcard-\(suffix).png"))
            }
        }
        settings.language = .zhHant
        model.l10n.apply(.zhHant)

        QuotaPreviews.publish(model, now: now)
        let states: [(String, QuotaSnapshot?)] = [("points", snapshot(now)), ("nopoints", snapshot(now, points: nil)),
                                                  ("waiting", nil)]
        for (name, snapshot) in states {
            model.quota.preview(desktop: nil, cli: nil, qianwen: snapshot, apps: QuotaApps(qianwenApp: true), nowMs: now)
            for dark in name == "points" ? [false, true] : [false] {
                write(settingsGroup(model), dark: dark, to: directory, "qianwen-settings-\(name)-\(dark ? "dark" : "light")")
            }
        }
        settings.setEnabled(.qianwenGo, false)
        write(settingsGroup(model), dark: false, to: directory, "qianwen-settings-source-off-light")
        settings.setEnabled(.qianwenGo, true)

        model.quota.preview(desktop: QuotaPreviews.desktop(now), cli: nil, qianwen: snapshot(now), nowMs: now)
        for dark in [false, true] {
            write(SourcesSection(model: model).padding(DashboardLayout.padding).frame(width: DashboardController.width)
                .appEnvironment(model), dark: dark, to: directory, "qianwen-dashboard-sources-\(dark ? "dark" : "light")")
        }
    }

    static func snapshot(_ now: Int64, points: Int64? = 12_345) -> QuotaSnapshot {
        QuotaSnapshot(source: .qianwenGo, observedMs: now - 4 * 60_000, windows: [
            QuotaWindow(kind: .fiveHour, usedPercent: 18, resetsAtMs: now + (3 * 60 + 20) * 60_000),
            QuotaWindow(kind: .sevenDay, usedPercent: 34, resetsAtMs: now + (4 * 24 + 6) * 3_600_000),
        ], availablePoints: points)
    }

    /// The same Qianwen Go agent twice: the provider's reasoning count, then the estimate by text length.
    private static func cards(_ l10n: Localizer) -> [(name: String, model: PerfCardModel)] {
        let spec = PerfPreviewData.Spec(id: "atlas", source: .qianwenGo, project: "atlas", model: "qwen3.6-plus",
                                        phase: .generating, live: 36, n: 12, tools: 9, baseline: 1040,
                                        measures: [.T: 36, .L: 820, .R: 4.8, .N: 2.6, .U: 2100, .S: 0.89, .H: 0.72],
                                        effort: "high")
        let counted = PerfPreviewData.agent(spec, now: Date())
        var estimated = counted
        if var perf = estimated.perf, let index = perf.components.firstIndex(where: { $0.id == .R }) {
            perf.components[index].estimated = true
            estimated.perf = perf
        }
        estimated.intelligence.estimatedThinking = true
        let facts = [l10n("effort.tooltip", "high")]
        return [("counted", PerfCardModel(agent: counted, facts: facts)), ("estimated", PerfCardModel(agent: estimated, facts: facts))]
    }

    private static func writeCards(_ model: AppModel, dark: Bool, to url: URL) {
        let view = HStack(alignment: .top, spacing: 24) {
            ForEach(cards(model.l10n), id: \.name) { item in
                VStack(alignment: .leading, spacing: 8) {
                    Text(item.name.uppercased())
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundStyle(.secondary)
                    PerfCardView(model: item.model, l10n: model.l10n)
                        .modifier(PerfCardSolidSurface())
                        .shadow(color: .black.opacity(dark ? 0.5 : 0.16), radius: 18, y: 10)
                }
            }
        }
        .padding(28)
        PreviewSnapshot.writeHosted(view, dark: dark, background: PerfCardPreviews.desk(dark: dark), to: url)
    }

    private static func settingsGroup(_ model: AppModel) -> some View {
        Form {
            Section {
                SourceToggleRow(kind: .qianwenGo, model: model)
                QuotaSwitches(folder: .qianwenGo, model: model)
                SourceLocationList(folder: .qianwenGo, model: model)
            }
        }
        .settingsForm()
        .frame(width: SettingsPaneView.width(for: .sources))
        .fixedSize(horizontal: false, vertical: true)
        .appEnvironment(model)
    }

    private static func write(_ view: some View, dark: Bool, to directory: URL, _ name: String) {
        PreviewSnapshot.writeHosted(view, dark: dark, to: directory.appendingPathComponent("\(name).png"))
    }
}
