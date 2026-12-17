import Darwin
import Foundation

/// Why reading a LevelDB folder's file stopped.
enum LevelDBReadError: Error, Equatable {
    /// A checksum, length, handle or entry that does not hold, or a limit passed.
    case invalidData
    /// The file is gone or now ends before its listed length: the writer compacted it away.
    case vanished
    /// Any other failure to open or read it.
    case unreadable
}

/// Random access to one table or log.
protocol LevelDBSource {
    /// The length now, which bounds every block.
    var length: Int64 { get }
    /// Exactly `count` bytes at `offset`; `vanished` when the file ends first.
    func read(at offset: Int64, count: Int) throws(LevelDBReadError) -> [UInt8]
}

/// A table or log opened read-only, without a lock and without following a symlink.
final class LevelDBFile: LevelDBSource {
    private let descriptor: Int32
    let length: Int64

    init(path: String) throws(LevelDBReadError) {
        let descriptor = open(path, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
        guard descriptor >= 0 else { throw errno == ENOENT ? .vanished : .unreadable }
        guard let stat = FileStat.fstat(descriptor), stat.isRegularFile else {
            close(descriptor)
            throw .unreadable
        }
        self.descriptor = descriptor
        length = stat.size
    }

    deinit {
        close(descriptor)
    }

    func read(at offset: Int64, count: Int) throws(LevelDBReadError) -> [UInt8] {
        guard offset >= 0, count >= 0 else { throw .invalidData }
        var bytes = [UInt8](repeating: 0, count: count)
        var failure: LevelDBReadError?
        bytes.withUnsafeMutableBytes { buffer in
            var done = 0
            while done < count, let base = buffer.baseAddress {
                let read = pread(descriptor, base + done, count - done, off_t(offset) + off_t(done))
                if read > 0 {
                    done += read
                } else if read == 0 {
                    failure = .vanished
                    return
                } else if errno != EINTR {
                    failure = .unreadable
                    return
                }
            }
        }
        if let failure { throw failure }
        return bytes
    }
}

/// A bounds-checked reader over a byte slice.
struct LevelDBCursor {
    private let bytes: ArraySlice<UInt8>
    private var position: Int

    init(_ bytes: ArraySlice<UInt8>) {
        self.bytes = bytes
        position = bytes.startIndex
    }

    var isEmpty: Bool { position >= bytes.endIndex }

    mutating func take(_ count: Int) throws(LevelDBReadError) -> ArraySlice<UInt8> {
        guard count >= 0, count <= bytes.endIndex - position else { throw .invalidData }
        defer { position += count }
        return bytes[position..<(position + count)]
    }

    mutating func byte() throws(LevelDBReadError) -> UInt8 {
        try take(1).first ?? 0
    }

    /// LevelDB's varint32, limited to 2^31 − 1.
    mutating func varint() throws(LevelDBReadError) -> Int {
        var result = 0
        var shift = 0
        while shift <= 28, position < bytes.endIndex {
            let byte = bytes[position]
            position += 1
            if shift == 28, byte > 7 { break }
            result |= Int(byte & 0x7F) << shift
            if byte < 0x80 { return result }
            shift += 7
        }
        throw .invalidData
    }

    /// A little-endian integer of a slice exactly its size.
    static func integer<T: FixedWidthInteger>(_ bytes: ArraySlice<UInt8>, as _: T.Type = T.self) -> T {
        var value: T = 0
        for (index, byte) in bytes.prefix(MemoryLayout<T>.size).enumerated() { value |= T(byte) << (8 * index) }
        return value
    }
}

/// The entries of one table block: keys share a prefix with the key before them, and the restart array ends the block.
struct LevelDBBlockEntries {
    /// A key's unshared part may not take its length past this.
    static let maxKey = 65536

    private var rest: LevelDBCursor
    private var key: [UInt8] = []
    private var length = 0

    init(_ block: [UInt8]) throws(LevelDBReadError) {
        guard block.count >= 4 else { throw .invalidData }
        let restarts = Int(Int32(bitPattern: LevelDBCursor.integer(block[(block.count - 4)...], as: UInt32.self)))
        guard restarts >= 0, restarts <= block.count / 4 - 1 else { throw .invalidData }
        rest = LevelDBCursor(block[..<(block.count - 4 * (restarts + 1))])
    }

    mutating func next() throws(LevelDBReadError) -> (key: ArraySlice<UInt8>, value: ArraySlice<UInt8>)? {
        guard !rest.isEmpty else { return nil }
        let shared = try rest.varint()
        let added = try rest.varint()
        let size = try rest.varint()
        guard shared <= length, added <= Self.maxKey - shared else { throw .invalidData }
        length = shared + added
        if key.count < length { key.append(contentsOf: repeatElement(0, count: length - key.count)) }
        let unshared = try rest.take(added)
        key.replaceSubrange(shared..<length, with: unshared)
        let value = try rest.take(size)
        return (key[..<length], value)
    }
}
