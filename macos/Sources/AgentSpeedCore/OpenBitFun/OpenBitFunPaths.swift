import Darwin
import Foundation

/// One root of OpenBitFun's location list (METRICS 2.1, 4.21).
enum OpenBitFunRoot: Hashable, Sendable {
    /// The automatic entry's ledger, `<U>/data/token_usage/records`.
    case ledger(String)
    /// The automatic entry's home `<H>`.
    case home(String)
    /// A user location: a folder looked up again at every rediscovery.
    case location(String)

    var path: String {
        switch self {
        case .ledger(let path), .home(let path), .location(let path): path
        }
    }

    /// The ledger and the home this root names now; either is nil when it names none.
    var resolved: (ledger: String?, home: String?) {
        switch self {
        case .ledger(let path): (OpenBitFunPaths.isDirectory(path) ? path : nil, nil)
        case .home(let path): (nil, OpenBitFunPaths.isDirectory(path) ? path : nil)
        case .location(let folder): OpenBitFunPaths.resolve(location: folder)
        }
    }

    /// What the editing rules compare (METRICS 2.1): a home is itself; a user data folder and its `data/token_usage`
    /// folder name one ledger; any other folder is itself. Resolved.
    var locationKey: String {
        switch self {
        case .ledger(let path), .home(let path):
            return LocationPaths.resolved(path)
        case .location(let folder):
            let (ledger, home) = OpenBitFunPaths.resolve(location: folder)
            if home == nil, let ledger { return LocationPaths.resolved(ledger) }
            return LocationPaths.resolved(folder)
        }
    }

    /// The folder Settings and the source row name for it.
    var displayFolder: String { path }
}

/// Where OpenBitFun keeps its usage ledger and its sessions (METRICS 2, 4.21).
enum OpenBitFunPaths {
    enum Platform: Sendable {
        case macos
        case linux
    }

    static let ledgerTail = "data/token_usage/records"
    /// The record files of OpenBitFun 1.0.7 and later, inside a ledger.
    static let recordFolder = "model-attempts"
    static let maxLedgerFileBytes = 64 << 20
    static let maxMetadataBytes = 16 << 20
    static let maxTurnBytes = 64 << 20

    // MARK: - Roots

    /// `<U>`: `$OPENBITFUN_USER_ROOT` when not blank (as it is), else `<config>/openbitfun`, with `<config>` macOS
    /// `~/Library/Application Support`, Linux `$XDG_CONFIG_HOME` when it is absolute, else `~/.config`.
    static func userFolder(environment: [String: String], home: String, platform: Platform = .macos) -> String {
        if let root = environment["OPENBITFUN_USER_ROOT"], !isBlank(root) { return root }
        let config: String
        switch platform {
        case .macos:
            config = (home as NSString).appendingPathComponent("Library/Application Support")
        case .linux:
            let xdg = environment["XDG_CONFIG_HOME"] ?? ""
            config = xdg.hasPrefix("/") ? xdg : (home as NSString).appendingPathComponent(".config")
        }
        return (config as NSString).appendingPathComponent("openbitfun")
    }

    /// The automatic entry's ledger and home, whether they exist or not.
    static func automatic(environment: [String: String], home: String,
                          platform: Platform = .macos) -> (ledger: String, home: String) {
        let ledger = (userFolder(environment: environment, home: home, platform: platform) as NSString)
            .appendingPathComponent(ledgerTail)
        let obfHome = environment["OPENBITFUN_HOME"].flatMap { isBlank($0) ? nil : $0 }
            ?? (home as NSString).appendingPathComponent(".openbitfun")
        return (ledger, obfHome)
    }

    static func automaticRoots(environment: [String: String], home: String) -> [OpenBitFunRoot] {
        let (ledger, obfHome) = automatic(environment: environment, home: home)
        return [.ledger(ledger), .home(obfHome)]
    }

    /// What a user location names: a ledger when `<folder>/data/token_usage/records` or `<folder>/records` is a folder
    /// (the first that is), a home when `<folder>/projects` is a folder.
    static func resolve(location folder: String) -> (ledger: String?, home: String?) {
        let ledger = [ledgerTail, "records"].lazy.map { (folder as NSString).appendingPathComponent($0) }.first(where: isDirectory)
        let home = isDirectory((folder as NSString).appendingPathComponent("projects")) ? folder : nil
        return (ledger, home)
    }

