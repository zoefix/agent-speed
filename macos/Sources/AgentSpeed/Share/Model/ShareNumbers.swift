import Foundation

/// Card numbers (SHARE 5): a big figure read at a glance in the reader's own units (萬/億 in Chinese and Japanese,
/// K/M/B in English), with three significant digits, and the exact count with grouping beside it.
enum ShareNumbers {
    struct Compact: Equatable {
        let number: String
        /// Empty below the first unit.
        let unit: String
    }

    static func compact(_ value: Int, language: AppLanguage) -> Compact {
        let value = max(value, 0)
        let steps: [(Double, String)] = switch language {
        case .zhHant: [(1e12, "兆"), (1e8, "億"), (1e4, "萬")]
        case .zhHans: [(1e12, "万亿"), (1e8, "亿"), (1e4, "万")]
        case .ja: [(1e12, "兆"), (1e8, "億"), (1e4, "万")]
        case .en: [(1e12, "T"), (1e9, "B"), (1e6, "M"), (1e3, "K")]
        }
        let raw = Double(value)
        for (index, (size, unit)) in steps.enumerated() {
            let scaled = raw / size
            let shown = significant(scaled)
            guard shown.value >= 1 else { continue }
            // 9,999.5 萬 rounds into the next unit up.
            if index > 0, shown.value >= steps[index - 1].0 / size {
                let up = significant(raw / steps[index - 1].0)
                return Compact(number: up.text, unit: steps[index - 1].1)
            }
            return Compact(number: shown.text, unit: unit)
        }
        return Compact(number: grouped(value), unit: "")
    }

    /// `1,284,503,221`
    static func grouped(_ value: Int) -> String {
        formatter.string(from: NSNumber(value: value)) ?? String(value)
    }

    /// Three significant digits, at least the integer part (`12.8`, `128`, `1,284`).
    private static func significant(_ value: Double) -> (value: Double, text: String) {
        let digits = value < 10 ? 2 : value < 100 ? 1 : 0
        let scale = pow(10, Double(digits))
        let rounded = (value * scale).rounded() / scale
        if digits == 0 { return (rounded, grouped(Int(rounded))) }
        // A value that rounds up to the next decade keeps three digits (9.996 → 10.0).
        if rounded >= 10, digits == 2 { return significant(rounded) }
        if rounded >= 100, digits == 1 { return significant(rounded) }
        return (rounded, String(format: "%.\(digits)f", locale: posix, rounded))
    }

    private static let posix = Locale(identifier: "en_US_POSIX")

    private static let formatter: NumberFormatter = {
        let formatter = NumberFormatter()
        formatter.locale = posix
        formatter.numberStyle = .decimal
        formatter.usesGroupingSeparator = true
        formatter.groupingSize = 3
        return formatter
    }()
}
