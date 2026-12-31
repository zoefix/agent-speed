import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Alma completed steps and OpenCodex timings")
struct AlmaTests {
    private static let now: Int64 = 1_767_225_610_000
    private static let midnight = now - 10_000
    private static let log = ".opencodex/usage.jsonl"
    private static let request = """
        {"requestId":"a","timestamp":1767225602000,"client":"unknown","model":"demo","status":200,"usageStatus":"reported",
        "durationMs":3000,"firstOutputMs":400,"usage":{"inputTokens":100,"outputTokens":30}}
        """.replacingOccurrences(of: "\n", with: "") + "\n"

    private final class Fixture {
        let home: TempDirectory
        let db: SQLiteConnection
        var configuration = MonitorConfiguration(enabledSources: Set(TranscriptFolder.alma.sources))

        init() throws {
            home = try TempDirectory()
            configuration.almaHome = home.url
            let url = try home.write("Library/Application Support/Alma/chat_threads.db", "")
            db = try SQLiteConnection(path: url.path, mode: .readWriteCreate)
            try db.execute("""
                PRAGMA journal_mode = WAL;
                CREATE TABLE chat_threads(id TEXT PRIMARY KEY, metadata TEXT);
                CREATE TABLE agent_op_traces(id TEXT PRIMARY KEY, thread_id TEXT, model TEXT, surface TEXT, status TEXT);
                CREATE TABLE agent_op_trace_steps(id TEXT PRIMARY KEY, op_id TEXT, thread_id TEXT, step_type TEXT,
                  finish_reason TEXT, created_at TEXT, duration_ms INTEGER, input_tokens INTEGER, output_tokens INTEGER,
                  cached_input_tokens INTEGER, cache_write_input_tokens INTEGER, reasoning_tokens INTEGER, provider_response_id TEXT);
                CREATE INDEX steps_time ON agent_op_trace_steps(created_at);
                CREATE TABLE aux_usage_records(id TEXT, thread_id TEXT, purpose TEXT, model TEXT, timestamp TEXT,
                  input_tokens INTEGER, output_tokens INTEGER, cached_input_tokens INTEGER, cache_write_input_tokens INTEGER,
                  reasoning_tokens INTEGER);
                INSERT INTO chat_threads VALUES ('s','{"sideChat":{}}'),('c',NULL);
                INSERT INTO agent_op_traces VALUES ('t','s','p:demo','chat','completed'),('u','c','p:local:small','chat','completed');
                INSERT INTO agent_op_trace_steps VALUES
                  ('1','t','s','call_tool','tool-calls','2026-01-01T00:00:09.000Z',7000,100,30,60,10,8,'r1'),
                  ('2','t','s','call_llm','stop','2026-01-01T00:00:10.000Z',1000,110,40,NULL,NULL,NULL,'r2'),
                  ('3','u','c','call_llm','stop','2026-01-01T00:00:09.500Z',500,10,5,0,0,0,NULL);
                INSERT INTO aux_usage_records VALUES
                  ('4',NULL,'tool','p:local:small','2026-01-01T00:00:09.500Z',20,7,4,0,1),
                  ('5','s','turn','p:demo','2026-01-01T00:00:10.000Z',210,70,60,10,8);
                """)
        }
    }

