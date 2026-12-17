import Darwin
import Foundation

/// Qianwen Go's points-account cache (QUOTAS 5.7) in the app's Chromium local storage. The folder is never opened as a
/// database, which would take the app's lock and could create files: only numbered tables and logs are read, and only
/// when the listing changed. The caller sets the cadence.
public struct QianwenGoQuotaReader: Sendable {
    static let maxFiles = 128
    static let maxFileBytes: Int64 = 32 << 20
    static let maxTotalBytes: Int64 = 128 << 20

    struct ListedFile: Equatable, Sendable {
        var name: String
        var size: Int64
        var modifiedNs: Int64
    }

    let folder: URL
    /// Opens a listed file; tests change a file between the listing and the read.
    var openFile: @Sendable (String) throws(LevelDBReadError) -> any LevelDBSource = { path throws(LevelDBReadError) in
        try LevelDBFile(path: path)
    }
    private var files: [ListedFile]?
    private(set) var quota: QianwenGoQuota?

    public init(folder: URL) {
        self.folder = folder
    }

    /// The windows with the available points, as the quota lines show them (QUOTAS 2, 9.11).
    public var snapshot: QuotaSnapshot? {
        quota.map { QuotaSnapshot(source: .qianwenGo, observedMs: $0.observedMs, windows: $0.windows,
                                  availablePoints: $0.availablePoints) }
    }

    /// `~/Library/Application Support/Qianwen/Default/Local Storage/leveldb`: on macOS Chromium's user data folder has no
    /// `User Data` level.
    public static func defaultFolder(home: URL) -> URL {
        home.appendingPathComponent("Library/Application Support/Qianwen/Default/Local Storage/leveldb", isDirectory: true)
    }

    /// Forgets the value and the listing.
    public mutating func reset() {
        files = nil
        quota = nil
    }

    /// Lists the folder and reads it again when a file was added, removed or changed. True when the quota changed.
    @discardableResult
    public mutating func refresh() -> Bool {
        let previous = quota
        poll()
        return quota != previous
    }

    private mutating func poll() {
        guard let listed = Self.list(folder.path), listed.count <= Self.maxFiles,
              listed.allSatisfy({ $0.size <= Self.maxFileBytes }),
              listed.reduce(0, { $0 + $1.size }) <= Self.maxTotalBytes else {
            reset()
            return
        }
        guard listed != files else { return }
        var cache = QianwenPointsCache()
        do throws(LevelDBReadError) {
            for file in listed {
                let source = try openFile(folder.appendingPathComponent(file.name).path)
                if file.name.hasSuffix(".log") {
                    try cache.readLog(source, length: file.size)
                } else {
                    try cache.readTable(source, length: file.size)
                }
            }
            files = listed
            quota = cache.quota
        } catch .vanished {
            // Compacted away after the listing: keep the last value and list again next time.
            files = nil
        } catch {
            // Corruption, rotation or a changed format: try again next time. Keys and values are never logged.
            reset()
        }
    }

    /// The regular files named `<digits>.ldb` or `<digits>.log` (QUOTAS 9.11), by name; nil when the folder cannot be
    /// listed. Listing stops one file past the limit.
    static func list(_ folder: String) -> [ListedFile]? {
        guard let directory = opendir(folder) else { return nil }
        defer { closedir(directory) }
        let descriptor = dirfd(directory)
        var files: [ListedFile] = []
        while files.count <= maxFiles, let entry = readdir(directory) {
            let name = withUnsafeBytes(of: entry.pointee.d_name) { raw in
                String(decoding: raw.prefix(Int(entry.pointee.d_namlen)), as: UTF8.self)
            }
            guard isNumbered(name) else { continue }
            var info = stat()
            guard fstatat(descriptor, name, &info, AT_SYMLINK_NOFOLLOW) == 0, info.st_mode & S_IFMT == S_IFREG else { continue }
            files.append(ListedFile(name: name, size: Int64(info.st_size),
                                    modifiedNs: Int64(info.st_mtimespec.tv_sec) * 1_000_000_000 + Int64(info.st_mtimespec.tv_nsec)))
        }
        return files.sorted { $0.name.utf8.lexicographicallyPrecedes($1.name.utf8) }
    }

    /// Never LOCK, CURRENT, LOG or a MANIFEST.
    static func isNumbered(_ name: String) -> Bool {
        let bytes = Array(name.utf8)
        guard let dot = bytes.lastIndex(of: UInt8(ascii: ".")), dot > 0,
              bytes[..<dot].allSatisfy({ (UInt8(ascii: "0")...UInt8(ascii: "9")).contains($0) }) else { return false }
        return ["ldb", "log"].contains(String(decoding: bytes[(dot + 1)...], as: UTF8.self))
    }
}
