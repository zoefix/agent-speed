import Foundation
import Testing
@testable import AgentSpeedCore

/// Alma's rules one by one (METRICS 4.25): reading through the WAL, a locked and a replaced database, links, the
/// monitor's totals, the history and the location list.
@Suite("Alma")
struct AlmaSourceTests {
    /// A chat database written the way Alma does: WAL mode, never checkpointed while the writer is open.
    final class ChatDatabase {
        static let counts = """
            input_tokens INTEGER NOT NULL DEFAULT 0, output_tokens INTEGER NOT NULL DEFAULT 0,
            cached_input_tokens INTEGER NOT NULL DEFAULT 0, cache_write_input_tokens INTEGER NOT NULL DEFAULT 0,
            reasoning_tokens INTEGER NOT NULL DEFAULT 0
            """
        let path: String
        private let connection: SQLiteConnection

        init(_ path: String, wal: Bool = true) throws {
            self.path = path
            try FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent,
                                                    withIntermediateDirectories: true)
            connection = try SQLiteConnection(path: path, mode: .readWriteCreate)
            if wal {
                try connection.execute("PRAGMA journal_mode = WAL")
                try connection.execute("PRAGMA wal_autocheckpoint = 0")
            }
            try connection.execute("""
                CREATE TABLE agent_op_traces (id TEXT PRIMARY KEY, message_id TEXT NOT NULL, thread_id TEXT NOT NULL,
                    surface TEXT NOT NULL DEFAULT 'chat', model TEXT, provider_id TEXT, status TEXT NOT NULL DEFAULT 'running',
                    step_count INTEGER NOT NULL DEFAULT 0, \(Self.counts), started_at TEXT NOT NULL, ended_at TEXT,
                    updated_at TEXT NOT NULL);
                CREATE TABLE agent_op_trace_steps (id TEXT PRIMARY KEY, op_id TEXT NOT NULL, step_type TEXT NOT NULL,
                    \(Self.counts), duration_ms INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
                CREATE TABLE aux_usage_records (id TEXT PRIMARY KEY, purpose TEXT NOT NULL, model TEXT, thread_id TEXT,
                    \(Self.counts), timestamp TEXT NOT NULL);
                CREATE TABLE usage_records (id TEXT PRIMARY KEY, message_id TEXT NOT NULL, thread_id TEXT NOT NULL, model TEXT,
                    \(Self.counts), timestamp TEXT NOT NULL, created_at TEXT NOT NULL);
                CREATE TABLE providers (id TEXT PRIMARY KEY, type TEXT NOT NULL, api_key TEXT NOT NULL);
                CREATE TABLE workspaces (id TEXT PRIMARY KEY, path TEXT NOT NULL, is_temporary INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE chat_threads (id TEXT PRIMARY KEY, title TEXT NOT NULL, metadata TEXT, workspace_id TEXT);
                INSERT INTO providers VALUES ('p1', 'anthropic', '(never read)'), ('p2', 'acp', '(never read)');
                INSERT INTO workspaces(id, path) VALUES ('w1', '/w/atlas');
                """)
        }

        static func time(_ ms: Int64) -> String {
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            return formatter.string(from: Date(timeIntervalSince1970: Double(ms) / 1000))
        }

        private func run(_ sql: String, _ values: [Any?]) throws {
            let statement = try connection.prepare(sql)
            for (index, value) in values.enumerated() {
                let position = Int32(index + 1)
                switch value {
                case let text as String: statement.bind(position, text)
                case let number as Int64: statement.bind(position, number)
                case let number as Int: statement.bind(position, number)
                default: statement.bind(position, nil as String?)
                }
            }
            try statement.run()
        }

        func execute(_ sql: String) throws { try connection.execute(sql) }

        func thread(_ id: String, metadata: String = "{}") throws {
            try run("INSERT INTO chat_threads VALUES (?1, '(title, never read)', ?2, 'w1')", [id, metadata])
        }

        func op(_ message: String, thread: String, at time: Int64, surface: String = "chat", model: String = "p1:claude-opus-5-6",
                provider: String = "p1") throws {
            try run("""
                INSERT INTO agent_op_traces(id, message_id, thread_id, surface, model, provider_id, started_at, updated_at)
                VALUES ('op_' || ?1, ?1, ?2, ?3, ?4, ?5, ?6, ?6)
                """, [message, thread, surface, model, provider, Self.time(time)])
        }

