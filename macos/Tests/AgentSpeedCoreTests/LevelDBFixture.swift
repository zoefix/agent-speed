import Foundation
@testable import AgentSpeedCore

/// Little-endian fields and varints, as LevelDB and .NET's `BinaryWriter` write them.
struct ByteWriter {
    var bytes: [UInt8] = []

    mutating func u16(_ value: UInt16) { bytes += withUnsafeBytes(of: value.littleEndian, Array.init) }
    mutating func u32(_ value: UInt32) { bytes += withUnsafeBytes(of: value.littleEndian, Array.init) }
    mutating func u64(_ value: UInt64) { bytes += withUnsafeBytes(of: value.littleEndian, Array.init) }

    mutating func varint(_ value: Int) {
        var rest = UInt64(value)
        while rest >= 0x80 {
            bytes.append(UInt8(rest & 0x7F) | 0x80)
            rest >>= 7
        }
        bytes.append(UInt8(rest))
    }

    static func build(_ write: (inout ByteWriter) -> Void) -> [UInt8] {
        var writer = ByteWriter()
        write(&writer)
        return writer.bytes
    }
}

/// A table or log in memory.
struct MemorySource: LevelDBSource {
    var bytes: [UInt8]
    var length: Int64 { Int64(bytes.count) }

    init(_ bytes: [UInt8]) {
        self.bytes = bytes
    }

    func read(at offset: Int64, count: Int) throws(LevelDBReadError) -> [UInt8] {
        guard offset >= 0, count >= 0 else { throw .invalidData }
        guard offset <= length, Int64(count) <= length - offset else { throw .vanished }
        return Array(bytes[Int(offset)..<(Int(offset) + count)])
    }
}

/// A Snappy compressor for test data: greedy 4-byte matches, written with every literal and copy form the decoder reads.
enum SnappyEncoder {
    static func compress(_ input: [UInt8]) -> [UInt8] {
        var output = ByteWriter.build { $0.varint(input.count) }
        let bits = min(20, max(8, Int.bitWidth - input.count.leadingZeroBitCount))
        var table = [Int](repeating: -1, count: 1 << bits)
        var position = 0
        var literalStart = 0
        while position + 4 <= input.count {
            let word = UInt32(input[position]) | UInt32(input[position + 1]) << 8 | UInt32(input[position + 2]) << 16
                | UInt32(input[position + 3]) << 24
            let slot = Int((word &* 0x1E35_A7BD) >> UInt32(32 - bits))
            let candidate = table[slot]
            table[slot] = position
            guard candidate >= 0, input[candidate..<(candidate + 4)] == input[position..<(position + 4)] else {
                position += 1
                continue
            }
            literal(input[literalStart..<position], into: &output)
            var length = 4
            while position + length < input.count, input[candidate + length] == input[position + length] { length += 1 }
            copy(offset: position - candidate, length: length, into: &output)
            position += length
            literalStart = position
        }
        literal(input[literalStart...], into: &output)
        return output
    }

    static func literal(_ bytes: ArraySlice<UInt8>, into output: inout [UInt8]) {
        guard !bytes.isEmpty else { return }
        let n = bytes.count - 1
        if n < 60 {
            output.append(UInt8(n << 2))
        } else {
            let extra = n < 1 << 8 ? 1 : n < 1 << 16 ? 2 : n < 1 << 24 ? 3 : 4
            output.append(UInt8((59 + extra) << 2))
            for index in 0..<extra { output.append(UInt8((n >> (8 * index)) & 0xFF)) }
        }
        output += bytes
    }

    static func copy(offset: Int, length: Int, into output: inout [UInt8]) {
        var length = length
        while length > 0 {
            let chunk = length > 64 ? (length - 64 < 4 ? 60 : 64) : length
            if chunk >= 4, chunk <= 11, offset < 2048 {
                output.append(UInt8(1 | (chunk - 4) << 2 | (offset >> 8) << 5))
                output.append(UInt8(offset & 0xFF))
            } else if offset <= 0xFFFF {
                output.append(UInt8(2 | (chunk - 1) << 2))
                output += [UInt8(offset & 0xFF), UInt8(offset >> 8)]
            } else {
                output.append(UInt8(3 | (chunk - 1) << 2))
                output += withUnsafeBytes(of: UInt32(offset).littleEndian, Array.init)
            }
            length -= chunk
        }
    }
}

/// Synthetic Chromium local storage of Qianwen Go, as the Windows tests build it.
enum QianwenFixture {
    static let now: Int64 = 1_795_000_000_000
    static let key = "_https://p.qianwen.com\0\u{1}qwen-vip-pc-v3-detail-data-v1:ucuid:test:points-account"
    static let otherKey = "_https://p.qianwen.com\0\u{1}qwen-vip-pc-v3-detail-data-v1:ucuid:test:other"
    static let body = """
        {"expireAt":1795000600000,"data":{"totalBalance":12345,"scopes":[
          {"scope":"WEEKLY","usedPercent":34,"refreshAt":1795500000000},
          {"scope":"5H","usedPercent":0,"refreshAt":1795000000002},
          {"scope":"other","usedPercent":80},{"scope":"5H","usedPercent":-2}]}}
        """

    static func body(points: String) -> String {
        body.replacingOccurrences(of: "12345", with: points)
    }

