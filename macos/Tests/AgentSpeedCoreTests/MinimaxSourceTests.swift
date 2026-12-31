import Foundation
import SQLite3
import Testing
@testable import AgentSpeedCore

/// MiniMax Code's rules one by one (METRICS 4.24): what a row says, reading through the WAL, pending rows, ingress
/// rows, forks, the startup window, the history and the location list.
@Suite("MiniMax Code")
struct MinimaxSourceTests {
    /// A runtime database written the way MiniMax Code does: WAL mode, never checkpointed while the writer is open.
    final class RuntimeDatabase {
        let path: String
        private let connection: SQLiteConnection

        init(_ path: String) throws {
            self.path = path
            try FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent,
                                                    withIntermediateDirectories: true)
            connection = try SQLiteConnection(path: path, mode: .readWriteCreate)
            try connection.execute("PRAGMA journal_mode = WAL")
            try connection.execute("PRAGMA wal_autocheckpoint = 0")
            try connection.execute("""
                CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL DEFAULT '{}',
                    updated_at_ms INTEGER NOT NULL, parent_session_id TEXT, workspace_dir TEXT,
                    extra_data_json TEXT NOT NULL DEFAULT '{}');
                CREATE TABLE local_runtime_message_rows (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL,
                    msg_id TEXT NOT NULL, role TEXT, turn_id TEXT, created_at_ms INTEGER NOT NULL, data_json TEXT NOT NULL,
                    UNIQUE(session_id, msg_id));
                CREATE INDEX idx_rows_session ON local_runtime_message_rows(session_id, id);
                CREATE TABLE local_runtime_token_usage (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL,
                    agent_name TEXT NOT NULL DEFAULT 'mavis', framework_type TEXT NOT NULL DEFAULT 'pi-agent',
                    turn_id TEXT, model TEXT, ts INTEGER NOT NULL, input_tokens INTEGER NOT NULL,
                    output_tokens INTEGER NOT NULL, reasoning_tokens INTEGER NOT NULL DEFAULT 0,
                    cache_read_tokens INTEGER NOT NULL, cache_write_tokens INTEGER NOT NULL);
                CREATE TABLE local_runtime_turn_ingress (turn_id TEXT PRIMARY KEY, session_id TEXT NOT NULL,
                    status TEXT NOT NULL, accepted_at_ms INTEGER NOT NULL DEFAULT 0, completed_at_ms INTEGER);
                """)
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