    @Test func dashboardAndIncrementalRead() throws {
        let fixture = try Fixture()
        let session = TranscriptSession(configuration: fixture.configuration, clock: { Self.now })
        _ = session.seed(todayStartMs: Self.midnight)
        func snapshot() -> SpeedSnapshot {
            let result = session.advance(nowMs: Self.now, todayStartMs: Self.midnight, emitsEvents: false)
            return SnapshotBuilder.running(result.output, context: SnapshotContext(session: session, todayStartMs: Self.midnight))
        }
        let initial = snapshot()
        let side = try #require(initial.sources.first { $0.kind == .almaSideChat })
        #expect(side.available && side.sessionCount == 1 && side.live.output > 0 && side.liveEstimated == .zero)
        #expect(side.today == TokenTotals(requests: 2, input: 210, cachedInput: 60, cacheWriteInput: 10, output: 70, reasoning: 8))
        #expect(initial.today.requests == 4 && initial.today.output == 82 && initial.generatingCount == 0)
        #expect(session.responses.first { $0.source == .alma }?.model == "local:small")
        #expect(session.responses.filter { $0.isMeasured }.count == 2)
        for _ in 0..<100 { _ = session.pollRecentFiles(nowMs: Self.now) }
        #expect(session.alma?.scans == 1)
        try fixture.db.execute("""
            BEGIN IMMEDIATE;
            INSERT INTO agent_op_trace_steps VALUES
              ('6','t','s','call_llm','stop','2026-01-01T00:00:10.000Z',700,5,2,0,0,0,'r6');
            """)
        _ = session.pollRecentFiles(nowMs: Self.now)
        #expect(snapshot().today == initial.today)
        try fixture.db.execute("COMMIT")
        _ = session.pollRecentFiles(nowMs: Self.now)
        #expect(snapshot().today.requests == 5 && snapshot().today.output == 84)
    }

    @Test func delayedProxyLineReplacesTimingOnly() throws {
        let fixture = try Fixture()
        fixture.configuration.enabledSources = [.almaSideChat]
        let session = TranscriptSession(configuration: fixture.configuration, clock: { Self.now })
        _ = session.seed(todayStartMs: Self.midnight)
        let line = Self.request
        try fixture.home.write(Self.log, "bad\n" + String(line.dropLast()))
        _ = session.pollRecentFiles(nowMs: Self.now)
        #expect(session.responses.count == 2 && session.responses.filter(\.isMeasured).count == 1)
        try fixture.home.append(Self.log, "\n" + line)
        _ = session.pollRecentFiles(nowMs: Self.now)
        let tool = try #require(session.responses.first { $0.usage.output == 30 })
        #expect(tool.startMs == Self.now - 8000 && tool.endMs == Self.now - 5000 && tool.firstMs == Self.now - 7600)
        #expect(session.alma?.scans == 1 && session.responses.count == 2)
        try fixture.home.append(Self.log, line.replacingOccurrences(of: "\"a\"", with: "\"b\""))
        _ = session.pollRecentFiles(nowMs: Self.now)
        #expect(session.responses.filter(\.isMeasured).count == 1, "ambiguous timing")
        let result = session.advance(nowMs: Self.now, todayStartMs: Self.midnight, emitsEvents: true)
        #expect(result.output.today.requests == 2 && result.output.today.output == 70)
        #expect(!result.events.contains { if case .responseCompleted = $0 { true } else { false } })
    }

    @Test func historyAndDisabledSources() throws {
        let fixture = try Fixture()
        let history = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        func run() throws -> Int { try history.run(configuration: fixture.configuration, options: options).sessionsAnalyzed }
        #expect(try run() == 3)
        #expect(try run() == 0)
        try fixture.home.write(Self.log, Self.request)
        #expect(try run() == 1)
        try fixture.db.execute("""
            INSERT INTO agent_op_trace_steps VALUES
              ('6','t','s','call_llm','stop','2026-01-01T00:30:00+01:00',NULL,5,2,NULL,NULL,NULL,NULL);
            """)
        #expect(try run() == 1)
        let days = history.days(sources: [.almaSideChat])
        #expect(days.map(\.day) == ["2025-12-31", "2026-01-01"])
        #expect(days.map(\.totals.output) == [2, 70])
        #expect(history.days(sources: [.almaTool]).first?.totals.output == 7)
        #expect(history.days(sources: [.alma]).first?.totals.output == 5)
        fixture.configuration.enabledSources = []
        #expect(try run() == 0)
        #expect(TranscriptSession(configuration: fixture.configuration).alma == nil)
    }

