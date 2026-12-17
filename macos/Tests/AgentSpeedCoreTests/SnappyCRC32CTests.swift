import Foundation
import Testing
@testable import AgentSpeedCore

/// The raw Snappy blocks of LevelDB tables (QUOTAS 5.7).
struct SnappyTests {
    private func decode(_ block: [UInt8], maxSize: Int = 1 << 20) -> [UInt8]? {
        block.withUnsafeBytes { Snappy.decode($0, maxSize: maxSize) }
    }

    @Test func literals() {
        #expect(decode([5, 4 << 2] + Array("hello".utf8)) == Array("hello".utf8))
        let long = (0..<300).map { UInt8($0 & 0xFF) }
        #expect(decode([0xAC, 0x02, 61 << 2, 0x2B, 0x01] + long) == long)
        #expect(decode([100, 60 << 2, 99] + long.prefix(100)) == Array(long.prefix(100)))
        #expect(decode([0]) == [])
    }

    @Test func copiesOfEveryWidthIncludingOverlaps() {
        // copy-1: offset 4, length 4.
        #expect(decode([8, 3 << 2] + Array("abcd".utf8) + [0x01, 0x04]) == Array("abcdabcd".utf8))
        // copy-1 with a high offset byte: offset 0x105, length 11.
        let start = (0..<0x105).map { UInt8($0 % 251) }
        #expect(decode(SnappyEncoder.compress(start + start.prefix(11))) == start + start.prefix(11))
        let highTag = UInt8(1 | (11 - 4) << 2 | 1 << 5)
        var manual = ByteWriter.build { $0.varint(0x105 + 11) }
        SnappyEncoder.literal(start[...], into: &manual)
        manual += [highTag, 0x05]
        #expect(decode(manual) == start + start.prefix(11))
        // copy-2 overlapping its own output: offset 2, length 10.
        #expect(decode([12, 1 << 2] + Array("ab".utf8) + [2 | 9 << 2, 2, 0]) == Array("abababababab".utf8))
        // copy-4: offset 3, length 6.
        #expect(decode([9, 2 << 2] + Array("xyz".utf8) + [3 | 5 << 2, 3, 0, 0, 0]) == Array("xyzxyzxyz".utf8))
        // A run: offset 1, length 64.
        #expect(decode([65, 0, 0x61, 2 | 63 << 2, 1, 0]) == [UInt8](repeating: 0x61, count: 65))
    }

    @Test func roundTripsThroughTheTestEncoder() {
        var generator = SystemRandomNumberGenerator()
        let random = (0..<70_000).map { _ in UInt8.random(in: 0...255, using: &generator) }
        let inputs: [[UInt8]] = [
            [], [7], Array("abcabcabcabcabcabc".utf8),
            [UInt8](repeating: 0, count: 100_000),
            random, random + random.prefix(5000), Array(String(repeating: "points-account ", count: 4000).utf8),
        ]
        for input in inputs {
            let block = SnappyEncoder.compress(input)
            #expect(block.withUnsafeBytes(Snappy.uncompressedSize) == input.count)
            #expect(decode(block, maxSize: input.count) == input)
        }
        let far = random + random.prefix(5000)
        #expect(SnappyEncoder.compress(far).count < far.count - 4000)
    }

    @Test func malformedBlocksAreRejected() {
        let cases: [[UInt8]] = [
            [],
            [0x80],
            [0x80, 0x80, 0x80, 0x80, 0x80, 0x01],
            [0xFF, 0xFF, 0xFF, 0xFF, 0x1F],
            [5, 4 << 2] + Array("hel".utf8),
            [5, 60 << 2],
            [8, 0x01, 0x04],
            [8, 0 << 2, 0x61, 0x01, 0x00],
            [8, 0 << 2, 0x61, 0x01, 0x02],
            [8, 0 << 2, 0x61, 0x01],
            [8, 0 << 2, 0x61, 0x02, 0x01],
            [8, 0 << 2, 0x61, 0x03, 0x01, 0x00, 0x00],
            [8, 0 << 2, 0x61, 0x03, 0xFF, 0xFF, 0xFF, 0xFF],
        ]
        for block in cases { #expect(decode(block) == nil, "\(block)") }
        #expect(([0x80, 0x80, 0x80, 0x80, 0x80, 0x01] as [UInt8]).withUnsafeBytes(Snappy.uncompressedSize) == nil)
        #expect(([0xFF, 0xFF, 0xFF, 0xFF, 0x0F] as [UInt8]).withUnsafeBytes(Snappy.uncompressedSize) == Int(UInt32.max))
    }

    @Test func theDeclaredLengthMustMatchExactly() {
        #expect(decode([6, 4 << 2] + Array("hello".utf8)) == nil)
        #expect(decode([4, 4 << 2] + Array("hello".utf8)) == nil)
        #expect(decode([5, 0, 0x61, 2 | 9 << 2, 1, 0]) == nil)
        #expect(decode([5, 4 << 2] + Array("hello".utf8) + [0]) == nil)
        #expect(decode([5, 4 << 2] + Array("hello".utf8), maxSize: 4) == nil)
        #expect(decode([0xFF, 0xFF, 0xFF, 0xFF, 0x0F], maxSize: 4 << 20) == nil)
    }
}

/// LevelDB's masked CRC-32C.
struct CRC32CTests {
    private func reference(_ bytes: [UInt8]) -> UInt32 {
        var crc = UInt32.max
        for byte in bytes {
            crc ^= UInt32(byte)
            for _ in 0..<8 { crc = crc & 1 == 1 ? (crc >> 1) ^ 0x82F6_3B78 : crc >> 1 }
        }
        return ~crc
    }

    @Test func knownVectors() {
        #expect(CRC32C.checksum(Array("123456789".utf8)) == 0xE306_9283)
        #expect(CRC32C.checksum([UInt8]()) == 0)
        #expect(CRC32C.checksum([UInt8](repeating: 0, count: 32)) == 0x8A91_36AA)
        #expect(CRC32C.checksum([UInt8](repeating: 0xFF, count: 32)) == 0x62A8_AB43)
        #expect(CRC32C.checksum((0..<32).map { UInt8($0) }) == 0x46DD_794E)
        #expect(CRC32C.checksum((0..<32).reversed().map { UInt8($0) }) == 0x113F_DB5C)
    }

    @Test func slicesMatchTheBitwiseDefinitionAtEveryLengthAndAlignment() {
        var generator = SystemRandomNumberGenerator()
        let bytes = (0..<300).map { _ in UInt8.random(in: 0...255, using: &generator) }
        for start in 0..<9 {
            for length in 0..<(bytes.count - start) where length < 40 || length % 37 == 0 {
                let slice = bytes[start..<(start + length)]
                #expect(CRC32C.checksum(slice) == reference(Array(slice)))
            }
        }
    }

    @Test func maskAsLevelDB() {
        let crc = CRC32C.checksum(Array("foo".utf8))
        #expect(CRC32C.mask(crc) != crc)
        #expect(CRC32C.mask(CRC32C.mask(crc)) != crc)
        #expect(CRC32C.unmask(CRC32C.mask(crc)) == crc)
        #expect(CRC32C.unmask(CRC32C.unmask(CRC32C.mask(CRC32C.mask(crc)))) == crc)
        #expect(CRC32C.masked(Array("foo".utf8)) == CRC32C.mask(crc))
    }
}
