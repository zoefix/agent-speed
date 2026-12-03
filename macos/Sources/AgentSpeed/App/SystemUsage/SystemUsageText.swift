import AgentSpeedCore
import Foundation

/// The localized words of system usage (DESIGN 15, METRICS 12.4).
@MainActor
enum SystemUsageText {
    /// `14%`, or `system.unknown` for an unknown value: the words a screen reader says.
    static func spoken(_ percent: Int?, l10n: Localizer) -> String {
        percent.map { SystemUsageFormat.percent($0) } ?? l10n("system.unknown")
    }

    /// `16 個邏輯處理器`, or `–` before the first read.
    static func logical(_ count: Int?, l10n: Localizer) -> String {
        count.map { l10n("system.cpu.logical", $0) } ?? SystemUsageFormat.dash
    }

    /// `16.6 / 31.9 GB`, or `–` while unknown.
    static func amount(_ memory: MemoryUsage?, l10n: Localizer) -> String {
        guard let memory else { return SystemUsageFormat.dash }
        return l10n("system.memory.amount", SystemUsageFormat.gigabytes(memory.usedBytes),
                    SystemUsageFormat.gigabytes(memory.totalBytes))
    }

    /// The CPU column's element: `a11y.system.cpu` (`CPU 使用率 14%，16 個邏輯處理器`); unknown, the label and
    /// `system.unknown`.
    static func cpuColumn(_ snapshot: SystemUsageSnapshot, l10n: Localizer) -> String {
        guard let cpu = snapshot.cpu else { return l10n("system.cpu") + " " + l10n("system.unknown") }
        let percent = SystemUsageFormat.percent(cpu)
        guard let count = snapshot.logicalProcessors else { return l10n("system.cpu") + " " + percent }
        return l10n("a11y.system.cpu", percent, count)
    }

    /// The memory column's element: `a11y.system.memory` (`記憶體使用率 52%，已用 16.6 GB，共 31.9 GB`); unknown, the
    /// label and `system.unknown`.
    static func memoryColumn(_ memory: MemoryUsage?, l10n: Localizer) -> String {
        guard let memory else { return l10n("system.memory") + " " + l10n("system.unknown") }
        return l10n("a11y.system.memory", SystemUsageFormat.percent(memory.percent),
                    SystemUsageFormat.gigabytes(memory.usedBytes), SystemUsageFormat.gigabytes(memory.totalBytes))
    }

    /// The window's peak and average of the known values (the average rounded half-up); nil without one.
    nonisolated static func summary(_ values: [Int?]) -> (peak: Int, average: Int)? {
        let known = values.compactMap { $0 }
        guard let peak = known.max() else { return nil }
        let sum = known.reduce(0, +)
        return (peak, (sum * 2 + known.count) / (known.count * 2))
    }

    /// `system.a11y.cpuChart` / `system.a11y.memoryChart`: the last minute's peak and average.
    static func chart(_ key: String, values: [Int?], l10n: Localizer) -> String {
        let summary = summary(values)
        return l10n(key, spoken(summary?.peak, l10n: l10n), spoken(summary?.average, l10n: l10n))
    }
}
