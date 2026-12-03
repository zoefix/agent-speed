import AgentSpeedCore
import Foundation

/// Deterministic system usage for `--render-previews` (METRICS 12, DESIGN 15).
enum SystemUsagePreviewData {
    static let total: UInt64 = 32 << 30
    static let processors = 16

    static func memory(_ percent: Int) -> MemoryUsage {
        let used = total / 100 * UInt64(percent)
        return MemoryUsage(usedBytes: used, totalBytes: total, percent: percent)
    }

    /// A busy minute: idle with small spikes, a build that holds the CPU near 80 % for about 20 s, and memory creeping up
    /// while the build links; `failing` adds one failed read, a break in both lines.
    static func busyMinute(now: Date = Date(), failing: Bool = false) -> SystemUsageSnapshot {
        let end = floor(now.timeIntervalSince1970)
        let history: [SystemUsageSample] = (0...60).map { index in
            let t = Double(index)
            let build = 66 * Easing.smoothstep(18, 23, t) * (1 - Easing.smoothstep(40, 45, t))
            let wobble = 4 * sin(t / 1.7) + 3 * sin(t / 4.3 + 1) + (index % 9 == 4 ? 14 : 0)
            let cpu = Int((11 + build + wobble).rounded()).clamped(to: 0...100)
            let memory = Int((51 + 6 * Easing.smoothstep(22, 42, t) - 2 * Easing.smoothstep(46, 58, t) + sin(t / 3) * 0.6).rounded())
            let failed = failing && index == 51
            return SystemUsageSample(time: Date(timeIntervalSince1970: end - Double(60 - index)),
                                     cpu: index == 0 || failed ? nil : cpu, memory: failed ? nil : memory)
        }
        let last = history[history.count - 1]
        return SystemUsageSnapshot(cpu: last.cpu, memory: last.memory.map(memory), logicalProcessors: processors,
                                   history: history)
    }

    /// The first 12 s after the dashboard opened: memory from the first read, CPU from the second.
    static func justStarted(now: Date = Date()) -> SystemUsageSnapshot {
        let end = floor(now.timeIntervalSince1970)
        let history: [SystemUsageSample] = (0..<12).map { index in
            let t = Double(index)
            return SystemUsageSample(time: Date(timeIntervalSince1970: end - Double(11 - index)),
                                     cpu: index == 0 ? nil : Int((14 + 6 * sin(t / 1.3)).rounded()),
                                     memory: 52 + (index > 7 ? 1 : 0))
        }
        let last = history[history.count - 1]
        return SystemUsageSnapshot(cpu: last.cpu, memory: last.memory.map(memory), logicalProcessors: processors,
                                   history: history)
    }

    /// A saturated computer: both values above 90 %, red.
    static func saturated(now: Date = Date()) -> SystemUsageSnapshot {
        let end = floor(now.timeIntervalSince1970)
        let history: [SystemUsageSample] = (0...60).map { index in
            let t = Double(index)
            let cpu = Int((62 + 34 * Easing.smoothstep(8, 20, t) + 3 * sin(t / 2.1)).rounded()).clamped(to: 0...100)
            return SystemUsageSample(time: Date(timeIntervalSince1970: end - Double(60 - index)), cpu: index == 0 ? nil : cpu,
                                     memory: Int((88 + 5 * Easing.smoothstep(10, 50, t)).rounded()))
        }
        let last = history[history.count - 1]
        return SystemUsageSnapshot(cpu: last.cpu, memory: last.memory.map(memory), logicalProcessors: processors,
                                   history: history)
    }

    /// Only the latest values, as the bar block reads them.
    static func values(cpu: Int?, memory: Int?) -> SystemUsageSnapshot {
        let now = Date()
        return SystemUsageSnapshot(cpu: cpu, memory: memory.map(self.memory), logicalProcessors: processors,
                                   history: [SystemUsageSample(time: now, cpu: cpu, memory: memory)])
    }
}
