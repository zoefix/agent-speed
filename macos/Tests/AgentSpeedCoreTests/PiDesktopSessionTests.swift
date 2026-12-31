import Darwin
import Foundation
import Testing
@testable import AgentSpeedCore

/// PI-Desktop inside the live session, the location list and the daily history (METRICS 4.13 *PI-Desktop*).
@Suite("PI-Desktop session")
struct PiDesktopSessionTests {
    static let base: Int64 = 1_796_200_000_000

    static func header(_ id: String, _ ms: Int64) -> String {
        #"{"type":"session","schema":2,"sessionId":"\#(id)","createdAt":"\#(OmpSessionTests.iso(ms))"}"# + "\n"
    }

    static func user(_ id: String, _ ms: Int64) -> String {
        #"{"type":"message","role":"user","id":"\#(id)","createdAt":"\#(OmpSessionTests.iso(ms))","meta":{"status":"complete"},"blocks":[{"type":"text","text":"(omitted)"}]}"# + "\n"
    }

    /// A request of `duration` ms whose stream opened at `ms` and took `duration - 200`.
    static func answer(_ id: String, _ ms: Int64, duration: Int, output: Int, stop: String = "stop") -> String {
        #"{"type":"message","role":"assistant","id":"\#(id)","createdAt":"\#(OmpSessionTests.iso(ms))","meta":{"status":"complete","modelId":"claude-opus-5-5","responseDurationMs":\#(duration),"modelStreamDurationMs":\#(duration - 200),"usage":{"operationId":"op-\#(id)","modelId":"claude-opus-5-5","inputTokens":10,"outputTokens":\#(output),"cacheReadTokens":90,"cacheWriteTokens":0,"modelCall":{"durationMs":\#(duration),"firstTokenMs":300,"stopReason":"\#(stop)"}}},"blocks":[{"type":"text","text":"(omitted)"}]}"#
            + "\n"
    }

    static func tool(_ id: String, _ ms: Int64, name: String = "Bash", done: Int64, details: String = "{}") -> String {
        #"{"type":"message","role":"tool","id":"\#(id)","createdAt":"\#(OmpSessionTests.iso(ms))","meta":{"status":"complete"},"blocks":[{"type":"tool_call","callId":"\#(id)","name":"\#(name)","args":{"command":"make"},"status":"success","result":{"details":\#(details)},"completedAt":"\#(OmpSessionTests.iso(done))"}]}"#
            + "\n"
    }

    struct Home {
        let directory: TempDirectory
        var configuration: MonitorConfiguration

        init() throws {
            directory = try TempDirectory()
            for folder in [".pi/agent/sessions", ".pi-desktop/sessions"] {
                try FileManager.default.createDirectory(at: directory.file(folder), withIntermediateDirectories: true)
            }
            configuration = MonitorConfiguration(enabledSources: [.pi])
            configuration.piHome = PiHome(environment: [:], home: directory.url)
        }

        func path(_ relative: String) -> String { directory.file(relative).path }

        func canonical(_ relative: String) throws -> String {
            let resolved = try #require(realpath(path(relative), nil))
            defer { free(resolved) }
            return String(cString: resolved)
        }

        /// PI-Desktop's own way to change an earlier row: a temporary file renamed over the transcript.
        func replace(_ relative: String, _ text: String) throws {
            let temporary = try directory.write(relative + ".tmp", text)
            #expect(rename(temporary.path, path(relative)) == 0)
        }

        func database(_ sql: String) throws {
            let connection = try SQLiteConnection(path: path(".pi-desktop/pi.sqlite"), mode: .readWriteCreate)
            defer { connection.close() }
            try connection.execute(sql)
        }
    }