    @Test func invalidStepsDuplicatesAndUnrelatedProxyRows() throws {
        let fixture = try Fixture()
        fixture.configuration.enabledSources = [.almaSideChat]
        try fixture.db.execute("""
            UPDATE agent_op_traces SET status='aborted' WHERE id='t';
            INSERT INTO agent_op_trace_steps VALUES
              ('a','t','s','call_llm','error','2026-01-01T00:00:09Z',400,9,8,0,0,0,NULL),
              ('b','t','s','call_llm','abort','2026-01-01T00:00:09Z',400,9,8,0,0,0,NULL),
              ('c','t','s','call_llm','stop','invalid',400,9,8,0,0,0,NULL),
              ('d','t','s','call_llm','stop','2026-01-01T00:00:09Z',400,NULL,8,0,0,0,NULL),
              ('e','t','s','call_llm','stop','2026-01-01T00:00:10Z',1000,110,40,0,0,0,'r2');
            """)
        let lines = [("unknown","codex"),("unknown","herdr"),("200","500"),("reported","missing"),
                     ("demo","other"),("100,","101,"),("1767225602","1767225002")]
        try fixture.home.write(Self.log, lines.map { Self.request.replacingOccurrences(of: $0, with: $1) }.joined())
        let reader = try #require(AlmaSource(fixture.configuration, live: false))
        reader.refresh(since: nil)
        #expect(reader.records.count == 2, "successful steps survive a later abort")
        #expect(reader.records.filter(\.isMeasured).count == 1)
    }

    @Test func proxyDoesNotClaimTwoStepsOrFollowCustomLocations() throws {
        let fixture = try Fixture()
        try fixture.home.write(Self.log, Self.request)
        let folder = fixture.home.file("Library/Application Support/Alma")
        fixture.configuration.locations[.alma] = [.path(folder.path)]
        let custom = try #require(AlmaSource(fixture.configuration, live: false))
        custom.refresh(since: nil)
        #expect(custom.records.filter(\.isMeasured).count == 2)
        fixture.configuration.locations[.alma] = [.automatic, .path(folder.path)]
        let reader = try #require(AlmaSource(fixture.configuration, live: false))
        reader.refresh(since: nil)
        #expect(reader.records.count == 4 && reader.records.filter(\.isMeasured).count == 3)
        try fixture.db.execute("""
            INSERT INTO agent_op_trace_steps VALUES
              ('7','t','s','call_tool','tool-calls','2026-01-01T00:00:08.000Z',6000,100,30,60,10,8,'r7');
            """)
        reader.refresh(since: nil)
        #expect(reader.records.count == 5 && reader.records.filter(\.isMeasured).count == 2)
    }

    @Test func proxyRotationAndLargeUnrelatedLog() throws {
        let fixture = try Fixture()
        let line = Self.request.replacingOccurrences(of: "unknown", with: "codex")
        try fixture.home.write(Self.log, String(repeating: line, count: 10_000) + Self.request)
        let reader = try #require(AlmaSource(fixture.configuration, live: true))
        reader.refresh(since: Self.midnight)
        #expect(reader.records.count == 4 && reader.records.filter(\.isMeasured).count == 3)
        try fixture.home.write(Self.log, line)
        reader.refresh(since: Self.midnight)
        #expect(reader.records.count == 4 && reader.records.filter(\.isMeasured).count == 2)
        #expect(reader.scans == 1)
    }

    @Test func lateResponseIdAndCopiesKeepOneStep() throws {
        let fixture = try Fixture()
        let session = TranscriptSession(configuration: fixture.configuration, clock: { Self.now })
        _ = session.seed(todayStartMs: Self.midnight)
        func today() -> TokenTotals {
            _ = session.pollRecentFiles(nowMs: Self.now)
            return session.advance(nowMs: Self.now, todayStartMs: Self.midnight, emitsEvents: false).output.today
        }
        let initial = today()
        try fixture.db.execute("UPDATE agent_op_trace_steps SET provider_response_id='late' WHERE id='3'")
        #expect(today() == initial)
        try fixture.db.execute("""
            INSERT INTO agent_op_trace_steps VALUES
              ('copy','u','c','call_llm','stop','2026-01-01T00:00:09.500Z',500,10,5,0,0,0,NULL);
            """)
        #expect(today().requests == 5)
        try fixture.db.execute("UPDATE agent_op_trace_steps SET provider_response_id='late' WHERE id='copy'")
        #expect(today() == initial)
        #expect(session.responses.filter { $0.source == .alma }.map(\.key) == ["alma:step:3"])
    }

