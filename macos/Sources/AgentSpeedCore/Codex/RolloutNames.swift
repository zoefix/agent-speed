import Foundation

/// One name for every Codex rollout (METRICS 4.2 *Same file*): Orca links a rollout into several homes under one file
/// name. Only names found more than once are compared, by the identity of their files.
struct RolloutNames {
    /// The name in use of every other name of its file.
    private(set) var aliases: [String: String] = [:]
    /// The candidate paths of each Codex root as last seen.
    private var found: [[String]] = []
    /// Candidates that share a file name, in root order, then ordinal path order.
    private var groups: [[String]] = []

    /// `found`: the candidate paths of each root, in root order; empty with a single root, where nothing is compared.
    /// `isInUse`: the path is read under this name and was this file then. Such a name stays in use, else the first is.
    mutating func update(_ found: [[String]], isInUse: (String, FileIdentity) -> Bool) {
        if found != self.found {
            self.found = found
            groups = Self.sharedNames(found)
        }
        if !aliases.isEmpty { aliases = [:] }
        for group in groups {
            var files: [(path: String, identity: FileIdentity)] = []
            for path in group {
                if let identity = FileStat.lstat(path)?.identity, identity.inode != 0 { files.append((path, identity)) }
            }
            var owners: [FileIdentity: String] = [:]
            for file in files where owners[file.identity] == nil && isInUse(file.path, file.identity) {
                owners[file.identity] = file.path
            }
            for file in files {
                if let owner = owners[file.identity] {
                    if owner != file.path { aliases[file.path] = owner }
                } else {
                    owners[file.identity] = file.path
                }
            }
        }
    }

    /// `name`, found since the last update, names the file read under `path`.
    mutating func add(_ name: String, of path: String) {
        aliases[name] = path
    }

    static func fileName(_ path: String) -> Substring {
        guard let slash = path.utf8.lastIndex(of: UInt8(ascii: "/")) else { return path[...] }
        return path[path.utf8.index(after: slash)...]
    }

    private static func sharedNames(_ found: [[String]]) -> [[String]] {
        var seen: Set<Substring> = []
        var repeated: Set<Substring> = []
        for path in found.joined() {
            let name = fileName(path)
            if !seen.insert(name).inserted { repeated.insert(name) }
        }
        guard !repeated.isEmpty else { return [] }
        var groups: [Substring: [String]] = [:]
        for paths in found {
            let members = paths.filter { repeated.contains(fileName($0)) }
            for path in members.sorted(by: { $0.utf8.lexicographicallyPrecedes($1.utf8) })
            where groups[fileName(path)]?.contains(path) != true {
                groups[fileName(path), default: []].append(path)
            }
        }
        return groups.values.filter { $0.count > 1 }
    }
}
