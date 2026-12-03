import Foundation
import Testing
@testable import AgentSpeedCore

/// A reader that answers from queues: each read takes the next value; nil is a failed read.
final class ScriptedSystemReader: SystemUsageReading {
    var ticks: [CPUTicks?] = []
    var memories: [MemoryUsage?] = []
    var processors = 8
    private(set) var reads = 0

    func cpuTicks() -> CPUTicks? {
        reads += 1
        return ticks.isEmpty ? nil : ticks.removeFirst()
    }

    func memory() -> MemoryUsage? { memories.isEmpty ? nil : memories.removeFirst() }

    func logicalProcessors() -> Int { processors }

    /// `busy` ticks out of every 100 since the previous push.
    func pushBusy(_ busy: UInt32...) {
        var total = ticks.compactMap { $0 }.last ?? CPUTicks(user: 0, system: 0, idle: 0, nice: 0)
        for value in busy {
            total.user &+= value
            total.idle &+= 100 - value
            ticks.append(total)
        }
    }

    static func memory(_ percent: Int) -> MemoryUsage {
        MemoryUsage(usedBytes: UInt64(percent) << 30, totalBytes: 100 << 30, percent: percent)
    }
}

@Suite("System usage sampler (METRICS 12.1)")
struct SystemUsageSamplerTests {
    let start = Date(timeIntervalSince1970: 1_800_000_000)

    @Test func firstReadIsTheBaselineAndMemoryShowsAtOnce() {
        let reader = ScriptedSystemReader()
        reader.pushBusy(0, 25, 50)
        reader.memories = [ScriptedSystemReader.memory(52), ScriptedSystemReader.memory(53), ScriptedSystemReader.memory(54)]
        var sampler = SystemUsageSampler()
        let first = sampler.read(from: reader, at: start)
        #expect(first.cpu == nil)
        #expect(first.memory?.percent == 52)
        #expect(first.logicalProcessors == 8)
        sampler.read(from: reader, at: start + 1)
        let third = sampler.read(from: reader, at: start + 2)
        #expect(third.cpu == 50)
        #expect(third.history.map(\.cpu) == [nil, 25, 50])
        #expect(third.history.map(\.memory) == [52, 53, 54])
        #expect(third.history.map(\.time) == [start, start + 1, start + 2])
    }

    @Test func keepsTheLastSixtySeconds() {
        let reader = ScriptedSystemReader()
        for _ in 0..<90 { reader.pushBusy(10) }
        var sampler = SystemUsageSampler()
        var snapshot = SystemUsageSnapshot.empty
        for second in 0..<90 { snapshot = sampler.read(from: reader, at: start + Double(second)) }
        #expect(snapshot.history.count == 61)
        #expect(snapshot.history.first?.time == start + 29)
        #expect(snapshot.history.last?.time == start + 89)
    }

    @Test func aGapOfMoreThanThreeSecondsStartsOver() {
        let reader = ScriptedSystemReader()
        reader.pushBusy(0, 40, 40, 70, 20)
        reader.memories = Array(repeating: ScriptedSystemReader.memory(60), count: 5)
        var sampler = SystemUsageSampler()
        sampler.read(from: reader, at: start)
        sampler.read(from: reader, at: start + 1)
        // Exactly 3 s later is no gap.
        #expect(sampler.read(from: reader, at: start + 4).cpu == 40)
        let after = sampler.read(from: reader, at: start + 7.5)
        #expect(after.cpu == nil)
        #expect(after.history.count == 1)
        #expect(after.history.first?.memory == 60)
        #expect(sampler.read(from: reader, at: start + 8.5).cpu == 20)
    }

    @Test func aClockThatWentBackStartsOver() {
        let reader = ScriptedSystemReader()
        reader.pushBusy(0, 30, 30)
        var sampler = SystemUsageSampler()
        sampler.read(from: reader, at: start)
        sampler.read(from: reader, at: start + 1)
        let back = sampler.read(from: reader, at: start - 5)
        #expect(back.cpu == nil && back.history.count == 1)
    }

