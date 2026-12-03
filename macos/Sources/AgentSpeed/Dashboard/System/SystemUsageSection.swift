import AgentSpeedCore
import SwiftUI

/// The dashboard's System Usage section (DESIGN 15, Dashboard): this computer's CPU and memory in two columns, each with
/// its percent, the last 60 s on a fixed 0–100 % chart and a caption. Always shown; the values are read only while the
/// dashboard is open or the bar block is shown (METRICS 12.1).
struct SystemUsageSection: View {
    let model: AppModel

    static let gutter = Spacing.m

    var body: some View {
        let l10n = model.l10n
        let snapshot = model.systemUsage.snapshot
        VStack(alignment: .leading, spacing: DashboardLayout.headerSpacing) {
            SectionTitle(text: l10n("system.title"), latin: model.dashboardLatinCaps)
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
                .help(l10n("system.hint"))
            HStack(alignment: .top, spacing: Self.gutter) {
                SystemUsageColumn(
                    label: l10n("system.cpu"),
                    percent: snapshot.cpu,
                    series: snapshot.history.map { SystemUsageChart.Point(time: $0.time, value: $0.cpu) },
                    caption: SystemUsageText.logical(snapshot.logicalProcessors, l10n: l10n),
                    spoken: SystemUsageText.cpuColumn(snapshot, l10n: l10n),
                    chartLabel: SystemUsageText.chart("system.a11y.cpuChart", values: snapshot.history.map(\.cpu), l10n: l10n)
                )
                SystemUsageColumn(
                    label: l10n("system.memory"),
                    percent: snapshot.memory?.percent,
                    series: snapshot.history.map { SystemUsageChart.Point(time: $0.time, value: $0.memory) },
                    caption: SystemUsageText.amount(snapshot.memory, l10n: l10n),
                    captionHelp: l10n("system.memory.amount.hint"),
                    spoken: SystemUsageText.memoryColumn(snapshot.memory, l10n: l10n),
                    chartLabel: SystemUsageText.chart("system.a11y.memoryChart", values: snapshot.history.map(\.memory),
                                                      l10n: l10n)
                )
            }
        }
    }
}