        func session(_ id: String, updated: Int64, cwd: String? = "/w/atlas", parent: String? = nil,
                     model: String? = "minimax/MiniMax-M4") throws {
            let extra = model.map { #"{"effectiveModel":"\#($0)"}"# } ?? "{}"
            try run("INSERT OR REPLACE INTO local_runtime_sessions(session_id, updated_at_ms, parent_session_id, workspace_dir, extra_data_json) VALUES (?1, ?2, ?3, ?4, ?5)",
                    [id, updated, parent, cwd, extra])
        }

        @discardableResult
        func row(_ session: String, _ msg: String, role: String?, turn: String?, at time: Int64, _ data: String) throws -> Int64 {
            try run("INSERT INTO local_runtime_message_rows(session_id, msg_id, role, turn_id, created_at_ms, data_json) VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
                    [session, msg, role, turn, time, data])
            return sqlite3_last_insert_rowid(connection.handle)
        }

        func replace(_ id: Int64, at time: Int64, _ data: String) throws {
            try run("UPDATE local_runtime_message_rows SET created_at_ms = ?1, data_json = ?2 WHERE id = ?3", [time, data, id])
        }

        func user(_ session: String, _ msg: String, turn: String, at time: Int64) throws {
            try row(session, msg, role: "user", turn: turn, at: time, #"{"role":"user","msg_content":"(never read)"}"#)
        }

        func step(_ session: String, _ msg: String, turn: String, at time: Int64, input: Int = 1000, output: Int = 100,
                  request: Int = 800, decode: Int = 300, tools: String? = nil) throws {
            try row(session, msg, role: "assistant", turn: turn, at: time,
                    Self.step(input: input, output: output, request: request, decode: decode, tools: tools))
        }

        static func step(input: Int, output: Int, request: Int, decode: Int, tools: String? = nil) -> String {
            let calls = tools.map { #","tool_calls":\#($0)"# } ?? ""
            return #"{"role":"assistant","usage":{"input_tokens":\#(input),"output_tokens":\#(output),"request_duration_ms":\#(request),"decode_duration_ms":\#(decode)}\#(calls)}"#
        }

        func token(_ session: String, turn: String, ts: Int64, input: Int = 1000, output: Int = 100,
                   model: String = "minimax/MiniMax-M4") throws {
            try run("INSERT INTO local_runtime_token_usage(session_id, turn_id, model, ts, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens) VALUES (?1, ?2, ?3, ?4, ?5, ?6, 0, 0)",
                    [session, turn, model, ts, input, output])
        }

        func ingress(_ turn: String, _ session: String, status: String, completed: Int64? = nil) throws {
            try run("INSERT OR REPLACE INTO local_runtime_turn_ingress(turn_id, session_id, status, completed_at_ms) VALUES (?1, ?2, ?3, ?4)",
                    [turn, session, status, completed])
        }

        func close() { connection.close() }
    }

    static let dayStart: Int64 = 1_797_465_600_000
    static let t0 = dayStart + 3_600_000

    static func keys(_ update: MinimaxSource.Update) -> [String] { update.upserts.map(\.upsert.record.key) }

    // MARK: - Rows

    @Test func aRowReadsOnlyKindUsageAndToolCalls() throws {
        func parse(_ text: String) -> MinimaxMessage? { Array(text.utf8).withUnsafeBytes { MinimaxMessage.parse($0) } }
        let step = try #require(parse(#"{"role":"assistant","usage":{"input_tokens":9721,"output_tokens":263,"cache_read":6303,"cache_write":77,"request_duration_ms":772.4,"decode_duration_ms":-1},"tool_calls":[{"tool_name":"read","tool_call_id":"c1","tool_call_status":2.0,"tool_call_args":"{\"path\":\"a\"}"},{"tool_name":"read","tool_call_id":"c2","tool_call_status":true,"parent_tool_call_id":null},{"tool_name":"read","tool_call_id":"c3","parent_tool_call_id":"c1"},7]}"#))
        #expect(step.kind(role: "assistant") == .step && step.kind(role: "user") == .user && step.kind(role: nil) == .other)
        #expect(step.counts == MinimaxMessage.Counts(input: 9721, output: 263, cacheRead: 6303, cacheWrite: 77))
        #expect(step.requestMs == 772 && step.decodeMs == nil && step.hasToolCalls)
        #expect(step.toolCalls.map(\.id) == ["c1", "c2"] && step.toolCalls.map(\.status) == [2, nil],
                "a child of run_code is no action; true is no status")
        #expect(step.toolCalls[0].call.digest == Array(#"{"path":"a"}"#.utf8).withUnsafeBytes { ToolDigest($0) })
        #expect(parse(#"{"role":"assistant","tool_calls":[]}"#)?.kind(role: "assistant") == .pending)
        #expect(parse(#"{"kind":"compaction","usage":{}}"#)?.kind(role: "assistant") == .other)
        #expect(parse(#"{"kind":"compaction","kind":null}"#)?.kind(role: "user") == .user, "the last duplicate counts")
        #expect(parse(#"{"usage":{"input_tokens":NaN}}"#) == nil && parse("[1,2]") == nil && parse("not json") == nil)
        #expect(MinimaxCalls.split(" minimax/MiniMax-M4 ") == ("MiniMax-M4", "minimax"))
        #expect(MinimaxCalls.split("custom_provider:x/a/b") == ("a/b", "custom_provider:x"))
        #expect(MinimaxCalls.split("/m") == ("/m", nil) && MinimaxCalls.split("m/") == ("m/", nil))
        #expect(MinimaxCalls.split("  ") == (nil, nil))
    }

    // MARK: - Live reading

    @Test func rowsThatOnlyTheWalHoldsAreRead() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file(".minimax/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s1", updated: Self.t0)
        try database.user("s1", "u1", turn: "t1", at: Self.t0)
        try database.step("s1", "m1", turn: "t1", at: Self.t0 + 2000)
        #expect((FileStat.lstat(database.path + "-wal")?.size ?? 0) > 0, "the rows are in the -wal only")
        let source = MinimaxSource(roots: [.dataFolder(home.file(".minimax").path)])
        var deduper = Deduper()
        let seeded = source.seed(todayStartMs: Self.dayStart, deduper: &deduper)
        #expect(Self.keys(seeded) == ["minimaxCode:m1"])
        let record = try #require(seeded.upserts.first?.upsert.record)
        #expect(record.startMs == Self.t0 + 1200 && record.endMs == Self.t0 + 2000 && record.firstMs == Self.t0 + 1700)
        #expect(record.model == "MiniMax-M4" && record.provider == "minimax")
        #expect(source.agentStates[database.path + "#s1"]?.phase == .idle)
        try database.user("s1", "u2", turn: "t2", at: Self.t0 + 10_000)
        try database.step("s1", "m2", turn: "t2", at: Self.t0 + 12_000)
        let live = source.poll(deduper: &deduper)
        #expect(Self.keys(live) == ["minimaxCode:m2"] && live.upserts.allSatisfy { !$0.seeded && $0.upsert.isCompletion })
        #expect(source.poll(deduper: &deduper).isEmpty, "nothing changed: nothing is read")
    }

