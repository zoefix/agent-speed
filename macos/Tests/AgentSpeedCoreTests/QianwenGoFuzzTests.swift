import Foundation
import Testing
@testable import AgentSpeedCore

/// Random damage to valid tables, logs, blocks and values ends in a value or an error: never a crash or a hang.
/// `AGENT_SPEED_FUZZ_ITERATIONS` runs longer.
struct QianwenGoFuzzTests {
    typealias F = QianwenFixture

    private static let iterations = ProcessInfo.processInfo.environment["AGENT_SPEED_FUZZ_ITERATIONS"].flatMap { Int($0) } ?? 300

    private struct Generator: RandomNumberGenerator {
        var state: UInt64

        mutating func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            return z ^ (z >> 31)
        }
    }

    private static func damage(_ bytes: [UInt8], _ generator: inout Generator) -> [UInt8] {
        var bytes = bytes
        for _ in 0..<Int.random(in: 1...4, using: &generator) {
            let at = bytes.isEmpty ? 0 : Int.random(in: 0..<bytes.count, using: &generator)
            switch Int.random(in: 0..<6, using: &generator) {
            case 0 where !bytes.isEmpty:
                bytes[at] ^= 1 << UInt8.random(in: 0..<8, using: &generator)
            case 1 where !bytes.isEmpty:
                bytes[at] = [0, 0x7F, 0x80, 0xFF, UInt8.random(in: 0...255, using: &generator)].randomElement(using: &generator)!
            case 2:
                bytes.removeLast(Int.random(in: 0...min(bytes.count, 64), using: &generator))
            case 3:
                bytes.insert(contentsOf: (0..<Int.random(in: 1...8, using: &generator)).map { _ in
                    UInt8.random(in: 0...255, using: &generator)
                }, at: at)
            case 4 where !bytes.isEmpty:
                bytes.removeSubrange(at..<min(bytes.count, at + Int.random(in: 1...16, using: &generator)))
            case 5 where !bytes.isEmpty:
                bytes.insert(contentsOf: bytes[at..<min(bytes.count, at + 16)], at: Int.random(in: 0...bytes.count, using: &generator))
            default:
                break
            }
        }
        return bytes
    }

    private static func read(table: [UInt8], length: Int64? = nil) {
        var cache = QianwenPointsCache()
        try? cache.readTable(MemorySource(table), length: length ?? Int64(table.count))
    }

    private static func read(log: [UInt8], length: Int64? = nil) {
        var cache = QianwenPointsCache()
        try? cache.readLog(MemorySource(log), length: min(length ?? Int64(log.count), Int64(log.count)))
    }

    private static let records = [
        (F.internalKey(F.otherKey, 2), F.storage(F.body)),
        (F.internalKey(F.key, 3), F.storage(F.body)),
        (F.internalKey(F.key + "x", 4, type: 0), [UInt8]()),
    ]

    private static let batches = [
        F.batch(1, [(F.key, F.storage(F.body)), (F.otherKey, nil)]),
        F.batch(3, [(F.key, F.storage(#"{"pad":"\#(String(repeating: "y", count: 20_000))","# + F.body.dropFirst()))]),
        F.batch(4, [(F.key, nil)]),
    ]

    @Test(.timeLimit(.minutes(2)))
    func damagedFilesNeverCrash() {
        var generator = Generator(state: 0x5157_454E)
        let table = F.table(Self.records)
        let log = F.log(Self.batches)
        for _ in 0..<Self.iterations {
            let damagedTable = Self.damage(table, &generator)
            Self.read(table: damagedTable)
            Self.read(table: damagedTable, length: Int64.random(in: 0...Int64(table.count + 64), using: &generator))
            Self.read(log: Self.damage(log, &generator))
            Self.read(log: log, length: Int64.random(in: 0...Int64(log.count), using: &generator))
        }
    }

    @Test(.timeLimit(.minutes(2)))
    func damageBehindValidChecksumsNeverCrashes() {
        var generator = Generator(state: 0x4C44_42)
        let keys = Self.records.map { $0.0 }
        let raw = Self.records.map { F.rawBlock([$0]) }
        let compressed = raw.map(SnappyEncoder.compress)
        for _ in 0..<Self.iterations {
            let index = Int.random(in: 0..<raw.count, using: &generator)
            var blocks = compressed.map { F.sealed($0, type: 1) }
            switch Int.random(in: 0..<4, using: &generator) {
            case 0: blocks[index] = F.sealed(SnappyEncoder.compress(Self.damage(raw[index], &generator)), type: 1)
            case 1: blocks[index] = F.sealed(Self.damage(compressed[index], &generator), type: 1)
            case 2: blocks[index] = F.sealed(Self.damage(raw[index], &generator), type: UInt8.random(in: 0...2, using: &generator))
            default: break
            }
            let damageIndex = Bool.random(using: &generator)
            Self.read(table: F.table(dataBlocks: blocks, keys: keys, indexContents: { contents in
                damageIndex ? Self.damage(contents, &generator) : contents
            }))

            let batch = Self.damage(Self.batches[Int.random(in: 0..<Self.batches.count, using: &generator)], &generator)
            Self.read(log: F.log([batch, Self.batches[0]]))
            let type = UInt8.random(in: 0...6, using: &generator)
            Self.read(log: F.fragment(type: type, Self.damage(Self.batches[0], &generator)) + F.log(Self.batches))

            _ = QianwenGoQuota.parse(Self.damage(F.storage(F.body, wide: Bool.random(using: &generator)), &generator)[...])
        }
    }

    /// A byte pattern that repeats every 70,000 bytes, so the encoder emits long-distance copies.
    private static func patternByte(_ index: Int) -> UInt8 {
        let position: Int = index % 70_000
        let low: Int = position & 0xFF
        let high: Int = (position >> 8) & 0xFF
        return UInt8(low ^ high)
    }

    @Test(.timeLimit(.minutes(2)))
    func damagedSnappyBlocksNeverCrash() {
        var generator = Generator(state: 0x534E_4150)
        let inputs: [[UInt8]] = [
            F.rawBlock(Self.records), [UInt8](repeating: 0, count: 5000),
            (0..<70_100).map(Self.patternByte),
        ]
        let blocks = inputs.map(SnappyEncoder.compress)
        for _ in 0..<(Self.iterations * 4) {
            let block = Self.damage(blocks[Int.random(in: 0..<blocks.count, using: &generator)], &generator)
            let declared = block.withUnsafeBytes(Snappy.uncompressedSize)
            if let decoded = block.withUnsafeBytes({ Snappy.decode($0, maxSize: 1 << 20) }) {
                #expect(decoded.count == declared)
            }
        }
    }
}
