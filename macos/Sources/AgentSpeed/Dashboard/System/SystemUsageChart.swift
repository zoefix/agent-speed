import AgentSpeedCore
import SwiftUI

/// The last 60 s of one system value (DESIGN 15, Dashboard 2), drawn as the Network sparkline: an area in the label
/// color at 16 % under a 1 pt line at 55 %, above a hairline at 0, on a fixed 0–100 % scale, so a busy minute looks
/// busy and the two columns compare at a glance. Samples sit at their times with the newest at the right edge, so a
/// chart that has just started fills in from the right; its oldest 8 pt always fade in from transparent; an unknown sample
/// breaks the line. Hover or drag moves the crosshair's line here; the column shows its time and percent.
struct SystemUsageChart: View {
    struct Point: Equatable {
        var time: Date
        /// nil: unknown, a break in the line.
        var value: Int?
    }

    let points: [Point]
    /// The pointer's x over the chart while it hovers or drags.
    @Binding var pointer: CGFloat?
    let accessibilityLabel: String

    @Environment(\.previewChartPointer) private var previewPointer

    static let height: CGFloat = 28

    var body: some View {
        SystemUsagePlot(points: points)
            .frame(height: Self.height)
            .overlay(alignment: .topLeading) {
                GeometryReader { proxy in
                    let width = proxy.size.width
                    if let x = pointer ?? previewPointer.map({ $0 * width }), let px = Self.crosshairX(at: x, width: width, points: points) {
                        Rectangle()
                            .fill(Color.primary.opacity(0.35))
                            .frame(width: 1, height: Self.height)
                            .offset(x: min(max(0, px - 0.5), width - 1))
                    }
                }
                .allowsHitTesting(false)
            }
            .contentShape(Rectangle())
            .onContinuousHover { phase in
                switch phase {
                case .active(let location): pointer = location.x
                case .ended: pointer = nil
                }
            }
            .gesture(DragGesture(minimumDistance: 0).onChanged { pointer = $0.location.x })
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(accessibilityLabel)
            .accessibilityAddTraits(.isImage)
    }

    /// The sample nearest the pointer's time.
    static func point(at x: CGFloat, width: CGFloat, points: [Point]) -> Point? {
        guard let end = points.last?.time, width > 0 else { return nil }
        let time = end.addingTimeInterval(-TrafficSparkline.window * Double(1 - x / width))
        return points.min { abs($0.time.timeIntervalSince(time)) < abs($1.time.timeIntervalSince(time)) }
    }

    /// Where the crosshair stands: on the sample nearest the pointer.
    static func crosshairX(at x: CGFloat, width: CGFloat, points: [Point]) -> CGFloat? {
        guard let end = points.last?.time, let point = point(at: x, width: width, points: points) else { return nil }
        return TrafficSparkline.x(of: point.time, width: width, end: end)
    }

    /// `HH:mm:ss` in every language.
    static func time(_ date: Date) -> String {
        let parts = Calendar.current.dateComponents([.hour, .minute, .second], from: date)
        return String(format: "%02d:%02d:%02d", parts.hour ?? 0, parts.minute ?? 0, parts.second ?? 0)
    }
}

/// The areas and lines of the known runs, the hairline at 0.
private struct SystemUsagePlot: View {
    let points: [SystemUsageChart.Point]

    @Environment(\.displayScale) private var displayScale
    @Environment(\.colorSchemeContrast) private var contrast

    /// The soft leading edge over the oldest samples.
    static let fade: CGFloat = 8

    var body: some View {
        let increased = contrast == .increased
        Canvas { context, size in
            let hairline = 1 / max(displayScale, 1)
            // 0 on the hairline, 100 with the whole 1 pt line inside the chart.
            let zero = size.height - 0.5
            let top: CGFloat = 0.5
            var rule = Path()
            rule.move(to: CGPoint(x: 0, y: size.height - hairline / 2))
            rule.addLine(to: CGPoint(x: size.width, y: size.height - hairline / 2))
            context.stroke(rule, with: .color(.primary.opacity(increased ? 0.25 : 0.08)), lineWidth: hairline)
            guard let end = points.last?.time else { return }
            func point(_ sample: SystemUsageChart.Point, _ value: Int) -> CGPoint {
                let fraction = CGFloat(min(100, max(0, value))) / 100
                return CGPoint(x: TrafficSparkline.x(of: sample.time, width: size.width, end: end),
                               y: zero - fraction * (zero - top))
            }
            context.drawLayer { layer in
                for run in Self.runs(points) {
                    let shape = run.map { point($0.0, $0.1) }
                    var line = Path()
                    line.move(to: shape[0])
                    // A lone sample is a dot; a run is an area under its line.
                    for p in shape.dropFirst() { line.addLine(to: p) }
                    if shape.count == 1 {
                        line.addLine(to: shape[0])
                    } else {
                        var fill = line
                        fill.addLine(to: CGPoint(x: shape[shape.count - 1].x, y: zero))
                        fill.addLine(to: CGPoint(x: shape[0].x, y: zero))
                        fill.closeSubpath()
                        layer.fill(fill, with: .color(.primary.opacity(0.16)))
                    }
                    layer.stroke(line, with: .color(.primary.opacity(increased ? 0.75 : 0.55)),
                                 style: StrokeStyle(lineWidth: 1, lineCap: .round, lineJoin: .round))
                }
                // Fill and line fade in together over the oldest known samples, always, so the edge stays steady as
                // the oldest second drops off; a span shorter than the fade fades over its own length, so the newest
                // sample always shows.
                guard let first = points.first(where: { $0.value != nil })?.time else { return }
                let start = TrafficSparkline.x(of: first, width: size.width, end: end)
                let fade = min(Self.fade, size.width - start)
                guard fade >= 1 else { return }
                layer.blendMode = .destinationIn
                layer.fill(Path(CGRect(origin: .zero, size: size)),
                           with: .linearGradient(Gradient(colors: [.black.opacity(0), .black]),
                                                 startPoint: CGPoint(x: start, y: 0),
                                                 endPoint: CGPoint(x: start + fade, y: 0)))
            }
        }
        .accessibilityHidden(true)
    }

    /// The runs of consecutive known samples.
    static func runs(_ points: [SystemUsageChart.Point]) -> [[(SystemUsageChart.Point, Int)]] {
        var runs: [[(SystemUsageChart.Point, Int)]] = []
        var current: [(SystemUsageChart.Point, Int)] = []
        for point in points {
            if let value = point.value {
                current.append((point, value))
            } else if !current.isEmpty {
                runs.append(current)
                current = []
            }
        }
        if !current.isEmpty { runs.append(current) }
        return runs
    }
}

extension EnvironmentValues {
    /// Previews: a pointer over the system usage charts at this fraction of their width.
    @Entry var previewChartPointer: CGFloat?
}
