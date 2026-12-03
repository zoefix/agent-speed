import AgentSpeedCore
import SwiftUI

/// One column of the System Usage section (DESIGN 15, Dashboard 2): the label and the percent on one baseline, 6 pt,
/// the chart, 6 pt, the caption. While the pointer is over the chart, the hovered second's time and percent take the
/// label line's place, over the crosshair. One accessibility element with the chart as its child image.
struct SystemUsageColumn: View {
    let label: String
    let percent: Int?
    let series: [SystemUsageChart.Point]
    let caption: String
    var captionHelp: String?
    let spoken: String
    let chartLabel: String

    static let spacing: CGFloat = 6
    static let labelFont = Font.system(size: 11, weight: .medium)
    static let percentFont = Font.system(size: 15, weight: .semibold).monospacedDigit()

    @State private var pointer: CGFloat?
    @Environment(\.previewChartPointer) private var previewPointer
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        let hovering = pointer != nil || previewPointer != nil
        VStack(alignment: .leading, spacing: Self.spacing) {
            HStack(alignment: .firstTextBaseline, spacing: Spacing.xxs) {
                Text(label)
                    .font(Self.labelFont)
                    .foregroundStyle(.dashboardSecondary)
                    .lineLimit(1)
                Spacer(minLength: 0)
                Text(verbatim: SystemUsageFormat.percent(percent))
                    .font(Self.percentFont)
                    .foregroundStyle(percentStyle(percent))
                    .lineLimit(1)
                    .fixedSize()
            }
            .opacity(hovering ? 0 : 1)
            .overlay(alignment: .leading) {
                GeometryReader { proxy in
                    ZStack(alignment: .topLeading) {
                        Color.clear
                        readout(width: proxy.size.width, height: proxy.size.height)
                    }
                }
            }
            .animation(.easeOut(duration: 0.15), value: hovering)
            .accessibilityHidden(true)
            SystemUsageChart(points: series, pointer: $pointer, accessibilityLabel: chartLabel)
            Text(caption)
                .font(DashboardFont.detail)
                .foregroundStyle(.dashboardSecondary)
                .lineLimit(1)
                .truncationMode(.middle)
                .frame(maxWidth: .infinity, alignment: .leading)
                .help(captionHelp ?? "")
                .accessibilityHidden(true)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(spoken)
    }

    /// The hovered second as on the Network chart, centred over the crosshair and kept inside the column.
    @ViewBuilder
    private func readout(width: CGFloat, height: CGFloat) -> some View {
        if let x = pointer ?? previewPointer.map({ $0 * width }),
           let point = SystemUsageChart.point(at: x, width: width, points: series),
           let px = SystemUsageChart.crosshairX(at: x, width: width, points: series) {
            HStack(spacing: 6) {
                Text(verbatim: SystemUsageChart.time(point.time))
                    .foregroundStyle(.dashboardSecondary)
                Text(verbatim: SystemUsageFormat.percent(point.value))
                    .fontWeight(.semibold)
                    .foregroundStyle(percentStyle(point.value))
            }
            .font(.system(size: 10, weight: .medium).monospacedDigit())
            .lineLimit(1)
            .padding(.horizontal, 6)
            .padding(.vertical, 2)
            .background(.regularMaterial, in: Capsule())
            .fixedSize()
            .alignmentGuide(.leading) { readout in
                -(px - readout.width / 2).clamped(to: 0...max(0, width - readout.width))
            }
            .alignmentGuide(.top) { readout in (readout.height - height) / 2 }
            .transition(.opacity)
        }
    }

    /// The label color, from 90 % the bar's red (DESIGN 15), the tertiary `–` while unknown.
    private func percentStyle(_ percent: Int?) -> AnyShapeStyle {
        guard let percent else { return AnyShapeStyle(.tertiary) }
        guard percent >= StatusItemSystem.criticalPercent else { return AnyShapeStyle(.primary) }
        return AnyShapeStyle(StatusItemPalette(isDark: colorScheme == .dark, increasedContrast: contrast == .increased).critical.color)
    }
}