    @Test func aPendingRowStopsBeingPendingWhenItsTurnEnds() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        let run = #"[{"tool_name":"run_code","tool_call_id":"r1","tool_call_status":1,"tool_call_args":"x"}]"#
        try database.session("s1", updated: Self.t0)
        try database.ingress("t1", "s1", status: "accepted")
        try database.user("s1", "u1", turn: "t1", at: Self.t0)
        try database.token("s1", turn: "t1", ts: Self.t0 + 300)
        let snapshot = try database.row("s1", "m1", role: "assistant", turn: "t1", at: Self.t0 + 1000,
                                        #"{"role":"assistant","tool_calls":\#(run)}"#)
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        _ = source.seed(todayStartMs: Self.dayStart, deduper: &deduper)
        let id = database.path + "#s1"
        #expect(source.agentStates[id]?.phase == .tools, "the step's token row: its tools run")
        try database.ingress("t1", "s1", status: "aborted", completed: Self.t0 + 5000)
        let ended = source.poll(deduper: &deduper)
        #expect(ended.upserts.isEmpty)
        #expect(source.agentStates[id]?.phase == .idle && source.agentStates[id]?.lastLineMs == Self.t0 + 5000,
                "a busy session's ingress row ends its turn")
        try database.replace(snapshot, at: Self.t0 + 6000,
                             RuntimeDatabase.step(input: 1000, output: 100, request: 800, decode: 300, tools: run))
        #expect(source.poll(deduper: &deduper).upserts.isEmpty, "no longer pending: a rewrite is not read")
    }

