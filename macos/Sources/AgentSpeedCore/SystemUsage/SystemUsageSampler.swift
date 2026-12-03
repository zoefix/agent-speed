import Foundation

/// One read of the history (METRICS 12.1); nil is an unknown value, a break in the chart's line.
public struct SystemUsageSample: Equatable, Sendable {
    public var time: Date
    public var cpu: Int?
    public var memory: Int?

    public init(time: Date, cpu: Int?, memory: Int?) {
        self.time = time
        self.cpu = cpu
        self.memory = memory
    }
}

/// What the bar block and the dashboard show: the latest read and the samples of the last 60 s, oldest first.
public struct SystemUsageSnapshot: Equatable, Sendable {
    public var cpu: Int?
    public var memory: MemoryUsage?
    /// nil before the first read.
    public var logicalProcessors: Int?
    public var history: [SystemUsageSample]

    public init(cpu: Int? = nil, memory: MemoryUsage? = nil, logicalProcessors: Int? = nil,
                history: [SystemUsageSample] = []) {
        self.cpu = cpu
        self.memory = memory
        self.logicalProcessors = logicalProcessors
        self.history = history
    }

    /// Nothing read: the sampler is stopped.
    public static let empty = SystemUsageSnapshot()
}

/// METRICS 12.1 without the timer: the first read is the CPU baseline, each later one the busy share since the previous
/// good read; a read more than 3 s after the previous one (sleep, a suspended process) or before it starts over; a
/// failed read is unknown for that second and keeps the baseline; the history keeps the last 60 s.
public struct SystemUsageSampler {
    public static let window: TimeInterval = 60
    public static let maxGap: TimeInterval = 3

    public private(set) var snapshot = SystemUsageSnapshot.empty
    private var baseline: CPUTicks?
    private var lastRead: Date?

    public init() {}

    @discardableResult
    public mutating func read(from reader: SystemUsageReading, at now: Date) -> SystemUsageSnapshot {
        if let lastRead, !(0...Self.maxGap).contains(now.timeIntervalSince(lastRead)) {
            baseline = nil
            snapshot.history.removeAll()
        }
        lastRead = now
        var cpu: Int?
        if let ticks = reader.cpuTicks() {
            cpu = baseline.flatMap { SystemUsageMath.cpuPercent(previous: $0, current: ticks) }
            baseline = ticks
        }
        let memory = reader.memory()
        if snapshot.logicalProcessors == nil { snapshot.logicalProcessors = reader.logicalProcessors() }
        snapshot.cpu = cpu
        snapshot.memory = memory
        snapshot.history.append(SystemUsageSample(time: now, cpu: cpu, memory: memory?.percent))
        let start = now.addingTimeInterval(-Self.window)
        if let first = snapshot.history.firstIndex(where: { $0.time >= start }), first > 0 {
            snapshot.history.removeFirst(first)
        }
        return snapshot
    }

    /// Stopped: everything is dropped, so the next start begins empty.
    public mutating func reset() {
        self = SystemUsageSampler()
    }
}