    @Test func bothFoldersAreReadAndTheDatabaseNamesProjectAndEffort() throws {
        let home = try Home()
        try home.directory.write(".pi/agent/sessions/--w-halo--/a.jsonl", PiSessionTests.header(Self.base, cwd: "/w/halo")
            + PiSessionTests.assistant("a1", start: Self.base + 5, duration: 1000, output: 20))
        for id in ["d-1", "d-2"] {
            try home.directory.write(".pi-desktop/sessions/\(id).jsonl", Self.header(id, Self.base) + Self.user(id + "-u", Self.base + 1000)
                + Self.answer(id + "-a", Self.base + 2000, duration: 1200, output: 60))
        }
        try home.directory.write(".pi-desktop/sessions/d-1.revisions.jsonl", Self.header("d-1", Self.base)
            + Self.answer("old", Self.base + 2000, duration: 1200, output: 60))
        try home.database("""
            CREATE TABLE projects (id INTEGER PRIMARY KEY, path TEXT NOT NULL);
            CREATE TABLE sessions (id TEXT PRIMARY KEY, project_id INTEGER, thinking_level TEXT NOT NULL);
            INSERT INTO projects VALUES (1, '/w/kestrel');
            INSERT INTO sessions VALUES ('d-1', 1, 'high'), ('d-2', NULL, 'omit');
            """)
        #expect(home.configuration.resolvedRoots(for: .pi) == [home.path(".pi/agent/sessions"), home.path(".pi-desktop/sessions")])

        let session = TranscriptSession(configuration: home.configuration, clock: { Self.base + 10_000 })
        #expect(session.seed(todayStartMs: Self.base).filesDiscovered == 3, "retired answers are no transcript")
        let (output, _) = session.advance(nowMs: Self.base + 10_000, todayStartMs: Self.base, emitsEvents: false)
        let agents = Dictionary(uniqueKeysWithValues: output.agents.map { ($0.agent.id, $0.agent) })
        let first = try #require(agents[home.path(".pi-desktop/sessions/d-1.jsonl")])
        #expect(first.project == "kestrel" && first.sessionModes.facts.map(\.value) == ["high"] && first.modes.facts.isEmpty)
        let second = try #require(agents[home.path(".pi-desktop/sessions/d-2.jsonl")])
        #expect(second.project == "pi-desktop" && second.sessionModes.facts.isEmpty, "no project, and the provider's own effort")
        #expect(session.sessionCounts(todayStartMs: Self.base)[.pi] == 3)
        #expect(output.todayBySource[.pi]?.output == 140)
        let response = try #require(session.responses.first { $0.key == "pi-desktop:op-d-1-a" })
        #expect(response.startMs == Self.base + 1800 && response.endMs == Self.base + 3000 && response.firstMs == Self.base + 2100)

        // The user moves the session to the other level: seen at the next rediscovery.
        try home.database("UPDATE sessions SET thinking_level = 'low', project_id = NULL WHERE id = 'd-1'")
        session.rediscover(todayStartMs: Self.base)
        let changed = session.advance(nowMs: Self.base + 11_000, todayStartMs: Self.base, emitsEvents: false).output.agents
            .first { $0.agent.id == first.id }?.agent
        #expect(changed?.project == "pi-desktop" && changed?.sessionModes.facts.map(\.value) == ["low"])
    }

    private static func completions(_ events: [SpeedEvent]) -> Int {
        events.filter { if case .responseCompleted = $0 { true } else { false } }.count
    }

