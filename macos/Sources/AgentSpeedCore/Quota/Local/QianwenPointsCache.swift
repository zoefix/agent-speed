import Foundation

/// A narrow, read-only view of Chromium local storage (QUOTAS 5.7). Only the table blocks that can hold the points key
/// are read, the other values of a write batch are skipped by length, and no account key or raw value is kept.
struct QianwenPointsCache {
    static let prefix = Array("_https://p.qianwen.com\0\u{1}qwen-vip-pc-v3-detail-data-v1:ucuid:".utf8)
    static let suffix = Array(":points-account".utf8)
    static let tableMagic: UInt64 = 0xDB47_7524_8B80_FB57
    static let footerSize = 48
    static let maxBlock = 4 << 20
    static let maxInflated: Int64 = 64 << 20
    static let logBlock = 32768

    private var sequence: UInt64 = 0
    private var inflated: Int64 = 0
    private(set) var quota: QianwenGoQuota?

    private mutating func consider(_ sequence: UInt64, key: ArraySlice<UInt8>, value: ArraySlice<UInt8>) {
        guard sequence > self.sequence, key.count > Self.prefix.count + Self.suffix.count, key.starts(with: Self.prefix),
              key.suffix(Self.suffix.count).elementsEqual(Self.suffix) else { return }
        // A newer delete or invalid value also displaces the older entry.
        self.sequence = sequence
        quota = QianwenGoQuota.parse(value)
    }

    // MARK: Tables

    mutating func readTable(_ file: some LevelDBSource, length: Int64) throws(LevelDBReadError) {
        guard length >= Int64(Self.footerSize) else { return }
        let footer = try file.read(at: length - Int64(Self.footerSize), count: Self.footerSize)
        guard LevelDBCursor.integer(footer[40...], as: UInt64.self) == Self.tableMagic else { return }
        var handles = LevelDBCursor(footer[..<40])
        _ = try handles.varint() // metaindex
        _ = try handles.varint()
        var indexEnd: Int64 = 0
        var dataEnd: Int64 = 0
        var index = try LevelDBBlockEntries(block(file, &handles, after: &indexEnd))
        while let (separator, handle) = try index.next() {
            guard separator.count >= 8 else { throw .invalidData }
            let upper = separator.dropLast(8)
            if upper.lexicographicallyPrecedes(Self.prefix) { continue }
            var location = LevelDBCursor(handle)
            var entries = try LevelDBBlockEntries(block(file, &location, after: &dataEnd))
            while let (key, value) = try entries.next() {
                guard key.count >= 8 else { continue }
                let tag = LevelDBCursor.integer(key.suffix(8), as: UInt64.self)
                consider(tag >> 8, key: key.dropLast(8), value: tag & 0xFF == 1 ? value : [])
            }
            if !upper.starts(with: Self.prefix) { break }
        }
    }

    /// The block a handle names. Blocks must follow each other without overlap, and one poll inflates at most
    /// `maxInflated` bytes.
    private mutating func block(_ file: some LevelDBSource, _ handle: inout LevelDBCursor, after end: inout Int64)
        throws(LevelDBReadError) -> [UInt8] {
        let offset = Int64(try handle.varint())
        let size = try handle.varint()
        guard size <= Self.maxBlock, offset >= end, offset <= file.length - 5 - Int64(size) else { throw .invalidData }
        end = offset + Int64(size) + 5
        var bytes = try file.read(at: offset, count: size + 5)
        guard CRC32C.masked(bytes[..<(size + 1)]) == LevelDBCursor.integer(bytes[(size + 1)...], as: UInt32.self) else {
            throw .invalidData
        }
        let type = bytes[size]
        let inflatedSize: Int
        switch type {
        case 0: inflatedSize = size
        case 1:
            guard let declared = bytes[..<size].withUnsafeBytes(Snappy.uncompressedSize) else { throw .invalidData }
            inflatedSize = declared
        default: throw .invalidData
        }
        inflated += Int64(inflatedSize)
        guard inflatedSize <= Self.maxBlock, inflated <= Self.maxInflated else { throw .invalidData }
        if type == 0 {
            bytes.removeLast(5)
            return bytes
        }
        guard let decoded = bytes[..<size].withUnsafeBytes({ Snappy.decode($0, maxSize: Self.maxBlock) }) else {
            throw .invalidData
        }
        return decoded
    }

    // MARK: Logs

    /// The log holds physical fragments inside 32 KiB blocks. Only complete batches apply; a tail being written is
    /// skipped.
    mutating func readLog(_ file: some LevelDBSource, length: Int64) throws(LevelDBReadError) {
        var offset: Int64 = 0
        var pending: [UInt8] = []
        var fragmented = false
        while offset < length {
            let count = Int(min(length - offset, Int64(Self.logBlock)))
            let block = try file.read(at: offset, count: count)
            offset += Int64(count)
            var start = 0
            while count - start >= 7 {
                let size = Int(LevelDBCursor.integer(block[(start + 4)..<(start + 6)], as: UInt16.self))
                let type = block[start + 6]
                if type == 0 || size > count - start - 7 { break }
                let stored = LevelDBCursor.integer(block[start..<(start + 4)], as: UInt32.self)
                guard CRC32C.masked(block[(start + 6)..<(start + 7 + size)]) == stored else { throw .invalidData }
                let fragment = block[(start + 7)..<(start + 7 + size)]
                start += 7 + size
                switch type {
                case 1:
                    pending.removeAll(keepingCapacity: true)
                    fragmented = false
                    try batch(fragment)
                case 2, 3, 4:
                    if type == 2 {
                        pending.removeAll(keepingCapacity: true)
                        fragmented = true
                    }
                    guard fragmented else { continue }
                    guard pending.count + size <= Self.maxBlock else { throw .invalidData }
                    pending.append(contentsOf: fragment)
                    if type == 4 {
                        try batch(pending[...])
                        pending.removeAll(keepingCapacity: true)
                        fragmented = false
                    }
                default:
                    continue
                }
            }
        }
    }

    /// A write batch: its first sequence, a count, then puts and deletes.
    private mutating func batch(_ data: ArraySlice<UInt8>) throws(LevelDBReadError) {
        var cursor = LevelDBCursor(data)
        let sequence = LevelDBCursor.integer(try cursor.take(8), as: UInt64.self)
        let count = LevelDBCursor.integer(try cursor.take(4), as: UInt32.self)
        var index: UInt32 = 0
        while index < count {
            let type = try cursor.byte()
            guard type <= 1 else { throw .invalidData }
            let keySize = try cursor.varint()
            let key = try cursor.take(keySize)
            let size = type == 1 ? try cursor.varint() : 0
            let value = try cursor.take(size)
            consider(sequence &+ UInt64(index), key: key, value: value)
            index += 1
        }
    }
}