    @Test func aPendingRowRewrittenInPlaceBecomesItsStep() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        let running = #"[{"tool_name":"run_code","tool_call_id":"r1","tool_call_status":1,"tool_call_args":"x"}]"#
        let done = #"[{"tool_name":"run_code","tool_call_id":"r1","tool_call_status":3,"tool_call_args":"x"}]"#
        try database.session("s1", updated: Self.t0)
        try database.ingress("t1", "s1", status: "accepted")
        try database.user("s1", "u1", turn: "t1", at: Self.t0)
        try database.token("s1", turn: "t1", ts: Self.t0 + 300)
        let snapshot = try database.row("s1", "m1", role: "assistant", turn: "t1", at: Self.t0 + 1000,
                                        #"{"role":"assistant","tool_calls":\#(running)}"#)
        let source = MinimaxSource(roots: [.location(home.file("data/v2").path)])
        var deduper = Deduper()
        #expect(source.seed(todayStartMs: Self.dayStart, deduper: &deduper).upserts.isEmpty)
        try database.replace(snapshot, at: Self.t0 + 4000,
                             RuntimeDatabase.step(input: 1000, output: 100, request: 900, decode: 400, tools: done))
        let update = source.poll(deduper: &deduper)
        let record = try #require(update.upserts.first?.upsert.record)
        #expect(record.key == "minimaxCode:m1" && record.startMs == Self.t0 + 300 && record.endMs == Self.t0 + 1200
                && record.firstMs == Self.t0 + 800, "timed from its token row")
        #expect(update.toolResults.count == 1 && update.toolResults.first?.completion.failed == true
                && update.toolResults.first?.completion.resultMs == Self.t0 + 4000)
        let state = try #require(source.agentStates[database.path + "#s1"])
        #expect(state.phase == .generating && state.inFlightStartMs == Self.t0 + 4000)
        #expect(state.actions.actions.map(\.tool) == ["run_code"])
    }

    @Test func aForkMadeWhileRunningAddsNoCalls() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        try database.session("s1", updated: Self.t0)
        try database.user("s1", "u1", turn: "t1", at: Self.t0)
        try database.step("s1", "m1", turn: "t1", at: Self.t0 + 2000)
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        #expect(Self.keys(source.seed(todayStartMs: Self.dayStart, deduper: &deduper)) == ["minimaxCode:m1"])
        try database.session("s2", updated: Self.t0 + 60_000)
        try database.user("s2", "u1", turn: "t1", at: Self.t0)
        try database.step("s2", "m1", turn: "t1", at: Self.t0 + 2000)
        try database.user("s2", "u2", turn: "t2", at: Self.t0 + 60_000)
        try database.step("s2", "m2", turn: "t2", at: Self.t0 + 62_000)
        let update = source.poll(deduper: &deduper)
        #expect(Self.keys(update) == ["minimaxCode:m2"], "the fork's copies belong to the original")
        #expect(source.agentStates[database.path + "#s2"]?.lastLineMs == Self.t0 + 62_000)
        #expect(source.activeSessionCount(todayStartMs: Self.dayStart) == 2)
    }

    @Test func startupPicksSessionsByTheirUpdateTime() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file("data/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        let yesterday = Self.dayStart - 7_200_000
        try database.session("old", updated: yesterday + 5000)
        try database.user("old", "u0", turn: "t0", at: yesterday)
        try database.step("old", "m0", turn: "t0", at: yesterday + 2000)
        try database.session("copy", updated: Self.t0, parent: "old")
        try database.user("copy", "u9", turn: "t9", at: yesterday)
        try database.step("copy", "m9", turn: "t9", at: yesterday + 3000)
        let source = MinimaxSource(roots: [.location(home.file("data").path)])
        var deduper = Deduper()
        let update = source.seed(todayStartMs: Self.dayStart, deduper: &deduper)
        #expect(Self.keys(update) == ["minimaxCode:m9"], "updated today, whatever its rows' times")
        #expect(Set(source.agentStates.keys) == [database.path + "#copy"])
        #expect(source.agentStates[database.path + "#copy"]?.isSubagent == true && source.parentLinks.isEmpty,
                "a parent that is not tracked links nothing")
        #expect(source.activeSessionCount(todayStartMs: Self.dayStart) == 0, "a sub-agent is not counted")
    }

    @Test func theMonitorCountsTodaysCallsOnce() throws {
        let home = try TempDirectory()
        let database = try RuntimeDatabase(home.file(".minimax/v2/sqlite/runtime-state.sqlite").path)
        defer { database.close() }
        let now = Clock.milliseconds(Date())
        try database.session("s1", updated: now - 20_000)
        try database.session("sub", updated: now - 20_000, parent: "s1")
        try database.user("s1", "u1", turn: "t1", at: now - 30_000)
        try database.step("s1", "m1", turn: "t1", at: now - 28_000, input: 1000, output: 40)
        try database.user("sub", "u2", turn: "t2", at: now - 27_000)
        try database.step("sub", "m2", turn: "t2", at: now - 25_000, input: 500, output: 10)
        let configuration = MonitorConfiguration(enabledSources: [.minimaxCode], minimaxCodeRoot: home.file(".minimax"))
        let session = TranscriptSession(configuration: configuration)
        let todayStart = MonitorCore.todayStartMs(for: Date())
        _ = session.seed(todayStartMs: todayStart)
        func today() -> TokenTotals {
            session.advance(nowMs: Clock.milliseconds(Date()), todayStartMs: todayStart, emitsEvents: false).output.today
        }
        #expect(today().requests == 2 && today().output == 50 && today().input == 1500)
        #expect(session.sessionCounts(todayStartMs: todayStart)[.minimaxCode] == 1, "sub-agents are not counted")
        #expect(session.minimaxLocation.available && session.minimaxLocation.path == home.file(".minimax").path)
        let perf = session.perfAgents()
        #expect(perf.parents[database.path + "#sub"] == database.path + "#s1")
        try database.step("s1", "m3", turn: "t1", at: now - 1000, input: 10, output: 5)
        _ = session.pollRecentFiles(nowMs: Clock.milliseconds(Date()))
        #expect(today().requests == 3 && today().output == 55)
    }

    // MARK: - History

    @Test func theHistoryReadsEverySessionOnceAndOnlyChangesAgain() throws {
        let home = try TempDirectory()
        try FileManager.default.copyItem(at: Fixtures.root.appendingPathComponent("minimax/home/.minimax"),
                                         to: home.file(".minimax"))
        try FileManager.default.copyItem(at: Fixtures.root.appendingPathComponent("minimax/home/.minimax-work"),
                                         to: home.file(".minimax-work"))
        var configuration = MonitorConfiguration(enabledSources: [.minimaxCode])
        configuration.minimaxAutomaticRoots = MinimaxPaths.automaticRoots(environment: [:], home: home.path)
        let analyzer = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        let first = try analyzer.run(configuration: configuration, options: options)
        let days = analyzer.days(sources: [.minimaxCode])
        // minimax-expected.json, scenario `history`: S5's call yesterday, eight calls on 2026-12-17.
        #expect(days.map(\.day) == ["2026-12-16", "2026-12-17"])
        #expect(days.map(\.totals.requests) == [1, 9])
        #expect(days.last?.totals.output == 213 + 223 + 233 + 263 + 243 + 253 + 120 + 80 + 400)
        #expect(first.sessionsAnalyzed == 6)
        let second = try analyzer.run(configuration: configuration, options: options)
        #expect(second.sessionsAnalyzed == 0, "nothing changed: nothing is read again")
    }

    @Test func sourceOrderAndRegistrations() {
        #expect(SourceKind.allCases.suffix(2) == [.minimaxCode, .alma] && TranscriptFolder.allCases.suffix(2) == [.minimaxCode, .alma])
        #expect(SourceSet(.minimaxCode).rawValue == 1 << 24)
        #expect(!SourceKind.minimaxCode.recordsReasoningApart)
        #expect(!PerfFormula.notRecorded(.L, source: .minimaxCode) && !PerfFormula.notRecorded(.N, source: .minimaxCode)
            && PerfFormula.notRecorded(.R, source: .minimaxCode))
        #expect(TranscriptFamily(.minimaxCode) == nil, "a database source, not transcript files")
    }

    // MARK: - Location list

    @Test func theAutomaticEntryAndTheSameLocations() throws {
        let home = try TempDirectory()
        try home.write(".minimax/v2/sqlite/runtime-state.sqlite", "")
        try home.write(".minimax-work/v2/sqlite/runtime-state.sqlite", "")
        for name in [".minimax-a..b", ".minimax-x.", ".minimax-", ".minimax-code", ".mavis"] {
            try FileManager.default.createDirectory(at: home.file(name), withIntermediateDirectories: true)
        }
        let folders = MinimaxPaths.automaticFolders(environment: [:], home: home.path)
        #expect(folders == [home.file(".minimax").path, home.file(".minimax-code").path, home.file(".minimax-work").path])
        #expect(MinimaxPaths.databases(MinimaxPaths.automaticRoots(environment: [:], home: home.path))
            == [home.file(".minimax/v2/sqlite/runtime-state.sqlite").path, home.file(".minimax-work/v2/sqlite/runtime-state.sqlite").path])
        #expect(MinimaxPaths.automaticFolders(environment: ["MINIMAX_DATA_DIR": "  /x  ", "MAVIS_DATA_DIR": "/y"], home: "/none")
            == ["/x"])
        #expect(MinimaxPaths.automaticFolders(environment: ["MINIMAX_DATA_DIR": " ", "MAVIS_DATA_DIR": "/y"], home: "/none")
            == ["/y"])
        #expect(MinimaxPaths.isProfile("work.2_b-c") && !MinimaxPaths.isProfile("-x") && !MinimaxPaths.isProfile("bad!name")
            && !MinimaxPaths.isProfile(String(repeating: "a", count: 65)))
        func key(_ relative: String) -> String { SourceLocations.locationKey(home.file(relative).path, folder: .minimaxCode) }
        #expect(key(".minimax") == key(".minimax/v2") && key(".minimax/v2") == key(".minimax/v2/sqlite"))
        #expect(key(".minimax") != key(".minimax-work"))
        var configuration = MonitorConfiguration()
        configuration.minimaxAutomaticRoots = MinimaxPaths.automaticRoots(environment: [:], home: home.path)
        let automatic = SourceLocations.automaticKeys(of: .minimaxCode, configuration: configuration)
        var locations = SourceLocations()
        #expect(locations.add(home.file(".minimax-work/v2").path, to: .minimaxCode, automatic: automatic) == .alreadyAutomatic)
        #expect(locations.add(home.file("custom").path, to: .minimaxCode, automatic: automatic) == .added)
        locations.remove(.automatic, from: .minimaxCode)
        #expect(locations.add(home.file(".minimax").path, to: .minimaxCode, automatic: automatic) == .added,
                "one data folder is narrower than the automatic entry")
        #expect(TranscriptFolder.minimaxCode.sources == [.minimaxCode])
        #expect(CharacterVendors.fallback(for: .minimaxCode) == "minimax")
    }
}
