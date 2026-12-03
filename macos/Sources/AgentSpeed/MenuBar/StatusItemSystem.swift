import AgentSpeedCore
import AppKit

/// The menu bar system usage block (DESIGN 15, Menu bar and taskbar): right after the network block, `CPU 14%` over
/// `記憶體 52%` in the other blocks' 9 pt tabular text. Labels sit left-aligned in a cell as wide as the language's wider
/// label, percents right-aligned in a cell as wide as `100%`, so the width depends on the language alone and needs no
/// governor. A percent is in the label color at 85 %, from 90 % in the bar's red; an unknown value reads `–` in the
/// secondary color. Each second's read replaces the characters in their cells.
struct StatusItemSystem: Equatable {
    static let size: CGFloat = 9
    static let gap: CGFloat = 8
    static let pitch: CGFloat = 10
    static let labelGap: CGFloat = 3
    static let widestNumber = "100%"
    /// A percent this high reads red, so a saturated computer reads at a glance.
    static let criticalPercent = 90

    enum Ink: Equatable {
        /// The label color at 85 % (Increase Contrast: full).
        case number
        /// `–`: the secondary color.
        case unknown
        /// 90 % or more.
        case critical
    }

    struct Line: Equatable {
        var label: String
        var number: String
        var ink: Ink
    }

    var cpu: Line
    var memory: Line
    var labelCell: CGFloat
    var numberCell: CGFloat
    /// `a11y.bar.system`, an unknown value read as `system.unknown`.
    var spoken: String

    static var font: NSFont { .monospacedDigitSystemFont(ofSize: size, weight: .medium) }

    /// The switch is on and the display mode shows more than the glyph.
    @MainActor
    static func isShown(_ settings: AppSettings) -> Bool {
        settings.barSystemUsage && settings.barMode != .glyph
    }

    @MainActor
    init?(model: AppModel) {
        guard Self.isShown(model.settings) else { return nil }
        let snapshot = model.systemUsage.snapshot
        self.init(cpu: snapshot.cpu, memory: snapshot.memory?.percent, l10n: model.l10n)
    }

    @MainActor
    init(cpu: Int?, memory: Int?, l10n: Localizer) {
        let labels = (cpu: l10n("system.cpu"), memory: l10n("system.memory.glyph"))
        self.cpu = Self.line(labels.cpu, cpu)
        self.memory = Self.line(labels.memory, memory)
        labelCell = max(Self.width(labels.cpu), Self.width(labels.memory))
        numberCell = Self.width(Self.widestNumber)
        spoken = l10n("a11y.bar.system", SystemUsageText.spoken(cpu, l10n: l10n), SystemUsageText.spoken(memory, l10n: l10n))
    }

    private static func line(_ label: String, _ percent: Int?) -> Line {
        let ink: Ink = percent.map { $0 >= criticalPercent ? .critical : .number } ?? .unknown
        return Line(label: label, number: SystemUsageFormat.percent(percent), ink: ink)
    }

    private static func width(_ text: String) -> CGFloat {
        ceil((text as NSString).size(withAttributes: [.font: font]).width)
    }

    /// The block's width, gap included.
    var width: CGFloat { Self.gap + labelCell + Self.labelGap + numberCell }

    func color(_ ink: Ink, palette: StatusItemPalette) -> RGBColor {
        switch ink {
        case .number: palette.increasedContrast ? palette.primary : palette.primary.opacity(0.85)
        case .unknown: palette.secondary
        case .critical: palette.critical
        }
    }

    func draw(at x: CGFloat, height: CGFloat, palette: StatusItemPalette) {
        let font = Self.font
        let first = (height / 2 - Self.pitch / 2 + font.capHeight / 2).rounded()
        let left = x + Self.gap
        let numberRight = left + labelCell + Self.labelGap + numberCell
        for (line, baseline) in [(cpu, first), (memory, first + Self.pitch)] {
            func draw(_ text: String, at x: CGFloat, color: RGBColor) {
                NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: color.nsColor])
                    .draw(at: CGPoint(x: x, y: baseline - font.ascender))
            }
            draw(line.label, at: left, color: palette.secondary)
            let numberWidth = (line.number as NSString).size(withAttributes: [.font: font]).width
            draw(line.number, at: numberRight - numberWidth, color: color(line.ink, palette: palette))
        }
    }
}