    @Test func aReplacedTranscriptAddsOnlyWhatIsNew() throws {
        let home = try Home()
        let relative = ".pi-desktop/sessions/d-1.jsonl"
        let now = Self.base + 60_000
        let opening = Self.header("d-1", Self.base) + Self.user("u1", Self.base + 40_000)
            + Self.answer("a1", Self.base + 41_000, duration: 1000, output: 30, stop: "toolUse")
        try home.directory.write(relative, Self.header("d-1", Self.base))
        let session = TranscriptSession(configuration: home.configuration, clock: { now })
        _ = session.seed(todayStartMs: Self.base)
        session.setReportWatch(1)

        let task = #"{"delegationId":"d","status":"running"}"#
        try home.directory.append(relative, String(opening.dropFirst(Self.header("d-1", Self.base).count))
            + Self.tool("t1", Self.base + 42_000, name: "Task", done: Self.base + 42_500, details: task))
        let canonical = try home.canonical(relative)
        #expect(session.handleChanges(atCanonicalPaths: [canonical]))
        var (output, events) = session.advance(nowMs: now, todayStartMs: Self.base, emitsEvents: true)
        #expect(Self.completions(events) == 1 && output.agents.first?.phase == .generating)
        #expect(output.report.perf.completions.entries.count == 2, "a response and a tool result")

        // The sub-agent has ended: its `Task` row changes, and the session answers.
        try home.replace(relative, opening
            + Self.tool("t1", Self.base + 42_000, name: "Task", done: Self.base + 42_500, details: #"{"status":"completed"}"#)
            + Self.answer("a2", Self.base + 50_000, duration: 2000, output: 80))
        #expect(session.handleChanges(atCanonicalPaths: [canonical]))
        (output, events) = session.advance(nowMs: now, todayStartMs: Self.base, emitsEvents: true)
        #expect(Self.completions(events) == 1, "only the new answer is an event")
        #expect(Set(session.responses.map(\.key)) == ["pi-desktop:op-a1", "pi-desktop:op-a2"] && output.today.output == 110)
        #expect(output.agents.first?.phase == .idle && output.agents.first?.agent.actions.count == 1)
        #expect(output.report.perf.completions.entries.count == 3, "the tool result read again counts once")
    }

    @Test func aMovedDataFolderIsNoticed() throws {
        let home = try Home()
        let session = TranscriptSession(configuration: home.configuration, clock: { Self.base })
        #expect(!session.piRootsChanged)
        let moved = home.path("moved")
        try home.directory.write("Library/Application Support/PI-Desktop/storage-location.json",
                                 #"{"version":1,"roots":{"data":"\#(moved)"},"backups":[]}"#)
        #expect(session.piRootsChanged)
        #expect(home.configuration.resolvedRoots(for: .pi) == [home.path(".pi/agent/sessions"), home.path("moved/sessions")],
                "the folder it left stays behind as a backup and is not read")
    }

    @Test func theDataFolderAndItsSessionsAreOneLocation() throws {
        let home = try Home()
        let data = home.path(".pi-desktop"), sessions = home.path(".pi-desktop/sessions")
        var locations = SourceLocations()
        #expect(locations.add(data, to: .pi, automatic: .init(keys: ["/elsewhere"])) == .added)
        #expect(locations.add(sessions, to: .pi, automatic: .init(keys: ["/elsewhere"])) == .added, "without pi.sqlite a folder is itself the root")
        try home.database("CREATE TABLE sessions (id TEXT PRIMARY KEY)")
        locations.reset(.pi)
        #expect(locations.add(data, to: .pi, automatic: .init(keys: ["/elsewhere"])) == .added)
        #expect(locations.add(sessions, to: .pi, automatic: .init(keys: ["/elsewhere"])) == .alreadyListed)

        let automatic = SourceLocations.automaticKeys(of: .pi, configuration: home.configuration)
        for path in [data, sessions] {
            var untouched = SourceLocations()
            #expect(untouched.add(path, to: .pi, automatic: automatic) == .alreadyAutomatic, "\(path)")
        }
        var configuration = home.configuration
        configuration.locations[.pi] = [.path(data)]
        #expect(configuration.resolvedRoots(for: .pi) == [sessions])
    }

    @Test func theHistoryReadsItsTranscripts() throws {
        let home = try Home()
        try home.directory.write(".pi-desktop/sessions/d-1.jsonl", Self.header("d-1", Self.base)
            + Self.answer("a1", Self.base + 2000, duration: 1000, output: 30, stop: "toolUse")
            + Self.tool("t1", Self.base + 3000, done: Self.base + 3500)
            + Self.answer("a2", Self.base + 5000, duration: 1000, output: 70))
        let report = try HistoryScan.run(configuration: home.configuration, timeZone: HistoryTests.utc)
        #expect(report.filesAnalyzed == 1 && report.days.map(\.source) == [.pi])
        #expect(report.days.first?.totals.requests == 2 && report.days.first?.totals.output == 100)
    }
}
