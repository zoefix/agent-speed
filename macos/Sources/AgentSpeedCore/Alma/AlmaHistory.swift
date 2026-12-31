/// Plans Alma's part of the daily history (METRICS 4.25 *History*, 8): one entry per database and UTC date, read again
/// only when its rows changed.
///
/// Not thread-safe: owned by `HistoryAnalyzer`.
final class AlmaHistoryPlanner {
    private struct DatabaseCache {
        var identity: [Int64]
        var stats: [String: AlmaDatabase.DateStats]
    }

    private var databases: [String: DatabaseCache] = [:]
    private(set) var discovered = 0

    /// The dates whose identity differs from the stored one (`isUnchanged` says), the databases in list order, their
    /// dates in order.
    func plan(roots: [String], isUnchanged: (String, Int64, Int64) -> Bool) -> [DevinHistoryEntry] {
        discovered = 0
        var planned: [DevinHistoryEntry] = []
        for (position, path) in AlmaPaths.databases(in: roots).enumerated() {
            guard let database = try? AlmaDatabase(path: path) else { continue }
            discovered += 1
            let fileID = AlmaSource.firstFileID &+ FileID(position)
            guard let entries = try? database.snapshot({ () throws -> [DevinHistoryEntry] in
                var identities: [String: (size: Int64, modified: Int64)] = [:]
                for (date, stats) in try stats(of: database) {
                    let identity = Self.identity(stats)
                    if !isUnchanged(path + "#" + date, identity.size, identity.modified) { identities[date] = identity }
                }
                guard !identities.isEmpty else { return [] }
                var records = try Self.records(of: database, on: Set(identities.keys))
                return identities.keys.sorted().map { date in
                    DevinHistoryEntry(key: path + "#" + date, records: records.removeValue(forKey: date) ?? [],
                                      size: identities[date]?.size ?? 0, modified: identities[date]?.modified ?? 0,
                                      fileID: fileID)
                }
            }) else { continue }
            planned += entries
        }
        return planned
    }

    /// The calls of these dates: an op with all its steps belongs to the date it started on, another row to its own.
    static func records(of database: AlmaDatabase, on dates: Set<String>) throws -> [String: [ResponseRecord]] {
        let providers = try database.providers()
        var records: [String: [ResponseRecord]] = [:]
        for op in try database.ops(.all) {
            guard let date = op.date, dates.contains(date), !providers.isOtherAgent(op.providerId) else { continue }
            let steps = try database.steps(ofOp: op.id)
            records[date, default: []] += steps.compactMap {
                AlmaCalls.record(of: $0, op: op, path: database.path, providers: providers)
            }
            if let rest = AlmaCalls.deletedSteps(of: op, steps: steps, path: database.path, providers: providers) {
                records[date, default: []].append(rest)
            }
        }
        for row in try database.auxRows(.all, on: dates) + database.usageRows(.all, on: dates) {
            guard let date = row.date, !providers.isOtherAgent(AlmaCalls.split(row.model).providerId),
                  let record = AlmaCalls.record(of: row, path: database.path, providers: providers) else { continue }
            records[date, default: []].append(record)
        }
        return records
    }

    /// The row counts, read again only when the database or its `-wal` changed.
    private func stats(of database: AlmaDatabase) throws -> [String: AlmaDatabase.DateStats] {
        let main = FileStat.lstat(database.path), wal = FileStat.lstat(database.path + "-wal")
        let device = main.map { Int64(bitPattern: $0.identity.device) }
        let inode = main.map { Int64(bitPattern: $0.identity.inode) }
        let identity = [device, inode, main?.size, main?.modifiedNs, wal?.size, wal?.modifiedNs].map { $0 ?? -1 }
        if let cached = databases[database.path], cached.identity == identity { return cached.stats }
        let stats = try database.dateStats()
        databases[database.path] = DatabaseCache(identity: identity, stats: stats)
        return stats
    }

    /// The number of rows as the size; all counts in one number.
    static func identity(_ stats: AlmaDatabase.DateStats) -> (size: Int64, modified: Int64) {
        let text = [stats.ops, stats.stepCount, stats.steps, stats.aux, stats.usage].map(String.init).joined(separator: "|")
        return (stats.rows, Int64(bitPattern: KeyHash.fnv1a(text)))
    }
}
