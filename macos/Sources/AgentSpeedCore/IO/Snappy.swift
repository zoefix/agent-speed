import Foundation

/// Snappy's raw block format (no framing), decoding only: a varint length, then literals and copies with 1-, 2- and
/// 4-byte offsets. Every read and write is checked against its buffer, and the output must fill the declared length
/// exactly; anything else gives nil.
enum Snappy {
    /// The declared length, or nil when the preamble is not a varint below 2^32.
    static func uncompressedSize(_ block: UnsafeRawBufferPointer) -> Int? {
        var position = 0
        return preamble(block, &position)
    }

    /// The decoded block; nil when it is malformed, does not decode to exactly its declared length, or declares more
    /// than `maxSize` bytes (checked before any allocation).
    static func decode(_ block: UnsafeRawBufferPointer, maxSize: Int) -> [UInt8]? {
        var position = 0
        guard let size = preamble(block, &position), size <= maxSize else { return nil }
        var output = [UInt8](repeating: 0, count: size)
        let decoded = output.withUnsafeMutableBytes { elements(block, from: position, into: $0) }
        return decoded ? output : nil
    }

    private static func preamble(_ block: UnsafeRawBufferPointer, _ position: inout Int) -> Int? {
        var value: UInt64 = 0
        for shift in stride(from: 0, through: 28, by: 7) {
            guard position < block.count else { return nil }
            let byte = block[position]
            position += 1
            value |= UInt64(byte & 0x7F) << UInt64(shift)
            if byte < 0x80 { return value <= UInt64(UInt32.max) ? Int(value) : nil }
        }
        return nil
    }

    private static func elements(_ input: UnsafeRawBufferPointer, from start: Int, into output: UnsafeMutableRawBufferPointer)
        -> Bool {
        var position = start
        var written = 0
        let end = input.count
        let limit = output.count
        while position < end {
            let tag = input[position]
            position += 1
            if tag & 3 == 0 {
                var length = Int(tag >> 2)
                if length >= 60 {
                    let extra = length - 59
                    guard extra <= end - position else { return false }
                    length = 0
                    for index in 0..<extra { length |= Int(input[position + index]) << (8 * index) }
                    position += extra
                }
                length += 1
                guard length <= end - position, length <= limit - written,
                      let source = input.baseAddress, let target = output.baseAddress else { return false }
                (target + written).copyMemory(from: source + position, byteCount: length)
                position += length
                written += length
                continue
            }
            let length: Int
            let offset: Int
            switch tag & 3 {
            case 1:
                guard position < end else { return false }
                length = 4 + Int((tag >> 2) & 7)
                offset = Int(tag >> 5) << 8 | Int(input[position])
                position += 1
            case 2:
                guard end - position >= 2 else { return false }
                length = 1 + Int(tag >> 2)
                offset = Int(input[position]) | Int(input[position + 1]) << 8
                position += 2
            default:
                guard end - position >= 4 else { return false }
                length = 1 + Int(tag >> 2)
                offset = Int(UInt32(littleEndian: input.loadUnaligned(fromByteOffset: position, as: UInt32.self)))
                position += 4
            }
            guard offset > 0, offset <= written, length <= limit - written, let base = output.baseAddress else { return false }
            copy(base, from: written - offset, to: written, count: length)
            written += length
        }
        return written == limit
    }

    /// A copy whose source may overlap its target: the repeating pattern doubles with each pass, and no pass reads
    /// bytes it writes.
    private static func copy(_ base: UnsafeMutableRawPointer, from source: Int, to target: Int, count: Int) {
        var target = target
        var remaining = count
        while remaining > 0 {
            let chunk = min(remaining, target - source)
            (base + target).copyMemory(from: base + source, byteCount: chunk)
            target += chunk
            remaining -= chunk
        }
    }
}