    /// The ledgers and homes of a list of roots, each once (resolved), in list order.
    static func roots(_ roots: [OpenBitFunRoot]) -> (ledgers: [String], homes: [String]) {
        var ledgers: [String] = [], homes: [String] = []
        var seenLedgers: Set<String> = [], seenHomes: Set<String> = []
        for root in roots {
            let (ledger, home) = root.resolved
            if let ledger, seenLedgers.insert(LocationPaths.resolved(ledger)).inserted { ledgers.append(ledger) }
            if let home, seenHomes.insert(LocationPaths.resolved(home)).inserted { homes.append(home) }
        }
        return (ledgers, homes)
    }

    // MARK: - Ledger files

    /// One date's files of a ledger in reading order: the record file before the projection.
    struct LedgerDate: Equatable, Sendable {
        var date: String
        var paths: [String]
    }

    /// A ledger's files by date (`YYYY-MM-DD.json` in `model-attempts` and in the ledger itself, regular files only;
    /// a `model-attempts` link is not followed, the ledger itself may be one).
    static func ledgerDates(_ ledger: String, isRegular: (String) -> Bool = isRegularFile) -> [LedgerDate] {
        var found: [(date: String, rank: Int, path: String)] = []
        let records = (ledger as NSString).appendingPathComponent(recordFolder)
        let folders = isPlainFolder(records) ? [records, ledger] : [ledger]
        for (rank, folder) in folders.enumerated() {
            for name in names(in: folder) {
                guard let date = dateKey(ofFileName: name) else { continue }
                let path = (folder as NSString).appendingPathComponent(name)
                if isRegular(path) { found.append((date, rank, path)) }
            }
        }
        found.sort { ($0.date, $0.rank) < ($1.date, $1.rank) }
        var dates: [LedgerDate] = []
        for file in found {
            if dates.last?.date == file.date {
                dates[dates.count - 1].paths.append(file.path)
            } else {
                dates.append(LedgerDate(date: file.date, paths: [file.path]))
            }
        }
        return dates
    }

    /// `D` of a name `D.json` with `D` = `YYYY-MM-DD` (ASCII digits); nil for any other name.
    static func dateKey(ofFileName name: String) -> String? {
        let bytes = Array(name.utf8)
        guard bytes.count == 15, bytes[4] == UInt8(ascii: "-"), bytes[7] == UInt8(ascii: "-"),
              name.hasSuffix(".json") else { return nil }
        for index in [0, 1, 2, 3, 5, 6, 8, 9] where !(UInt8(ascii: "0")...UInt8(ascii: "9")).contains(bytes[index]) {
            return nil
        }
        return String(name.prefix(10))
    }

    // MARK: - Sessions

    /// `<n>` of a turn file name `turn-<n>.json` (at least four decimal digits); nil for any other name.
    static func turnNumber(ofFileName name: String) -> Substring? {
        guard name.hasPrefix("turn-"), name.hasSuffix(".json") else { return nil }
        let digits = name.dropFirst(5).dropLast(5)
        guard digits.count >= 4, digits.utf8.allSatisfy({ (UInt8(ascii: "0")...UInt8(ascii: "9")).contains($0) }) else {
            return nil
        }
        return digits
    }

    /// Turn file names from the highest `<n>` down (equal numbers: the name ordinally later first).
    static func turnFilesDescending(_ names: [String]) -> [String] {
        let numbered = names.compactMap { name in turnNumber(ofFileName: name).map { (name, $0) } }
        return numbered.sorted { lhs, rhs in
            let left = lhs.1.drop(while: { $0 == "0" }), right = rhs.1.drop(while: { $0 == "0" })
            if left.count != right.count { return left.count > right.count }
            if left != right { return right.utf8.lexicographicallyPrecedes(left.utf8) }
            return rhs.0.utf8.lexicographicallyPrecedes(lhs.0.utf8)
        }.map(\.0)
    }

