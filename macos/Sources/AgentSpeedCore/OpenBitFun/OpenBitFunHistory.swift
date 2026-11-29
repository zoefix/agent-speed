import Foundation

/// One history entry of OpenBitFun (METRICS 4.21 *History*, 8): one ledger date, its record file and projection
/// together, with the responses of the records read first there.
struct OpenBitFunHistoryEntry: Sendable {
    /// The size and modification time (ms) of one file of the identity.
    struct Part: Equatable, Sendable {
        var path: String
        var size: Int64
        var modifiedMs: Int64
    }

    /// The entry's store key: `<ledger path>#<D>`.
    var key: String
    var records: [ResponseRecord]
    /// The identity: the date's files, and the `metadata.json` of every session folder its records name.
    var files: [Part]
    var sessions: [Part]
    var size: Int64
    var modified: Int64
    var fileID: FileID
}

/// Plans OpenBitFun's part of the daily history: reads the ledger dates whose identity changed since the store's, and
/// keeps each ledger file's session ids and each session folder's documents in memory so the next analysis of this
/// launch reads less.
///
/// Not thread-safe: owned by `HistoryAnalyzer`.
final class OpenBitFunHistoryPlanner {
    private var folders: [String: OpenBitFunSessionFolder] = [:]
    /// The session ids a ledger file names, by path, while it keeps its stat (nil: it does not parse).
    private var sessionIds: [String: (stat: FileStat, ids: Set<String>?)] = [:]
    private(set) var discovered = 0

    /// The entries whose identity differs from the stored one (`isUnchanged` says), ledgers in list order, dates in
    /// order. Responses are timed with every turn file they need and no waiting (METRICS 8).
    func plan(roots: [OpenBitFunRoot], isUnchanged: (String, Int64, Int64) -> Bool) -> [OpenBitFunHistoryEntry] {
        discovered = 0
        let (ledgers, homes) = OpenBitFunPaths.roots(roots)
        let index = sessionIndex(homes)
        var refreshed: Set<String> = []
        var planned: [OpenBitFunHistoryEntry] = []
        var seenFiles: Set<String> = []
        for (position, ledger) in ledgers.enumerated() {
            let fileID = OpenBitFunSource.firstFileID &+ FileID(position)
            for date in OpenBitFunPaths.ledgerDates(ledger) {
                discovered += date.paths.count
                seenFiles.formUnion(date.paths)
                var files: [OpenBitFunHistoryEntry.Part] = []
                var parsed: [String: OpenBitFunLedgerDocument] = [:]
                var named: Set<String> = []
                for path in date.paths {
                    guard let stat = FileStat.lstat(path) else { continue }
                    files.append(.init(path: path, size: stat.size, modifiedMs: stat.modifiedMs))
                    if let cached = sessionIds[path], cached.stat == stat {
                        named.formUnion(cached.ids ?? [])
                        continue
                    }
                    let document = OpenBitFunLedger.read(path)
                    sessionIds[path] = (stat, document?.sessionIds)
                    named.formUnion(document?.sessionIds ?? [])
                    if let document { parsed[path] = document }
                }
                let sessions = named.compactMap { index[$0] }.map(OpenBitFunPaths.metadataPath(of:))
                    .sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
                    .map { path in
                        let stat = FileStat.lstat(path)
                        return OpenBitFunHistoryEntry.Part(path: path, size: stat?.size ?? -1, modifiedMs: stat?.modifiedMs ?? -1)
                    }
                let key = ledger + "#" + date.date
                let (size, modified) = Self.identity(files: files, sessions: sessions)
                if isUnchanged(key, size, modified) { continue }
                var records: [ResponseRecord] = []
                var seen: Set<String> = []
                for path in date.paths {
                    guard let document = parsed[path] ?? OpenBitFunLedger.read(path) else { continue }
                    for record in document.records where seen.insert(record.key).inserted && !record.isEmpty {
                        let folder = index[record.sessionId]
                        let session = folder.map(sessionFolder)
                        if let session, refreshed.insert(session.folder).inserted { session.refresh() }
                        let timing = OpenBitFunTiming.evaluate(record, session: session, nowMs: nil)
                        records.append(OpenBitFunTiming.response(record, agentId: folder ?? ledger + "#" + record.sessionId,
                                                                 timing: timing))
                    }
                }
                planned.append(OpenBitFunHistoryEntry(key: key, records: records, files: files, sessions: sessions,
                                                      size: size, modified: modified, fileID: fileID))
            }
        }
        if sessionIds.count > seenFiles.count { sessionIds = sessionIds.filter { seenFiles.contains($0.key) } }
        let kept = Set(index.values)
        if folders.count > kept.count { folders = folders.filter { kept.contains($0.key) } }
        return planned
    }

    /// The identity in the store's two numbers: the files' total size, and a hash of every part.
    static func identity(files: [OpenBitFunHistoryEntry.Part],
                         sessions: [OpenBitFunHistoryEntry.Part]) -> (size: Int64, modified: Int64) {
        let text = (files + [OpenBitFunHistoryEntry.Part(path: "", size: 0, modifiedMs: 0)] + sessions)
            .map { "\($0.path)\u{0}\($0.size)\u{0}\($0.modifiedMs)" }.joined(separator: "\n")
        return (files.reduce(0) { $0 + $1.size }, Int64(bitPattern: KeyHash.fnv1a(text)))
    }

    /// Session id → folder over the homes in list order (METRICS 4.21 *Sessions*).
    private func sessionIndex(_ homes: [String]) -> [String: String] {
        var index: [String: String] = [:]
        for home in homes {
            for (id, folder) in OpenBitFunPaths.sessionCandidates(home: home) where index[id] == nil {
                if sessionFolder(folder).isSession(id) { index[id] = folder }
            }
        }
        return index
    }

    private func sessionFolder(_ folder: String) -> OpenBitFunSessionFolder {
        if let existing = folders[folder] { return existing }
        let created = OpenBitFunSessionFolder(folder: folder)
        folders[folder] = created
        return created
    }
}
