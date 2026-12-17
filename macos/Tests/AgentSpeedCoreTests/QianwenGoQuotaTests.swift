import Darwin
import Foundation
import Testing
@testable import AgentSpeedCore

/// Qianwen Go's points-account cache in Chromium local storage (QUOTAS 5.7).
struct QianwenGoQuotaTests {
    typealias F = QianwenFixture

    @Test(arguments: [true, false])
    func readsOnlyTheTwoKnownWindowsAndKeepsUnstartedWindowsWithoutAReset(wide: Bool) throws {
        let quota = try #require(QianwenGoQuota.parse(F.storage(F.body, wide: wide)[...]))
        #expect(quota.observedMs == F.now)
        #expect(quota.availablePoints == 12345)
        #expect(quota.windows == [QuotaWindow(kind: .fiveHour, usedPercent: 0, resetsAtMs: nil),
                                  QuotaWindow(kind: .sevenDay, usedPercent: 34, resetsAtMs: 1_795_500_000_000)])
        let snapshot = quota.snapshot(source: .claudeDesktop)
        #expect(snapshot.observedMs == F.now)
        #expect(snapshot.windows.map { $0.label() } == ["5h", "7d"])
    }

    @Test(arguments: [
        "{}",
        "not JSON",
        #"{"expireAt":1795000600000,"data":{"scopes":[{"scope":"5H","usedPercent":101}]}}"#,
        #"{"expireAt":1795000600000,"data":{"scopes":[{"scope":"5H","usedPercent":"34"}]}}"#,
        #"{"expireAt":600000,"data":{"scopes":[{"scope":"5H","usedPercent":1}]}}"#,
        #"{"expireAt":253402300800000,"data":{"scopes":[{"scope":"5H","usedPercent":1}]}}"#,
        #"{"expireAt":1795000600000.5,"data":{"scopes":[{"scope":"5H","usedPercent":1}]}}"#,
        #"{"expireAt":1795000600000,"data":[{"scopes":[{"scope":"5H","usedPercent":1}]}]}"#,
    ])
    func invalidDataDoesNotInventAQuota(body: String) {
        #expect(QianwenGoQuota.parse(F.storage(body)[...]) == nil)
        #expect(QianwenGoQuota.parse(F.storage(body, wide: false)[...]) == nil)
    }

    @Test func valuesAreTaggedLatin1OrStrictUtf16() throws {
        let latin = #"{"expireAt":1795000600000,"x":"café","data":{"totalBalance":-1,"scopes":[{"scope":"5H","usedPercent":7.5,"refreshAt":1795000001001}]}}"#
        let quota = try #require(QianwenGoQuota.parse(F.storage(latin, wide: false)[...]))
        #expect(quota.windows == [QuotaWindow(kind: .fiveHour, usedPercent: 7.5, resetsAtMs: 1_795_000_001_001)])
        #expect(quota.availablePoints == nil)
        let wide = F.storage(F.body)
        #expect(QianwenGoQuota.parse((wide + [0x20])[...]) == nil)
        #expect(QianwenGoQuota.parse(([0] + [0x00, 0xD8] + Array(wide.dropFirst()))[...]) == nil)
        #expect(QianwenGoQuota.parse(([2] + Array(wide.dropFirst()))[...]) == nil)
        #expect(QianwenGoQuota.parse([1][...]) == nil)
        #expect(QianwenGoQuota.parse(([1] + [UInt8](repeating: 0x20, count: QianwenGoQuota.maxValueBytes))[...]) == nil)
    }

    @Test func readsTheCompressedTableAndNewerLogWithoutLockingOrWriting() throws {
        let temp = try TempDirectory()
        let table = F.table(3, F.storage(F.body))
        let db = temp.file("000001.ldb")
        try Data(table).write(to: db)
        try temp.write("CURRENT", "MANIFEST-000004\n")
        try temp.write("MANIFEST-000004", "not a table")
        try temp.write("LOG", "")
        try temp.write("LOCK", "")
        let lock = open(temp.file("LOCK").path, O_RDWR)
        defer { close(lock) }
        #expect(flock(lock, LOCK_EX | LOCK_NB) == 0)
        let names = try FileManager.default.contentsOfDirectory(atPath: temp.path).sorted()

        let opened = LockedValue<[String]>([])
        var reader = QianwenGoQuotaReader(folder: temp.url)
        reader.openFile = { path throws(LevelDBReadError) in
            opened.value.append(URL(fileURLWithPath: path).lastPathComponent)
            return try LevelDBFile(path: path)
        }
        let first = reader.refresh()
        #expect(first)
        #expect(reader.quota?.availablePoints == 12345)
        let again = reader.refresh()
        #expect(!again)
        #expect(opened.value == ["000001.ldb"])

        let record = F.record(5, F.key, F.storage(F.body(points: "4321")))
        let log = F.record(4, F.key + "-not-ours", F.storage(F.body)) + record + record.prefix(9)
        try Data(log).write(to: temp.file("000002.log"))
        let writer = try FileHandle(forUpdating: temp.file("000002.log"))
        defer { try? writer.close() }
        let updated = reader.refresh()
        #expect(updated)
        #expect(reader.quota?.availablePoints == 4321)
        #expect(try Data(contentsOf: db) == Data(table))
        #expect(try FileManager.default.contentsOfDirectory(atPath: temp.path).sorted() == (names + ["000002.log"]).sorted())
        #expect(opened.value == ["000001.ldb", "000001.ldb", "000002.log"])

        // A partial tail is not followed in place: the writer rotates to a new log.
        try Data(F.record(7, F.key, nil)).write(to: temp.file("000003.log"))
        let deleted = reader.refresh()
        #expect(deleted)
        #expect(reader.quota == nil)
    }

    @Test func aForeignOriginOrCorruptRecordCannotReplaceTheBalance() throws {
        let temp = try TempDirectory()
        let log = temp.file("000001.log")
        var record = F.record(1, F.key, F.storage(F.body))
        let foreign = F.record(2, F.key.replacingOccurrences(of: "p.qianwen.com", with: "example.org"), nil)
        try Data(record + foreign).write(to: log)
        var reader = QianwenGoQuotaReader(folder: temp.url)
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)
        record[0] ^= 1
        try Data(record).write(to: log)
        reader.refresh()
        #expect(reader.quota == nil)
        try FileManager.default.removeItem(at: log)
        var bytes = F.table(1, F.storage(F.body))
        bytes[0] ^= 1
        try Data(bytes).write(to: temp.file("000002.ldb"))
        reader.refresh()
        #expect(reader.quota == nil)
    }

    @Test(arguments: [[0, 1], [0, 0], [1, 1], [1, 0]])
    func indexEntriesMustPointToIncreasingSeparateBlocks(order: [Int]) throws {
        let table = F.table([(F.internalKey(F.otherKey, 2), F.storage(F.body)), (F.internalKey(F.key, 3), F.storage(F.body))],
                            order: order)
        var cache = QianwenPointsCache()
        var failure: LevelDBReadError?
        do throws(LevelDBReadError) {
            try cache.readTable(MemorySource(table), length: Int64(table.count))
        } catch {
            failure = error
        }
        if order == [0, 1] {
            #expect(failure == nil)
            #expect(cache.quota?.availablePoints == 12345)
        } else {
            #expect(failure == .invalidData)
        }
    }

    @Test func aPollInflatesAtMost64MiBAcrossAllTables() throws {
        let temp = try TempDirectory()
        try Data(F.table(3, F.storage(F.body))).write(to: temp.file("000001.ldb"))
        let filler = Data(F.table([(F.internalKey(F.otherKey, 2), [UInt8](repeating: 0, count: (4 << 20) - 1024))]))
        for index in 2...16 { try filler.write(to: temp.file(String(format: "%06d.ldb", index))) }
        var reader = QianwenGoQuotaReader(folder: temp.url)
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)
        try filler.write(to: temp.file("000017.ldb"))
        try filler.write(to: temp.file("000018.ldb"))
        reader.refresh()
        #expect(reader.quota == nil)
    }

    @Test(arguments: [false, true])
    func aFileCompactedAwayDuringAPollKeepsTheLastQuota(truncated: Bool) throws {
        let temp = try TempDirectory()
        let compacted = temp.file("000002.ldb")
        try Data(F.table(3, F.storage(F.body))).write(to: temp.file("000001.ldb"))
        let compacting = LockedValue(false)
        var reader = QianwenGoQuotaReader(folder: temp.url)
        reader.openFile = { path throws(LevelDBReadError) in
            if compacting.value, path.hasSuffix("/000002.ldb") {
                if truncated {
                    try? Data([1, 2, 3]).write(to: URL(fileURLWithPath: path))
                } else {
                    try? FileManager.default.removeItem(atPath: path)
                }
            }
            return try LevelDBFile(path: path)
        }
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)

        try Data(F.table(4, F.storage(F.body(points: "4321")))).write(to: compacted)
        compacting.value = true
        let kept = reader.refresh()
        #expect(!kept)
        #expect(reader.quota?.availablePoints == 12345)

        compacting.value = false
        try Data(F.table(5, F.storage(F.body(points: "678")))).write(to: compacted)
        reader.refresh()
        #expect(reader.quota?.availablePoints == 678)
    }

    @Test func theHighestSequenceWinsAcrossAccountsAndADeletionInATableClears() throws {
        let otherAccount = F.key.replacingOccurrences(of: ":test:", with: ":second:")
        var cache = QianwenPointsCache()
        let log = F.log([F.batch(9, [(otherAccount, F.storage(F.body(points: "9"))), (F.key, F.storage(F.body(points: "10")))])])
        try cache.readLog(MemorySource(log), length: Int64(log.count))
        let older = F.table(5, F.storage(F.body(points: "5")))
        try cache.readTable(MemorySource(older), length: Int64(older.count))
        #expect(cache.quota?.availablePoints == 10)

        let deleted = F.table([(F.internalKey(otherAccount, 11, type: 0), F.storage(F.body))])
        try cache.readTable(MemorySource(deleted), length: Int64(deleted.count))
        #expect(cache.quota == nil)
    }

    @Test func fragmentedBatchesApplyOnlyWhenComplete() throws {
        let big = F.storage(#"{"pad":"\#(String(repeating: "x", count: 40_000))","# + F.body.dropFirst())
        #expect(F.storage(F.body).count < big.count)
        let log = F.log([F.batch(1, [(F.key, big)]), F.batch(2, [(F.key, F.storage(F.body(points: "2")))])])
        var cache = QianwenPointsCache()
        try cache.readLog(MemorySource(log), length: Int64(log.count))
        #expect(cache.quota?.availablePoints == 2)

        // The second batch is cut off inside its second block: only the first applies.
        let cut = F.log([F.batch(1, [(F.key, F.storage(F.body))]), F.batch(2, [(F.key, big)])])
        cache = QianwenPointsCache()
        try cache.readLog(MemorySource(cut), length: Int64(cut.count - 100))
        #expect(cache.quota?.availablePoints == 12345)
    }

    @Test func aBatchWhoseFirstFragmentIsEmptyStillApplies() throws {
        let filler = F.batch(1, [(F.otherKey, [])])
        let padding = QianwenPointsCache.logBlock - 14 - filler.count - 2
        let first = F.batch(1, [(F.otherKey, [UInt8](repeating: 1, count: padding))])
        #expect(first.count == QianwenPointsCache.logBlock - 14)
        let log = F.log([first, F.batch(2, [(F.key, F.storage(F.body))])])
        #expect(log[QianwenPointsCache.logBlock - 1] == 2)
        var cache = QianwenPointsCache()
        try cache.readLog(MemorySource(log), length: Int64(log.count))
        #expect(cache.quota?.availablePoints == 12345)
    }

    @Test func listsOnlyNumberedRegularTablesAndLogs() throws {
        let temp = try TempDirectory()
        let outside = try TempDirectory()
        try Data(F.table(3, F.storage(F.body))).write(to: temp.file("000003.ldb"))
        try Data(F.table(9, F.storage(F.body(points: "9")))).write(to: outside.file("000009.ldb"))
        try FileManager.default.createSymbolicLink(at: temp.file("000009.ldb"), withDestinationURL: outside.file("000009.ldb"))
        for name in ["LOCK", "CURRENT", "LOG", "LOG.old", "MANIFEST-000001", ".ldb", "12a.ldb", "000001.ldb.bak", "000004.LDB", "000006.sst"] {
            try Data(F.table(8, F.storage(F.body(points: "8")))).write(to: temp.file(name))
        }
        try FileManager.default.createDirectory(at: temp.file("000005.log"), withIntermediateDirectories: false)
        #expect(QianwenGoQuotaReader.list(temp.path)?.map(\.name) == ["000003.ldb"])
        var reader = QianwenGoQuotaReader(folder: temp.url)
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)
        #expect(QianwenGoQuotaReader.list(temp.file("missing").path) == nil)
        #expect(QianwenGoQuotaReader.defaultFolder(home: URL(fileURLWithPath: "/Users/someone")).path
                == "/Users/someone/Library/Application Support/Qianwen/Default/Local Storage/leveldb")
    }

    @Test func tooManyOrTooLargeFilesAreNotRead() throws {
        let temp = try TempDirectory()
        try Data(F.table(3, F.storage(F.body))).write(to: temp.file("000001.ldb"))
        var reader = QianwenGoQuotaReader(folder: temp.url)
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)

        try sparse(temp.file("000002.log"), size: QianwenGoQuotaReader.maxFileBytes + 1)
        reader.refresh()
        #expect(reader.quota == nil)
        try FileManager.default.removeItem(at: temp.file("000002.log"))
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)

        for index in 2...5 { try sparse(temp.file(String(format: "%06d.log", index)), size: 32 << 20) }
        reader.refresh()
        #expect(reader.quota == nil)
        for index in 2...5 { try FileManager.default.removeItem(at: temp.file(String(format: "%06d.log", index))) }

        for index in 2...QianwenGoQuotaReader.maxFiles { try Data().write(to: temp.file(String(format: "%06d.log", index))) }
        reader.refresh()
        #expect(reader.quota?.availablePoints == 12345)
        try Data().write(to: temp.file("999999.log"))
        reader.refresh()
        #expect(reader.quota == nil)
    }

    private func sparse(_ url: URL, size: Int64) throws {
        try Data().write(to: url)
        let handle = try FileHandle(forWritingTo: url)
        defer { try? handle.close() }
        try handle.truncate(atOffset: UInt64(size))
    }
}