    @Test func aFailedReadIsUnknownAndKeepsTheBaseline() {
        let reader = ScriptedSystemReader()
        let base = CPUTicks(user: 100, system: 0, idle: 100, nice: 0)
        reader.ticks = [base, nil, CPUTicks(user: 160, system: 0, idle: 240, nice: 0)]
        reader.memories = [ScriptedSystemReader.memory(40), nil, ScriptedSystemReader.memory(41)]
        var sampler = SystemUsageSampler()
        sampler.read(from: reader, at: start)
        let failed = sampler.read(from: reader, at: start + 1)
        #expect(failed.cpu == nil && failed.memory == nil)
        #expect(failed.history.last == SystemUsageSample(time: start + 1, cpu: nil, memory: nil))
        // Over the two seconds since the last good read: 60 busy of 200.
        let next = sampler.read(from: reader, at: start + 2)
        #expect(next.cpu == 30)
        #expect(next.memory?.percent == 41)
    }

    @Test func noTimeOnTheCountersIsUnknown() {
        let reader = ScriptedSystemReader()
        let same = CPUTicks(user: 5, system: 5, idle: 5, nice: 5)
        reader.ticks = [same, same]
        var sampler = SystemUsageSampler()
        sampler.read(from: reader, at: start)
        #expect(sampler.read(from: reader, at: start + 1).cpu == nil)
    }

    @Test func countersThatWrapStillRead() {
        let reader = ScriptedSystemReader()
        reader.ticks = [CPUTicks(user: .max - 49, system: 0, idle: .max - 49, nice: 0),
                        CPUTicks(user: 50, system: 0, idle: 50, nice: 0)]
        var sampler = SystemUsageSampler()
        sampler.read(from: reader, at: start)
        #expect(sampler.read(from: reader, at: start + 1).cpu == 50)
    }
}

@MainActor
@Suite("System usage monitor (METRICS 12.1)")
struct SystemUsageMonitorTests {
    final class TestClock {
        var now = Date(timeIntervalSince1970: 1_800_000_000)
    }

    /// The timer's interval is an hour, so only the test's own ticks read.
    func monitor(_ reader: ScriptedSystemReader, _ clock: TestClock) -> (SystemUsageMonitor, SystemUsageStore) {
        let store = SystemUsageStore()
        let monitor = SystemUsageMonitor(store: store, reader: reader, clock: { clock.now }, interval: 3600)
        return (monitor, store)
    }

    @Test func readsOnlyWhileShown() {
        let reader = ScriptedSystemReader()
        reader.pushBusy(0, 10, 20, 30)
        reader.memories = Array(repeating: ScriptedSystemReader.memory(50), count: 4)
        let clock = TestClock()
        let (monitor, store) = monitor(reader, clock)
        #expect(!monitor.isRunning && reader.reads == 0)
        monitor.setDemand(true)
        #expect(monitor.isRunning && reader.reads == 1)
        #expect(store.snapshot.memory?.percent == 50 && store.snapshot.cpu == nil)
        clock.now += 1
        monitor.tick()
        #expect(store.snapshot.cpu == 10)
        // Asked again while running: no extra read.
        monitor.setDemand(true)
        #expect(reader.reads == 2)
        monitor.setDemand(false)
        #expect(!monitor.isRunning)
        #expect(store.snapshot == .empty)
    }

    @Test func aLaterStartBeginsEmpty() {
        let reader = ScriptedSystemReader()
        reader.pushBusy(0, 10, 20, 30)
        let clock = TestClock()
        let (monitor, store) = monitor(reader, clock)
        monitor.setDemand(true)
        clock.now += 1
        monitor.tick()
        monitor.setDemand(false)
        clock.now += 1
        monitor.setDemand(true)
        // A new baseline: no CPU value across the time nobody was sampling.
        #expect(store.snapshot.cpu == nil)
        #expect(store.snapshot.history.count == 1)
        monitor.stop()
    }
}
