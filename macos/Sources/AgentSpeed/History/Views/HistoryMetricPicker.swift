import SwiftUI

/// The metric control over the daily chart and a single day's breakdown (DESIGN 4b, item 3): `每日輸出` | `每日總量` |
/// `費用` | `網路流量`. Its labels are never cut: what shares its line moves under it when there is no room.
struct HistoryMetricPicker: View {
    @Binding var metric: HistoryChartMetric
    var metrics = HistoryChartMetric.allCases
    let l10n: Localizer

    var body: some View {
        Picker(l10n(metric.nameKey), selection: $metric) {
            ForEach(metrics) { choice in
                Text(l10n(choice.titleKey))
                    .accessibilityLabel(l10n(choice.nameKey))
                    .help(hint(choice))
                    .tag(choice)
            }
        }
        .pickerStyle(.segmented)
        .labelsHidden()
        .controlSize(.small)
        .fixedSize()
        .help(hint(metric))
        .accessibilityLabel(l10n(metric.nameKey))
    }

    private func hint(_ metric: HistoryChartMetric) -> String {
        metric.hintKey.map { l10n($0) } ?? ""
    }
}
