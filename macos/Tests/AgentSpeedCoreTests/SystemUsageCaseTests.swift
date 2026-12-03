import Foundation
import Testing
@testable import AgentSpeedCore

/// Runs the `macos` cases of `cpu` and `memory` and every `format` case of `spec/fixtures/system-usage-cases.json`
/// through the app's code, as `spec/tools/system_usage.py` does (METRICS 12.2–12.4).
@Suite("System usage fixture cases")
struct SystemUsageCaseTests {
    static func group(_ name: String) throws -> [[String: Any]] {
        try #require(try Fixtures.json("system-usage-cases.json")[name] as? [[String: Any]])
    }

    static func macCases(_ name: String) throws -> [[String: Any]] {
        try group(name).filter { $0.string("platform") == "macos" }
    }

    @Test func cpuCases() throws {
        let cases = try Self.macCases("cpu")
        #expect(cases.count >= 3)
        for testCase in cases {
            let previous = try ticks(testCase["previous"])
            let current = try ticks(testCase["current"])
            let expected = (testCase["expected"] as? NSNumber)?.intValue
            #expect(SystemUsageMath.cpuPercent(previous: previous, current: current) == expected,
                    "\(testCase.string("name") ?? "?")")
        }
    }

    @Test func memoryCases() throws {
        let cases = try Self.macCases("memory")
        #expect(cases.count >= 2)
        for testCase in cases {
            let counters = MachMemoryCounters(
                memsize: UInt64(testCase.int64("memsize") ?? 0), pageSize: UInt64(testCase.int64("pageSize") ?? 0),
                internalPages: UInt64(testCase.int64("internal") ?? 0), purgeablePages: UInt64(testCase.int64("purgeable") ?? 0),
                wiredPages: UInt64(testCase.int64("wire") ?? 0), compressorPages: UInt64(testCase.int64("compressor") ?? 0))
            let expected = (testCase["expected"] as? [String: Any]).map {
                MemoryUsage(usedBytes: UInt64($0.int64("usedBytes") ?? -1), totalBytes: UInt64($0.int64("totalBytes") ?? -1),
                            percent: $0.int("percent"))
            }
            #expect(counters.usage == expected, "\(testCase.string("name") ?? "?")")
        }
    }

    @Test func formatCases() throws {
        let cases = try Self.group("format")
        #expect(cases.count >= 8)
        for testCase in cases {
            let name = testCase.string("name") ?? "?"
            let expected = try #require(testCase.string("expected"), "\(name)")
            switch testCase.string("kind") {
            case "percent":
                #expect(SystemUsageFormat.percent((testCase["percent"] as? NSNumber)?.intValue) == expected, "\(name)")
            case "memory":
                let used = UInt64(try #require(testCase.int64("usedBytes")))
                let total = UInt64(try #require(testCase.int64("totalBytes")))
                let usage = MemoryUsage(usedBytes: used, totalBytes: total, percent: 0)
                #expect(SystemUsageFormat.memoryAmount(usage) == expected, "\(name)")
            default:
                Issue.record("\(name): unknown kind")
            }
        }
    }

    private func ticks(_ value: Any?) throws -> CPUTicks {
        let fields = try #require(value as? [String: Any])
        func field(_ key: String) throws -> UInt32 { UInt32(try #require(fields.int64(key))) }
        return CPUTicks(user: try field("user"), system: try field("system"), idle: try field("idle"), nice: try field("nice"))
    }
}

@Suite("System usage math")
struct SystemUsageMathTests {
    @Test func percentRoundsHalfUpAndClamps() {
        #expect(SystemUsageMath.percent(part: 1, whole: 8) == 13)
        #expect(SystemUsageMath.percent(part: 5, whole: 1000) == 1)
        #expect(SystemUsageMath.percent(part: 4, whole: 1000) == 0)
        #expect(SystemUsageMath.percent(part: 9, whole: 8) == 100)
        #expect(SystemUsageMath.percent(part: 0, whole: 0) == nil)
        #expect(SystemUsageMath.percent(part: .max - 1, whole: .max) == 100)
        #expect(SystemUsageMath.percent(part: .max / 2, whole: .max) == 50)
    }

    @Test func memoryBelowPurgeableIsUnknown() {
        let counters = MachMemoryCounters(memsize: 1 << 34, pageSize: 16384, internalPages: 10, purgeablePages: 20,
                                          wiredPages: 0, compressorPages: 0)
        #expect(counters.usage == nil)
        #expect(SystemUsageMath.memory(used: 1, total: 0) == nil)
    }

    @Test func gigabytesAtTheEdges() {
        #expect(SystemUsageFormat.gigabytes(0) == "0.0")
        #expect(SystemUsageFormat.gigabytes(1 << 30) == "1.0")
        #expect(SystemUsageFormat.gigabytes(UInt64(99.94 * Double(1 << 30))) == "99.9")
        #expect(SystemUsageFormat.gigabytes(UInt64(99.96 * Double(1 << 30))) == "100")
        #expect(SystemUsageFormat.gigabytes(.max) == "17179869184")
    }

    /// The reader answers on this Mac: a plausible percent, a total of at least 1 GB and at least one processor.
    @Test func machReaderReadsThisMac() throws {
        let reader = MachSystemUsageReader()
        let first = try #require(reader.cpuTicks())
        let memory = try #require(reader.memory())
        #expect(memory.totalBytes >= 1 << 30 && memory.usedBytes <= memory.totalBytes)
        #expect((0...100).contains(memory.percent))
        #expect(reader.logicalProcessors() >= 1)
        Thread.sleep(forTimeInterval: 0.05)
        let second = try #require(reader.cpuTicks())
        if let percent = SystemUsageMath.cpuPercent(previous: first, current: second) {
            #expect((0...100).contains(percent))
        }
    }
}