    @Test func disabledSiblingStillMakesTimingAmbiguous() throws {
        let fixture = try Fixture()
        fixture.configuration.enabledSources = [.almaSideChat]
        try fixture.home.write(Self.log, Self.request)
        try fixture.db.execute("""
            INSERT INTO agent_op_trace_steps VALUES
              ('7','u','c','call_tool','tool-calls','2026-01-01T00:00:08.000Z',6000,100,30,60,10,8,'r7');
            UPDATE agent_op_traces SET model='p:demo' WHERE id='u';
            """)
        let reader = try #require(AlmaSource(fixture.configuration, live: false))
        reader.refresh(since: nil)
        #expect(reader.records.count == 2 && reader.records.filter(\.isMeasured).count == 1)
    }

    @Test func missingToolColumnKeepsChatsAndRecovers() throws {
        let fixture = try Fixture()
        try fixture.db.execute("ALTER TABLE aux_usage_records RENAME COLUMN purpose TO legacy")
        let reader = try #require(AlmaSource(fixture.configuration, live: false))
        reader.refresh(since: nil)
        #expect(reader.records.count == 3 && reader.unreadable == 1)
        try fixture.db.execute("ALTER TABLE aux_usage_records RENAME COLUMN legacy TO purpose")
        reader.refresh(since: nil)
        #expect(reader.records.count == 4 && reader.unreadable == 0)
    }

    @Test func crowdedSignatureIsNotTimingEvidence() throws {
        let fixture = try Fixture()
        let lines = (0..<10_000).map { Self.request.replacingOccurrences(of: "\"a\"", with: "\"id-\($0)\"") }
        try fixture.home.write(Self.log, lines.joined())
        let reader = try #require(AlmaSource(fixture.configuration, live: false))
        reader.refresh(since: nil)
        #expect(reader.records.count == 4 && reader.records.filter(\.isMeasured).count == 2)
        var moved = fixture.configuration
        moved.locations[.alma] = [.path(fixture.home.path)]
        #expect(moved.requiresRescan(comparedTo: fixture.configuration))
    }

    @Test func crossThreadDeduplicationSurvivesHistoryReopen() throws {
        let fixture = try Fixture()
        let path = fixture.home.file("history.sqlite").path
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        func read() throws -> Int {
            let analyzer = try HistoryAnalyzer(database: HistoryDatabase(path: path))
            _ = try analyzer.run(configuration: fixture.configuration, options: options)
            return analyzer.days(sources: [.almaSideChat]).first?.totals.requests ?? 0
        }
        try fixture.db.execute("""
            INSERT INTO chat_threads VALUES ('other','{"sideChat":{}}');
            INSERT INTO agent_op_traces VALUES ('v','other','p:demo','chat','completed');
            INSERT INTO agent_op_trace_steps VALUES
              ('copy','v','other','call_llm','stop','2026-01-01T00:00:10.000Z',1000,110,40,NULL,NULL,NULL,NULL);
            """)
        #expect(try read() == 3)
        try fixture.db.execute("UPDATE agent_op_trace_steps SET provider_response_id='r2' WHERE id='copy'")
        #expect(try read() == 2)
        #expect(try read() == 2)
        fixture.db.close()
        try FileManager.default.moveItem(at: fixture.home.file("Library/Application Support/Alma/chat_threads.db"),
                                         to: fixture.home.file("offline.db"))
        #expect(try read() == 2)
    }

    @Test func writerLockDefersNewTimingUntilSnapshotRecovers() throws {
        let fixture = try Fixture()
        try fixture.db.execute("PRAGMA journal_mode=DELETE")
        let reader = try #require(AlmaSource(fixture.configuration, live: false))
        reader.refresh(since: nil)
        try fixture.db.execute("""
            UPDATE agent_op_traces SET status='running' WHERE id='t';
            BEGIN EXCLUSIVE;
            """)
        try fixture.home.write(Self.log, Self.request)
        reader.refresh(since: nil)
        #expect(reader.unreadable == 1 && reader.records.filter(\.isMeasured).count == 2)
        try fixture.db.execute("COMMIT")
        reader.refresh(since: nil)
        #expect(reader.unreadable == 0 && reader.records.filter(\.isMeasured).count == 3)
    }
}