    /// The session folders of a home: `projects/<key>/sessions/<id>/` with a regular `metadata.json`, keys and ids in
    /// ordinal order; none of the folders below the home may be a symbolic link (METRICS 4.21 *Folders*).
    static func sessionCandidates(home: String) -> [(id: String, folder: String)] {
        let projects = (home as NSString).appendingPathComponent("projects")
        var candidates: [(String, String)] = []
        for key in ordinalSorted(folderNames(in: projects)) {
            let sessions = ((projects as NSString).appendingPathComponent(key) as NSString).appendingPathComponent("sessions")
            for id in ordinalSorted(folderNames(in: sessions)) {
                let folder = (sessions as NSString).appendingPathComponent(id)
                if isRegularFile(metadataPath(of: folder)) { candidates.append((id, folder)) }
            }
        }
        return candidates
    }

    /// The candidate folders of one session id in a home, keys in ordinal order.
    static func sessionCandidates(id: String, home: String) -> [String] {
        let projects = (home as NSString).appendingPathComponent("projects")
        return ordinalSorted(folderNames(in: projects)).compactMap { key in
            let sessions = ((projects as NSString).appendingPathComponent(key) as NSString).appendingPathComponent("sessions")
            let folder = (sessions as NSString).appendingPathComponent(id)
            return isPlainFolder(sessions) && isPlainFolder(folder) && isRegularFile(metadataPath(of: folder)) ? folder : nil
        }
    }

    static func metadataPath(of folder: String) -> String { (folder as NSString).appendingPathComponent("metadata.json") }
    static func turnsPath(of folder: String) -> String { (folder as NSString).appendingPathComponent("turns") }

    // MARK: - Files

    /// Not a string with visible text, Python's `str.strip()` (METRICS 4.9 *Blank*).
    static func isBlank(_ value: String) -> Bool { WorkBuddyLineExtractor.stripped(value).isEmpty }

    /// A folder, symbolic links followed (Python's `os.path.isdir`).
    static func isDirectory(_ path: String) -> Bool { FileStat.stat(path)?.isDirectory == true }

    /// A regular file, never a symbolic link.
    static func isRegularFile(_ path: String) -> Bool { FileStat.lstat(path)?.isRegularFile == true }

    static func ordinalSorted(_ names: [String]) -> [String] {
        names.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
    }

    /// The entries of a folder that are folders themselves; neither it nor they may be symbolic links.
    static func folderNames(in folder: String) -> [String] {
        guard isPlainFolder(folder) else { return [] }
        return names(in: folder).filter { isPlainFolder((folder as NSString).appendingPathComponent($0)) }
    }

    /// A folder that is not a symbolic link.
    static func isPlainFolder(_ path: String) -> Bool { FileStat.lstat(path)?.isDirectory == true }

    /// Every entry name of a folder; empty when it cannot be listed.
    static func names(in folder: String) -> [String] {
        guard let handle = opendir(folder) else { return [] }
        defer { closedir(handle) }
        var names: [String] = []
        while let entry = readdir(handle) {
            let name = withUnsafePointer(to: &entry.pointee.d_name) { pointer in
                pointer.withMemoryRebound(to: CChar.self, capacity: Int(entry.pointee.d_namlen) + 1) {
                    String(validatingCString: $0)
                }
            }
            if let name, name != ".", name != ".." { names.append(name) }
        }
        return names
    }

    /// A whole regular file of at most `limit` bytes, opened read-only without following a symbolic link and closed at
    /// once; nil when it is missing, larger or unreadable. `body` sees the bytes only during the call.
    static func withContents<Result>(of path: String, limit: Int,
                                     _ body: (UnsafeRawBufferPointer, FileStat) -> Result?) -> Result? {
        guard !path.hasSuffix(".lock") else { return nil }
        let descriptor = Darwin.open(path, O_RDONLY | O_NOFOLLOW | O_CLOEXEC | O_NONBLOCK)
        guard descriptor >= 0 else { return nil }
        defer { Darwin.close(descriptor) }
        guard let stat = FileStat.fstat(descriptor), stat.isRegularFile, stat.size <= Int64(limit) else { return nil }
        let capacity = Int(stat.size) + 1
        let buffer = UnsafeMutableRawBufferPointer.allocate(byteCount: capacity, alignment: 16)
        defer { buffer.deallocate() }
        var filled = 0
        while filled < capacity {
            let count = Darwin.pread(descriptor, buffer.baseAddress! + filled, capacity - filled, off_t(filled))
            if count < 0, errno == EINTR { continue }
            guard count > 0 else { break }
            filled += count
        }
        guard filled <= limit else { return nil }
        return body(UnsafeRawBufferPointer(rebasing: buffer[0..<filled]), stat)
    }
}