    /// Blink's value: a tag, then UTF-16LE (0) or Latin-1 (1).
    static func storage(_ json: String, wide: Bool = true) -> [UInt8] {
        wide ? [0] + json.utf16.flatMap { [UInt8($0 & 0xFF), UInt8($0 >> 8)] }
            : [1] + json.unicodeScalars.map { UInt8(truncatingIfNeeded: $0.value) }
    }

    /// One log record holding a write batch of one put, or one delete when `value` is nil.
    static func record(_ sequence: UInt64, _ key: String, _ value: [UInt8]?) -> [UInt8] {
        fragment(type: 1, batch(sequence, [(key, value)]))
    }

    /// A write batch of puts, and of deletes where the value is nil.
    static func batch(_ sequence: UInt64, _ operations: [(String, [UInt8]?)]) -> [UInt8] {
        ByteWriter.build { w in
            w.u64(sequence)
            w.u32(UInt32(operations.count))
            for (key, value) in operations {
                w.bytes.append(value == nil ? 0 : 1)
                w.varint(key.utf8.count)
                w.bytes += Array(key.utf8)
                if let value {
                    w.varint(value.count)
                    w.bytes += value
                }
            }
        }
    }

    /// A log as LevelDB's writer lays it out: batches cut into fragments at 32 KiB blocks, a block's last 1–6 bytes
    /// zeroed, and an empty first fragment when exactly a header fits.
    static func log(_ batches: [[UInt8]]) -> [UInt8] {
        let blockSize = QianwenPointsCache.logBlock
        var output: [UInt8] = []
        var offset = 0
        for batch in batches {
            var left = batch[...]
            var begin = true
            repeat {
                if blockSize - offset < 7 {
                    output += [UInt8](repeating: 0, count: blockSize - offset)
                    offset = 0
                }
                let length = min(left.count, blockSize - offset - 7)
                let end = length == left.count
                let type: UInt8 = begin && end ? 1 : begin ? 2 : end ? 4 : 3
                output += fragment(type: type, Array(left.prefix(length)))
                left = left.dropFirst(length)
                offset += 7 + length
                begin = false
            } while !left.isEmpty
        }
        return output
    }

    /// A physical log record: masked checksum of type and payload, length, type, payload.
    static func fragment(type: UInt8, _ payload: [UInt8]) -> [UInt8] {
        ByteWriter.build { w in
            w.u32(CRC32C.masked([type] + payload))
            w.u16(UInt16(payload.count))
            w.bytes.append(type)
            w.bytes += payload
        }
    }

    static func internalKey(_ key: String, _ sequence: UInt64, type: UInt64 = 1) -> [UInt8] {
        ByteWriter.build { w in
            w.bytes += Array(key.utf8)
            w.u64(sequence << 8 | type)
        }
    }

    /// Entries without shared prefixes and a single restart point.
    static func rawBlock(_ entries: [([UInt8], [UInt8])]) -> [UInt8] {
        ByteWriter.build { w in
            for (key, value) in entries {
                w.varint(0)
                w.varint(key.count)
                w.varint(value.count)
                w.bytes += key
                w.bytes += value
            }
            w.u32(0)
            w.u32(1)
        }
    }

    /// Block contents followed by their type and checksum.
    static func sealed(_ contents: [UInt8], type: UInt8) -> [UInt8] {
        let block = contents + [type]
        return ByteWriter.build { w in
            w.bytes += block
            w.u32(CRC32C.masked(block))
        }
    }

    static func block(_ entries: [([UInt8], [UInt8])], compress: Bool) -> [UInt8] {
        let raw = rawBlock(entries)
        return compress ? sealed(SnappyEncoder.compress(raw), type: 1) : sealed(raw, type: 0)
    }

    static func table(_ sequence: UInt64, _ value: [UInt8]) -> [UInt8] {
        table([(internalKey(key, sequence), value)])
    }

    /// One compressed data block per record, then an uncompressed index listing them in `order`, then the footer.
    static func table(_ records: [([UInt8], [UInt8])], order: [Int]? = nil) -> [UInt8] {
        let data = records.map { block([$0], compress: true) }
        return table(dataBlocks: data, keys: records.map { $0.0 }, order: order)
    }

    static func table(dataBlocks data: [[UInt8]], keys: [[UInt8]], order: [Int]? = nil, indexContents: (([UInt8]) -> [UInt8])? = nil)
        -> [UInt8] {
        var offsets = [0]
        for block in data { offsets.append(offsets.last! + block.count) }
        let entries = (order ?? Array(data.indices)).map { i in
            (keys[i], ByteWriter.build { w in
                w.varint(offsets[i])
                w.varint(data[i].count - 5)
            })
        }
        let raw = rawBlock(entries)
        let index = sealed(indexContents?(raw) ?? raw, type: 0)
        let footer = ByteWriter.build { w in
            w.u16(0)
            w.varint(offsets.last!)
            w.varint(index.count - 5)
        }
        return ByteWriter.build { w in
            for block in data { w.bytes += block }
            w.bytes += index
            w.bytes += footer
            w.bytes += [UInt8](repeating: 0, count: 40 - footer.count)
            w.u64(QianwenPointsCache.tableMagic)
        }
    }
}