        func step(_ message: String, _ number: Int, at time: Int64, type: String = "call_llm", input: Int = 1000,
                  output: Int = 100, duration: Int = 2000) throws {
            try run("""
                INSERT INTO agent_op_trace_steps(id, op_id, step_type, input_tokens, output_tokens, duration_ms, created_at)
                VALUES ('op_' || ?1 || '__' || ?2, 'op_' || ?1, ?3, ?4, ?5, ?6, ?7)
                """, [message, number, type, input, output, duration, Self.time(time)])
            try run("""
                UPDATE agent_op_traces SET step_count = step_count + 1, input_tokens = input_tokens + ?2,
                    output_tokens = output_tokens + ?3, updated_at = ?4 WHERE id = 'op_' || ?1
                """, [message, input, output, Self.time(time)])
        }

        func end(_ message: String, _ status: String, at time: Int64) throws {
            try run("UPDATE agent_op_traces SET status = ?2, ended_at = ?3, updated_at = ?3 WHERE id = 'op_' || ?1",
                    [message, status, Self.time(time)])
        }

        func usage(_ message: String, thread: String, at time: Int64, input: Int, output: Int) throws {
            try run("""
                INSERT INTO usage_records(id, message_id, thread_id, model, input_tokens, output_tokens, timestamp, created_at)
                VALUES ('usage_' || ?1, ?1, ?2, 'p1:claude-opus-5-6', ?3, ?4, ?5, ?5)
                """, [message, thread, input, output, Self.time(time)])
        }

        func aux(_ id: String, purpose: String = "tool", thread: String? = nil, at time: Int64, input: Int, output: Int) throws {
            try run("""
                INSERT INTO aux_usage_records(id, purpose, model, thread_id, input_tokens, output_tokens, timestamp)
                VALUES (?1, ?2, 'p1:claude-haiku-5-5', ?3, ?4, ?5, ?6)
                """, [id, purpose, thread, input, output, Self.time(time)])
        }

