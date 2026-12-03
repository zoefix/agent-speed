import Foundation

/// Cumulative `HOST_CPU_LOAD_INFO` ticks summed over all processors (METRICS 12.2). The kernel keeps them in 32 bits,
/// so they wrap.
public struct CPUTicks: Equatable, Sendable {
    public var user: UInt32
    public var system: UInt32
    public var idle: UInt32
    public var nice: UInt32

    public init(user: UInt32, system: UInt32, idle: UInt32, nice: UInt32) {
        self.user = user
        self.system = system
        self.idle = idle
        self.nice = nice
    }
}

/// Physical memory in use and in total, and its percent (METRICS 12.3).
public struct MemoryUsage: Equatable, Sendable {
    public var usedBytes: UInt64
    public var totalBytes: UInt64
    public var percent: Int

    public init(usedBytes: UInt64, totalBytes: UInt64, percent: Int) {
        self.usedBytes = usedBytes
        self.totalBytes = totalBytes
        self.percent = percent
    }
}

/// The page counts of `HOST_VM_INFO64` that make Activity Monitor's Memory Used, with the page size and `hw.memsize`.
public struct MachMemoryCounters: Equatable, Sendable {
    public var memsize: UInt64
    public var pageSize: UInt64
    public var internalPages: UInt64
    public var purgeablePages: UInt64
    public var wiredPages: UInt64
    public var compressorPages: UInt64

    public init(memsize: UInt64, pageSize: UInt64, internalPages: UInt64, purgeablePages: UInt64, wiredPages: UInt64,
                compressorPages: UInt64) {
        self.memsize = memsize
        self.pageSize = pageSize
        self.internalPages = internalPages
        self.purgeablePages = purgeablePages
        self.wiredPages = wiredPages
        self.compressorPages = compressorPages
    }

    /// App Memory + Wired Memory + Compressed; nil when it is not a reading (fewer internal than purgeable pages, a
    /// total of 0, or more in use than installed).
    public var usage: MemoryUsage? {
        let kept = Int64(clamping: internalPages) - Int64(clamping: purgeablePages)
        let pages = kept + Int64(clamping: wiredPages) + Int64(clamping: compressorPages)
        guard pages >= 0 else { return nil }
        let (used, overflow) = UInt64(pages).multipliedReportingOverflow(by: pageSize)
        guard !overflow else { return nil }
        return SystemUsageMath.memory(used: used, total: memsize)
    }
}

/// METRICS 12.2 and 12.3: the CPU and memory percents, in whole numbers rounded half-up.
public enum SystemUsageMath {
    /// `part ÷ whole × 100`, clamped to 0–100 and rounded half-up; nil when `whole` is 0.
    public static func percent(part: UInt64, whole: UInt64) -> Int? {
        guard whole > 0 else { return nil }
        guard part < whole else { return 100 }
        var part = part, whole = whole
        // Room for × 200 below; only sums beyond 2^56 lose their lowest bits.
        while whole > UInt64.max / 256 {
            part >>= 1
            whole >>= 1
        }
        return Int((part * 200 + whole) / (whole * 2))
    }

    /// The busy share of the interval between two reads: every difference modulo 2^32, busy = user + system + nice,
    /// total = busy + idle; nil when no time passed.
    public static func cpuPercent(previous: CPUTicks, current: CPUTicks) -> Int? {
        func delta(_ path: KeyPath<CPUTicks, UInt32>) -> UInt64 { UInt64(current[keyPath: path] &- previous[keyPath: path]) }
        let busy = delta(\.user) + delta(\.system) + delta(\.nice)
        return percent(part: busy, whole: busy + delta(\.idle))
    }

    /// Memory in use of `total`; nil for a total of 0 or more in use than installed.
    public static func memory(used: UInt64, total: UInt64) -> MemoryUsage? {
        guard total > 0, used <= total, let percent = percent(part: used, whole: total) else { return nil }
        return MemoryUsage(usedBytes: used, totalBytes: total, percent: percent)
    }
}

/// METRICS 12.4: `14%` and `16.6 / 31.9 GB` in every language.
public enum SystemUsageFormat {
    public static let dash = "–"
    static let gibibyte: UInt64 = 1 << 30

    /// The integer and `%` without a space; unknown `–`.
    public static func percent(_ value: Int?) -> String {
        value.map { "\($0)%" } ?? dash
    }

    /// Binary gigabytes with one decimal, half-up, or a whole number once the one-decimal value reaches 100.
    public static func gigabytes(_ bytes: UInt64) -> String {
        let tenths = halfUp(bytes, scaled: 10)
        guard tenths < 1000 else { return String(halfUp(bytes, scaled: 1)) }
        return "\(tenths / 10).\(tenths % 10)"
    }

    /// `16.6 / 31.9 GB`, used then total.
    public static func memoryAmount(_ usage: MemoryUsage) -> String {
        "\(gigabytes(usage.usedBytes)) / \(gigabytes(usage.totalBytes)) GB"
    }

    /// `bytes × scaled ÷ 2^30`, rounded half-up without losing a byte.
    private static func halfUp(_ bytes: UInt64, scaled: UInt64) -> UInt64 {
        let product = bytes.multipliedFullWidth(by: scaled)
        let (quotient, remainder) = gibibyte.dividingFullWidth((product.high, product.low))
        return remainder * 2 >= gibibyte ? quotient + 1 : quotient
    }
}
