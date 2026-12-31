import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Alma desktop (METRICS 4.25)")
struct AlmaTests {
    private let day: Int64 = 1_798_675_200_000
    private var folder: URL { Fixtures.root.appendingPathComponent("alma") }

    private struct Expected: Decodable {
        struct Call: Decodable {
            let key, model: String
            let startMs: Int64?
            let endMs: Int64
            let input, cachedInput, cacheWriteInput, output, reasoning: Int
        }
        let sinceMs: Int64
        let history, restart: [Call]
        let live: [[Call]]
    }

    private func check(_ records: [ResponseRecord], _ expected: [Expected.Call]) {
        #expect(records.map(\.key) == expected.map(\.key))
        for (record, want) in zip(records, expected) {
            #expect(record.source == .alma && record.model == want.model)
            #expect(record.startMs == want.startMs && record.endMs == want.endMs && record.firstMs == nil)
            #expect(record.usage == TokenUsage(input: want.input, cachedInput: want.cachedInput,
                                               cacheWriteInput: want.cacheWriteInput, output: want.output, reasoning: want.reasoning))
        }
    }

    @Test func fixturesAndIndependentCursors() throws {
        let data = try Data(contentsOf: Fixtures.root.appendingPathComponent("alma-expected.json"))
        let expected = try JSONDecoder().decode(Expected.self, from: data)
        var cursor = AlmaDatabase.Cursor()
        for (index, calls) in expected.live.enumerated() {
            let db = try AlmaDatabase(path: folder.appendingPathComponent("state-\(index).db").path)
            let batch = try db.read(sinceMs: expected.sinceMs, after: cursor)
            cursor = batch.cursor
            check(batch.rows.compactMap(\.record), calls)
            #expect(batch.rows.last?.running == (index < 2))
        }
        let db = try AlmaDatabase(path: folder.appendingPathComponent("chat_threads.db").path)
        check(try db.read().rows.compactMap(\.record), expected.history)
        check(try db.read(sinceMs: expected.sinceMs).rows.compactMap(\.record), expected.restart)
    }

    @Test func liveWALAndTerminalUpdate() throws {
        let tmp = try TempDirectory()
        let path = tmp.file("chat_threads.db").path
        try FileManager.default.copyItem(atPath: folder.appendingPathComponent("state-0.db").path, toPath: path)
        let source = AlmaSource(root: tmp.path, fileID: -1)
        var deduper = Deduper()
        let seed = source.seed(todayStartMs: day, deduper: &deduper)
        #expect(seed.upserts.count == 7 && seed.agents[path + "#main"]?.phase == .generating)
        #expect(seed.agents[path + "#main"]?.project == "Atlas")
        #expect(source.parentLinks[path + "#child"] == path + "#main")
        #expect(source.activeSessionCount(todayStartMs: day) == 1)
        #expect(!FileManager.default.fileExists(atPath: path + "-shm"))
        let writer = try SQLiteConnection(path: path, mode: .readWriteCreate)
        try writer.execute("PRAGMA wal_autocheckpoint=0")
        try writer.execute("""
            INSERT INTO agent_op_trace_steps VALUES
                ('answer','multi','call_llm',0,2900,'2026-12-31T00:00:04.900Z',100,40,50,10,2)
            """)
        try writer.execute("UPDATE agent_op_traces SET status='completed', ended_at='2026-12-31T00:00:04.901Z' WHERE id='multi'")
        let update = try #require(source.refreshIfChanged(deduper: &deduper))
        #expect(update.agents[path + "#main"]?.phase == .idle)
        #expect(update.upserts.map { $0.0.record.key } == ["alma:step:answer"])
        #expect(source.refresh(deduper: &deduper).upserts.isEmpty)
    }

    @Test func overlappingRootsAndUnsupportedSchema() throws {
        let tmp = try TempDirectory()
        let path = tmp.file("chat_threads.db").path
        try FileManager.default.copyItem(atPath: folder.appendingPathComponent("chat_threads.db").path, toPath: path)
        var deduper = Deduper()
        let sources = AlmaSourceSet(roots: [folder.path, path])
        sources.refreshAvailability()
        let update = sources.seed(todayStartMs: day, deduper: &deduper)
        #expect(update.upserts.count == 10)
        #expect(sources.activeSessionCount(todayStartMs: day) == 1)
        #expect(update.upserts.allSatisfy { $0.0.record.agentId.hasPrefix(folder.path + "/") })

        let old = tmp.file("old.db").path
        try SQLiteConnection(path: old, mode: .readWriteCreate).execute("CREATE TABLE unrelated(id INTEGER)")
        #expect(throws: SQLiteError.self) { try AlmaDatabase(path: old) }
        #expect(!FileManager.default.fileExists(atPath: old + "-wal"))
    }

    @Test func monitorAndHistory() throws {
        let config = MonitorConfiguration(enabledSources: [.alma], almaRoot: folder)
        let session = TranscriptSession(configuration: config)
        _ = session.seed(todayStartMs: day)
        let today = session.advance(nowMs: day + 6000, todayStartMs: day, emitsEvents: false).output.today
        #expect(today.requests == 10 && today.output == 260 && today.input == 680)
        #expect(session.almaLocation.available && session.sessionCounts(todayStartMs: day)[.alma] == 1)
        let analyzer = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        let first = try analyzer.run(configuration: config, options: options)
        #expect(first.sessionsAnalyzed == 3)
        #expect(analyzer.days(sources: [.alma]).map(\.totals.requests) == [2, 10])
        let second = try analyzer.run(configuration: config, options: options)
        #expect(second.sessionsAnalyzed == 0)
    }
}