        func close() { connection.close() }
    }

    static let dayStart: Int64 = 1_798_502_400_000
    static let t0 = dayStart + 3_600_000

    static func keys(_ update: DevinSource.Update) -> [String] { update.upserts.map(\.upsert.record.key) }

    // MARK: - Live reading

    @Test func rowsThatOnlyTheWalHoldsAreRead() throws {
        let home = try TempDirectory()
        let database = try ChatDatabase(home.file("alma/chat_threads.db").path)
        defer { database.close() }
        try database.thread("th")
        try database.op("m1", thread: "th", at: Self.t0)
        try database.step("m1", 1, at: Self.t0 + 2000)
        #expect((FileStat.lstat(database.path + "-wal")?.size ?? 0) > 0, "the rows are in the -wal only")
        let source = AlmaSource(roots: [home.file("alma").path])
        var deduper = Deduper()
        let seeded = source.seed(todayStartMs: Self.dayStart, deduper: &deduper)
        #expect(Self.keys(seeded) == ["alma:op_m1__1"])
        let record = try #require(seeded.upserts.first?.upsert.record)
        #expect(record.startMs == Self.t0 && record.endMs == Self.t0 + 2000 && record.isMeasured)
        #expect(record.model == "claude-opus-5-6" && record.provider == "anthropic")
        let id = database.path + "#th"
        #expect(source.agentStates[id]?.phase == .idle && source.agentStates[id]?.project == "atlas")
        try database.op("m2", thread: "th", at: Self.t0 + 10_000)
        try database.step("m2", 1, at: Self.t0 + 13_000, type: "call_tool", duration: 3000)
        let live = source.poll(deduper: &deduper)
        #expect(Self.keys(live) == ["alma:op_m2__1"] && live.upserts.allSatisfy { !$0.seeded && $0.upsert.isCompletion })
        let tools = try #require(live.upserts.first?.upsert.record)
        #expect(tools.startMs == nil && !tools.isMeasured, "the tools ran inside the step: tokens, no speed")
        #expect(source.agentStates[id]?.phase == .generating && source.agentStates[id]?.inFlightStartMs == Self.t0 + 13_000)
        #expect(source.poll(deduper: &deduper).isEmpty, "nothing changed: nothing is read")
    }

    @Test func aTurnThatEndsWithoutAStepIsReadAgain() throws {
        let home = try TempDirectory()
        let database = try ChatDatabase(home.file("alma/chat_threads.db").path)
        defer { database.close() }
        try database.op("m1", thread: "th", at: Self.t0)
        let source = AlmaSource(roots: [home.file("alma").path])
        var deduper = Deduper()
        _ = source.seed(todayStartMs: Self.dayStart, deduper: &deduper)
        let id = database.path + "#th"
        #expect(source.agentStates[id]?.phase == .generating)
        #expect(source.agentStates[id]?.project == "Alma", "a deleted thread has no project")
        try database.end("m1", "aborted", at: Self.t0 + 4000)
        #expect(source.poll(deduper: &deduper).upserts.isEmpty)
        #expect(source.agentStates[id]?.phase == .idle && source.agentStates[id]?.lastLineMs == Self.t0 + 4000)
    }

    @Test func aLockedDatabaseIsTriedAgain() throws {
        let home = try TempDirectory()
        let database = try ChatDatabase(home.file("alma/chat_threads.db").path, wal: false)
        defer { database.close() }
        try database.op("m1", thread: "th", at: Self.t0)
        try database.step("m1", 1, at: Self.t0 + 2000)
        try database.execute("BEGIN EXCLUSIVE")
        let source = AlmaSource(roots: [home.file("alma").path])
        var deduper = Deduper()
        #expect(source.seed(todayStartMs: Self.dayStart, deduper: &deduper).upserts.isEmpty)
        #expect(source.unreadableCount == 1 && !source.hasUnsupported && source.detected)
        try database.execute("COMMIT")
        #expect(Self.keys(source.poll(deduper: &deduper)) == ["alma:op_m1__1"], "read as soon as the lock is gone")
        #expect(source.unreadableCount == 0)
    }

    @Test func aReplacedDatabaseIsReadAgain() throws {
        let home = try TempDirectory()
        let path = home.file("alma/chat_threads.db").path
        let first = try ChatDatabase(path, wal: false)
        try first.op("m1", thread: "old", at: Self.t0)
        try first.step("m1", 1, at: Self.t0 + 2000)
        first.close()
        let source = AlmaSource(roots: [home.file("alma").path])
        var deduper = Deduper()
        _ = source.seed(todayStartMs: Self.dayStart, deduper: &deduper)
        let second = try ChatDatabase(home.file("other/chat_threads.db").path, wal: false)
        try second.op("m1", thread: "new", at: Self.t0)
        try second.step("m1", 1, at: Self.t0 + 2000)
        try second.step("m1", 2, at: Self.t0 + 5000)
        second.close()
        try FileManager.default.removeItem(atPath: path)
        try FileManager.default.moveItem(atPath: second.path, toPath: path)
        let update = source.poll(deduper: &deduper)
        #expect(update.removedAgents == [path + "#old"] && Set(source.agentStates.keys) == [path + "#new"])
        #expect(Self.keys(update) == ["alma:op_m1__1", "alma:op_m1__2"])
        #expect(update.upserts.map(\.upsert.isCompletion) == [false, true], "a call counted before is only updated")
        #expect(update.upserts.allSatisfy { $0.seeded })
        try FileManager.default.removeItem(atPath: path)
        #expect(source.rediscover(todayStartMs: Self.dayStart, deduper: &deduper).removedAgents == [path + "#new"])
        #expect(!source.detected)
    }

    @Test func aLinkIsNoDatabaseButALinkedFolderIs() throws {
        let home = try TempDirectory()
        let database = try ChatDatabase(home.file("alma/chat_threads.db").path, wal: false)
        database.close()
        let files = FileManager.default
        try files.createDirectory(at: home.file("linked-file"), withIntermediateDirectories: true)
        try files.createSymbolicLink(at: home.file("linked-file/chat_threads.db"),
                                     withDestinationURL: home.file("alma/chat_threads.db"))
        try files.createSymbolicLink(at: home.file("linked-folder"), withDestinationURL: home.file("alma"))
        #expect(AlmaPaths.database(in: home.file("linked-file").path) == nil)
        #expect(AlmaPaths.databases(in: [home.file("alma").path, home.file("linked-folder").path]) == [database.path],
                "two folders with one database read it once")
        #expect(AlmaPaths.database(in: home.file("linked-folder").path) != nil)
    }

    // MARK: - Monitor

    @Test func theMonitorCountsEveryRequestOnce() throws {
        let home = try TempDirectory()
        let database = try ChatDatabase(home.file("alma/chat_threads.db").path)
        defer { database.close() }
        let now = Clock.milliseconds(Date())
        try database.thread("th")
        try database.thread("side", metadata: #"{"side":{"parent":"th","base":2}}"#)
        try database.op("m1", thread: "th", at: now - 30_000)
        try database.step("m1", 1, at: now - 26_000, type: "call_tool", input: 1000, output: 40, duration: 4000)
        try database.op("sub_1", thread: "th", at: now - 29_000, surface: "subagent", model: "claude-haiku-5-5",
                        provider: "anthropic")
        try database.step("sub_1", 1, at: now - 28_000, input: 500, output: 10, duration: 1000)
        try database.aux("aux_run", purpose: "subagent", thread: "th", at: now - 28_000, input: 500, output: 10)
        try database.aux("aux_title", at: now - 25_000, input: 60, output: 6)
        try database.op("m2", thread: "side", at: now - 20_000)
        try database.step("m2", 1, at: now - 18_000, input: 300, output: 30)
        try database.op("m3", thread: "handed", at: now - 15_000, model: "p2:default", provider: "p2")
        try database.step("m3", 1, at: now - 12_000, input: 90_000, output: 900)
        let configuration = MonitorConfiguration(enabledSources: [.alma], almaRoot: home.file("alma"))
        let session = TranscriptSession(configuration: configuration)
        let todayStart = MonitorCore.todayStartMs(for: Date())
        _ = session.seed(todayStartMs: todayStart)
        func today() -> TokenTotals {
            session.advance(nowMs: Clock.milliseconds(Date()), todayStartMs: todayStart, emitsEvents: false).output.today
        }
        #expect(today().requests == 4 && today().output == 86 && today().input == 1860,
                "not the run's total, not the other agent's turn")
        #expect(session.sessionCounts(todayStartMs: todayStart)[.alma] == 2, "a side chat counts, a sub-agent does not")
        #expect(session.almaLocation.available && session.almaLocation.path == home.file("alma").path)
        #expect(!session.watchedPaths.contains { $0.hasSuffix("/alma") }, "Alma's logs and caches are in the same folder")
        let perf = session.perfAgents()
        #expect(Set(perf.agents.map(\.id)) == Set(["th", "side", "op_sub_1"].map { database.path + "#" + $0 }),
                "a call without a thread is no agent")
        #expect(perf.parents == [database.path + "#op_sub_1": database.path + "#th",
                                 database.path + "#side": database.path + "#th"])
        try database.step("m1", 2, at: now - 1000, input: 1100, output: 20)
        try database.usage("m1", thread: "th", at: now - 900, input: 2100, output: 60)
        _ = session.pollRecentFiles(nowMs: Clock.milliseconds(Date()))
        #expect(today().requests == 5 && today().output == 106, "a reply's row repeats its steps")
    }

    // MARK: - History

    @Test func theHistoryKeepsWhatAlmaDeletes() throws {
        let home = try TempDirectory()
        let folder = home.file("alma")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        func use(_ state: String) throws {
            let target = folder.appendingPathComponent("chat_threads.db")
            try? FileManager.default.removeItem(at: target)
            try FileManager.default.copyItem(at: Fixtures.root.appendingPathComponent("alma/history-states/" + state), to: target)
        }
        let configuration = MonitorConfiguration(enabledSources: [.alma], almaRoot: folder)
        let analyzer = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        var options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        try use("state-1.db")
        // alma-expected.json, `history`: five calls on 2026-11-20 (one of them no agent's), a turn over midnight.
        #expect(try analyzer.run(configuration: configuration, options: options).sessionsAnalyzed == 3)
        var days = analyzer.days(sources: [.alma])
        #expect(days.map(\.day) == ["2026-11-20", "2026-12-28", "2026-12-29"])
        #expect(days.map(\.totals.requests) == [5, 1, 1] && days.map(\.totals.output) == [174, 40, 41])
        #expect(days.map(\.agents) == [2, 1, 1])
        #expect(try analyzer.run(configuration: configuration, options: options).sessionsAnalyzed == 0, "nothing changed")

        try use("state-2.db")
        #expect(try analyzer.run(configuration: configuration, options: options).sessionsAnalyzed == 1, "only today has new rows")
        days = analyzer.days(sources: [.alma])
        #expect(days.map(\.totals.requests) == [5, 1, 2] && days.map(\.totals.output) == [174, 40, 101])
        #expect(days.map(\.agents) == [2, 1, 2], "th-long's step after midnight counts once, th-late with its own date")

        options.timeZone = try #require(TimeZone(identifier: "Asia/Taipei"))
        #expect(try analyzer.run(configuration: configuration, options: options).sessionsAnalyzed == 2,
                "another zone reads every date again but the one that lost rows")
        days = analyzer.days(sources: [.alma])
        #expect(days.map(\.day) == ["2026-11-20", "2026-12-29"] && days.map(\.totals.requests) == [5, 3])
        #expect(days.last?.agents == 2)

        let fresh = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        _ = try fresh.run(configuration: configuration, options: HistoryAnalyzer.Options(timeZone: HistoryTests.utc))
        let old = try #require(fresh.days(sources: [.alma]).first)
        #expect(old.day == "2026-11-20" && old.totals.requests == 3 && old.totals.output == 120,
                "an analysis that starts later has the op's totals for the deleted steps")
    }

    // MARK: - Registration

    @Test func sourceOrderAndRegistrations() {
        #expect(SourceKind.allCases.last == .alma && TranscriptFolder.allCases.last == .alma)
        #expect(SourceSet(.alma).rawValue == 1 << 25 && SourceKind(rawValue: "alma") == .alma)
        #expect(SourceKind.alma.recordsReasoningApart && !PerfFormula.notRecorded(.R, source: .alma)
            && PerfFormula.notRecorded(.L, source: .alma) && PerfFormula.notRecorded(.N, source: .alma))
        #expect(TranscriptFamily(.alma) == nil, "a database source, not transcript files")
        #expect(TranscriptFolder.alma.sources == [.alma] && !TranscriptFolder.alma.automaticIsWiderThanDefault)
        #expect(CharacterVendors.fallback(for: .alma) == nil)
        let vendor = CharacterVendors.resolve(model: "claude-opus-5-6", source: .alma, prices: PriceBook.bundled).vendor
        #expect(vendor == "anthropic", "the character is the model's")
    }

    @Test func theAutomaticEntryAndTheSameLocations() throws {
        let home = try TempDirectory()
        try home.write("Library/Application Support/alma/chat_threads.db", "")
        try home.write("custom/chat_threads.db", "")
        var configuration = MonitorConfiguration()
        configuration.almaAutomaticRoots = AlmaPaths.automaticFolders(environment: [:], home: home.path)
        let folder = home.file("Library/Application Support/alma").path
        #expect(configuration.resolvedAlmaRoots == [folder])
        let automatic = SourceLocations.automaticKeys(of: .alma, configuration: configuration)
        var locations = SourceLocations()
        #expect(locations.add(folder, to: .alma, automatic: automatic) == .alreadyAutomatic)
        #expect(locations.add(home.file("custom").path, to: .alma, automatic: automatic) == .added)
        #expect(locations.add(home.file("custom").path, to: .alma, automatic: automatic) == .alreadyListed)
        configuration.locations = locations
        #expect(configuration.resolvedAlmaRoots == [folder, home.file("custom").path])
        locations.remove(.automatic, from: .alma)
        #expect(locations.add(folder, to: .alma, automatic: automatic) == .restoredAutomatic)
        #expect(MonitorConfiguration(almaRoot: home.file("custom")).requiresRescan(comparedTo: MonitorConfiguration()))
    }

    @Test func onlyTheParentOfASideChatIsReadFromTheMetadata() {
        func parent(_ text: String) -> String? { Array(text.utf8).withUnsafeBytes { AlmaDatabase.sideParent($0) } }
        #expect(parent(#"{"side":{"base":4,"parent":"th-1","run":true},"goal":"(never kept)"}"#) == "th-1")
        #expect(parent(#"{"side":{"parent":"a"},"side":{"parent":"b"}}"#) == "b", "the last duplicate counts")
        for text in ["{}", #"{"side":null}"#, #"{"side":{"parent":7}}"#, #"{"side":{"parent":"  "}}"#, "[1]", "not json",
                     #"{"side":{"parent":"a"}} x"#] {
            #expect(parent(text) == nil, "\(text)")
        }
    }
}
