import Foundation

/// One root of MiniMax Code's location list (METRICS 2.1, 4.24).
enum MinimaxRoot: Hashable, Sendable {
    /// A data folder of the automatic entry: the runtime's folder or a profile folder.
    case dataFolder(String)
    /// A user location: a data folder, its `v2` folder or its `v2/sqlite` folder, looked up again at every rediscovery.
    case location(String)

    var path: String {
        switch self {
        case .dataFolder(let path), .location(let path): path
        }
    }

    /// The database this root names now, if it exists.
    var database: String? {
        switch self {
        case .dataFolder(let folder):
            let path = MinimaxPaths.database(ofDataFolder: folder)
            return MinimaxPaths.isRegularFile(path) ? path : nil
        case .location(let folder): return MinimaxPaths.database(ofLocation: folder)
        }
    }

    /// The database the root names for the editing rules (METRICS 2.1): the one that exists, else where the folder's
    /// layout keeps it, resolved.
    var locationKey: String {
        switch self {
        case .dataFolder(let folder): LocationPaths.resolved(MinimaxPaths.database(ofDataFolder: folder))
        case .location(let folder): LocationPaths.resolved(database ?? MinimaxPaths.expectedDatabase(ofLocation: folder))
        }
    }

    /// The folder Settings and the source row name for it.
    var displayFolder: String { path }
}

/// Where MiniMax Code keeps its runtime database (METRICS 4.24).
enum MinimaxPaths {
    static let databaseName = "runtime-state.sqlite"
    static let profilePrefix = ".minimax-"
    /// What a user location may be, in lookup order: a data folder, its `v2` folder, its `v2/sqlite` folder.
    static let locationTails = ["v2/sqlite/" + databaseName, "sqlite/" + databaseName, databaseName]

    /// The runtime's data folder: `$MINIMAX_DATA_DIR`, else `$MAVIS_DATA_DIR` (each trimmed, when not blank), else
    /// `~/.minimax`; then every profile folder `~/.minimax-<profile>` in ordinal order of names.
    static func automaticFolders(environment: [String: String], home: String) -> [String] {
        let first = trimmed(environment["MINIMAX_DATA_DIR"]) ?? trimmed(environment["MAVIS_DATA_DIR"])
            ?? (home as NSString).appendingPathComponent(".minimax")
        let names = (try? FileManager.default.contentsOfDirectory(atPath: home)) ?? []
        let profiles = names
            .filter { $0.hasPrefix(profilePrefix) && isProfile(String($0.dropFirst(profilePrefix.count))) }
            .sorted { $0.unicodeScalars.lexicographicallyPrecedes($1.unicodeScalars) }
            .map { (home as NSString).appendingPathComponent($0) }
        return [first] + profiles
    }

    static func automaticRoots(environment: [String: String], home: String) -> [MinimaxRoot] {
        automaticFolders(environment: environment, home: home).map(MinimaxRoot.dataFolder)
    }

    /// `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`, without `..` and not ending with `.`.
    static func isProfile(_ name: String) -> Bool {
        let bytes = Array(name.utf8)
        guard (1...64).contains(bytes.count), isAlphanumeric(bytes[0]),
              bytes.allSatisfy({ isAlphanumeric($0) || $0 == UInt8(ascii: ".") || $0 == UInt8(ascii: "_")
                  || $0 == UInt8(ascii: "-") }) else { return false }
        return !name.contains("..") && !name.hasSuffix(".")
    }

    static func database(ofDataFolder folder: String) -> String {
        (folder as NSString).appendingPathComponent(locationTails[0])
    }

    /// A user location's database: the first of its layouts that exists.
    static func database(ofLocation folder: String) -> String? {
        locationTails.lazy.map { (folder as NSString).appendingPathComponent($0) }.first(where: isRegularFile)
    }

    /// Where a folder without a database would keep it, by the folder's name.
    static func expectedDatabase(ofLocation folder: String) -> String {
        let tail = switch (folder as NSString).lastPathComponent {
        case "sqlite": locationTails[2]
        case "v2": locationTails[1]
        default: locationTails[0]
        }
        return (folder as NSString).appendingPathComponent(tail)
    }

    /// The databases a list of roots names now: each once (resolved), in list order.
    static func databases(_ roots: [MinimaxRoot]) -> [String] {
        var seen: Set<String> = []
        return roots.compactMap(\.database).filter { seen.insert(LocationPaths.resolved($0)).inserted }
    }

    /// A regular file, never a symbolic link.
    static func isRegularFile(_ path: String) -> Bool { FileStat.lstat(path)?.isRegularFile == true }

    /// A value without Python's surrounding whitespace; nil when nothing is left.
    static func trimmed(_ value: String?) -> String? {
        guard let value else { return nil }
        let scalars = value.unicodeScalars
        guard let first = scalars.firstIndex(where: { !JSONScanner.isPythonWhitespace($0.value) }),
              let last = scalars.lastIndex(where: { !JSONScanner.isPythonWhitespace($0.value) }) else { return nil }
        return String(scalars[first...last])
    }

    private static func isAlphanumeric(_ byte: UInt8) -> Bool {
        (UInt8(ascii: "a")...UInt8(ascii: "z")).contains(byte) || (UInt8(ascii: "A")...UInt8(ascii: "Z")).contains(byte)
            || (UInt8(ascii: "0")...UInt8(ascii: "9")).contains(byte)
    }
}
