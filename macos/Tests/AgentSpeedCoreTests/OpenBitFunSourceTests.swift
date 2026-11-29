import Foundation
import Testing
@testable import AgentSpeedCore

/// OpenBitFun's rules on small synthetic folders (METRICS 2.1, 4.21): editing, file names, documents, and the source
/// inside a transcript session.
@Suite("OpenBitFun source")
struct OpenBitFunSourceTests {
    static func record(_ session: String, attempt: String? = "r1:attempt:1", input: Int = 100, output: Int = 20,
                       start: String = "2026-11-21T10:00:00.000Z", extra: String = "") -> String {
        let context = attempt.map {
            #","token_details":{"openbitfunModelRequest":{"version":1,"attemptId":"\#($0)","roundId":"r1","attemptIndex":1,"# +
                #""outcome":"completed","usageKnown":true,"startedAt":"\#(start)","requestedModel":" glm-4.6 "}}"#
        } ?? ""
        return #"{"session_id":"\#(session)","turn_id":"t1","input_tokens":\#(input),"output_tokens":\#(output),"# +
            #""timestamp":"\#(start)"\#(context)\#(extra)}"#
    }

    // MARK: - Editing

    @Test func theUserDataFolderIsTheDefaultLocationAndTheHomeIsTheSecondRoot() throws {
        let directory = try TempDirectory()
        let user = directory.file("openbitfun")
        let home = directory.file(".openbitfun")
        try FileManager.default.createDirectory(at: user.appendingPathComponent("data/token_usage/records"),
                                                withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: home.appendingPathComponent("projects"), withIntermediateDirectories: true)
        var configuration = MonitorConfiguration()
        configuration.openbitfunAutomaticRoots = [.ledger(user.appendingPathComponent("data/token_usage/records").path),
                                                 .home(home.path)]
        let automatic = SourceLocations.automaticKeys(of: .openbitfun, configuration: configuration)
        #expect(automatic.keys.count == 2)
        var locations = SourceLocations()
        #expect(locations.add(user.path, to: .openbitfun, automatic: automatic) == .alreadyAutomatic)
        #expect(locations.add(user.appendingPathComponent("data/token_usage").path, to: .openbitfun, automatic: automatic)
            == .alreadyAutomatic)
        #expect(locations.add(home.path, to: .openbitfun, automatic: automatic) == .alreadyAutomatic)

        let other = directory.file("elsewhere")
        try FileManager.default.createDirectory(at: other.appendingPathComponent("projects"), withIntermediateDirectories: true)
        locations[.openbitfun] = [.path(other.path)]
        #expect(locations.add(home.path, to: .openbitfun, automatic: automatic) == .added, "the home is not the default")
        #expect(locations.add(user.path, to: .openbitfun, automatic: automatic) == .restoredAutomatic)
        #expect(locations[.openbitfun] == [.automatic, .path(other.path), .path(home.path)])
    }

    @Test func aFolderThatIsBothKeepsItsHomeApartFromItsLedger() throws {
        let directory = try TempDirectory()
        let both = directory.file("both")
        try FileManager.default.createDirectory(at: both.appendingPathComponent("data/token_usage/records"),
                                                withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: both.appendingPathComponent("projects"), withIntermediateDirectories: true)
        #expect(OpenBitFunRoot.location(both.path).resolved.ledger == both.appendingPathComponent("data/token_usage/records").path)
        #expect(OpenBitFunRoot.location(both.path).resolved.home == both.path)
        var locations = SourceLocations()
        let none = SourceLocations.AutomaticKeys(keys: [])
        #expect(locations.add(both.path, to: .openbitfun, automatic: none) == .added)
        #expect(locations.add(both.appendingPathComponent("data/token_usage").path, to: .openbitfun, automatic: none) == .added,
                "the folder is also a home, so its token_usage folder names only the ledger")
    }

    // MARK: - Files and documents

    @Test func onlyDateNamedLedgerFilesAreRead() throws {
        let directory = try TempDirectory()
        let ledger = directory.file("records").path
        for name in ["2026-11-21.json", "model-attempts/2026-11-21.json", "model-attempts/2026-11-20.json",
                     ".2026-11-21.json.42.1.0.tmp", "2026-11-21.json.lock", "model_stats.json", "2026-11-2.json",
                     "2026-1x-21.json", "2026-11-21.JSON"] {
            try directory.write("records/" + name, #"{"records":[]}"#)
        }
        let dates = OpenBitFunPaths.ledgerDates(ledger)
        #expect(dates.map(\.date) == ["2026-11-20", "2026-11-21"])
        #expect(dates.last?.paths == [ledger + "/model-attempts/2026-11-21.json", ledger + "/2026-11-21.json"],
                "the record file before the projection")
        #expect(OpenBitFunPaths.withContents(of: ledger + "/2026-11-21.json.lock", limit: 100) { _, _ in true } == nil)
        #expect(OpenBitFunPaths.withContents(of: ledger + "/2026-11-21.json", limit: 4) { _, _ in true } == nil,
                "a file over the size limit is not read")
    }

    @Test func turnFilesAreSearchedFromTheHighestNumberDown() {
        let names = ["turn-0000.json", "turn-12.json", "turn-10000.json", "turn-9999.json", "turn-0001.json",
                     "turn-00012.json", "turn-0012.json", "notes.json"]
        #expect(OpenBitFunPaths.turnFilesDescending(names)
            == ["turn-10000.json", "turn-9999.json", "turn-0012.json", "turn-00012.json", "turn-0001.json", "turn-0000.json"])
    }

    @Test func ledgerDocumentsKeepOnlyTheListedFields() throws {
        let text = #"{"version":1,"records":[\#(Self.record("s1")),5,{"session_id":" "},"# +
            #"\#(Self.record("s2", attempt: nil, input: 0, output: 0)),\#(Self.record("s3", attempt: nil))]}"#
        let document = try #require(Data(text.utf8).withUnsafeBytes { OpenBitFunLedger.parse($0) })
        #expect(document.malformed == 2)
        #expect(document.sessionIds == ["s1", "s2", "s3"])
        #expect(document.records.map(\.key) == ["openbitfun:r1:attempt:1", "openbitfun:s2@2026-11-21T10:00:00.000Z",
                                                "openbitfun:s3@2026-11-21T10:00:00.000Z"])
        let first = document.records[0]
        #expect(first.hasContext && first.completed && first.attemptIndex == 1 && first.model == "glm-4.6")
        #expect(first.rawInput == 100 && first.rawOutput == 20 && !first.isEmpty)
        #expect(document.records[1].isEmpty && !document.records[2].hasContext)

        let repeated = #"{"records":[\#(Self.record("s1"))],"records":{}}"#
        #expect(Data(repeated.utf8).withUnsafeBytes { OpenBitFunLedger.parse($0) } == nil, "the last `records` wins")
        let notJSON = #"{"records":[\#(Self.record("s1"))"#
        #expect(Data(notJSON.utf8).withUnsafeBytes { OpenBitFunLedger.parse($0) } == nil)
    }

    @Test func tokensFollowTheLedgerRules() throws {
        let extra = #","cached_tokens":90,"cache_write_tokens":50,"token_details":{"reasoningTokenCount":99,"# +
            #""openbitfunModelRequest":{"version":1.0,"attemptId":"a","startedAt":"2026-11-21T10:00:00Z","usageKnown":false}}"#
        let text = #"{"records":[\#(Self.record("s1", attempt: nil, extra: extra))]}"#
        let record = try #require(Data(text.utf8).withUnsafeBytes { OpenBitFunLedger.parse($0) }?.records.first)
        #expect(record.usage == TokenUsage(input: 100, cachedInput: 90, cacheWriteInput: 10, output: 20, reasoning: 20))
        #expect(record.key == "openbitfun:a" && record.isEmpty, "usageKnown false emits nothing")
    }

    @Test func metadataKeepsOnlyTheListedFields() throws {
        let text = #"{"sessionId":"s1","sessionName":"secret","sessionKind":"standard","relationship":{"kind":"subagent","# +
            #""parentSessionId":"p1"},"workspacePath":"/w/app","lastActiveAt":12.9,"lastTurn":{"turnId":"t1","# +
            #""status":"inprogress"},"currentContextUsage":{"turnId":"t1","inputTokens":5,"outputTokens":2.0,"# +
            #""timestamp":30,"source":"model_request"}}"#
        let metadata = try #require(Data(text.utf8).withUnsafeBytes { OpenBitFunMetadata.parse($0) })
        #expect(metadata.sessionId == "s1" && metadata.isSubagent && metadata.parentSessionId == "p1")
        #expect(metadata.workspacePath == "/w/app" && metadata.lastActiveAt == 12)
        #expect(metadata.lastTurn == .init(turnId: "t1", inProgress: true, endTime: nil))
        #expect(metadata.usage == .init(fromModelRequest: true, turnId: "t1", inputTokens: 5, outputTokens: nil, timestamp: 30),
                "a float is no integer")
    }

    // MARK: - Settled records and folders

    static func ms(_ text: String) -> Int64 { Timestamp.parse(text)! }

    /// A record is let go once it cannot change (METRICS 4.21 *Settled*): exact, or untimed or usage-timed without a
    /// context, without a session folder or with its turn finished; reading its file again emits nothing.
    @Test func settledRecordsKeepOnlyTheirKeys() throws {
        let directory = try TempDirectory()
        let start = "2026-11-21T10:00:00Z", startMs = Self.ms(start)
        let file = "user/data/token_usage/records/model-attempts/2026-11-21.json"
        let records = [Self.record("s1", attempt: "c1", start: start), Self.record("s2", attempt: "b1", start: start),
                       Self.record("s9", attempt: "a1", start: start), Self.record("s1", attempt: nil, start: start)]
        try directory.write(file, #"{"records":["# + records.joined(separator: ",") + "]}")
        let usage = #""currentContextUsage":{"turnId":"t1","inputTokens":100,"outputTokens":20,"timestamp":\#(startMs + 5000),"# +
            #""source":"model_request"}"#
        try directory.write("home/projects/k/sessions/s1/metadata.json",
                            #"{"sessionId":"s1","lastTurn":{"turnId":"t1","status":"inprogress"},\#(usage)}"#)
        try directory.write("home/projects/k/sessions/s2/metadata.json",
                            #"{"sessionId":"s2","lastTurn":{"turnId":"t1","status":"completed"}}"#)
        let reader = OpenBitFunReader(roots: [.location(directory.file("user").path), .location(directory.file("home").path)])
        let sinceMs = Self.ms("2026-11-21T00:00:00Z")
        reader.startup(sinceMs: sinceMs, nowMs: startMs + 60_000)
        #expect(reader.emitted.count == 4)
        #expect(reader.openKeys == ["openbitfun:c1"], "only the usage-timed record of a turn in progress stays open")

        try directory.write("home/projects/k/sessions/s1/turns/turn-0000.json",
                            #"{"turnId":"t1","modelRounds":[{"id":"r1","attemptCount":1,"ttftMs":600,"# +
                            #""firstVisibleOutputMs":600,"streamDurationMs":4000,"status":"completed"}]}"#)
        try directory.write("home/projects/k/sessions/s1/metadata.json",
                            #"{"sessionId":"s1","lastTurn":{"turnId":"t1","status":"completed","endTime":1},\#(usage)}"#)
        reader.cycle(nowMs: startMs + 120_000, sinceMs: sinceMs, scope: .full)
        #expect(reader.emitted.map(\.record.key) == ["openbitfun:c1"] && reader.emitted.first?.record.firstMs == startMs + 600)
        #expect(reader.openKeys.isEmpty)

        try directory.write(file, #"{"records":["# + records.joined(separator: ",") + "]}", modified: Date())
        reader.cycle(nowMs: startMs + 180_000, sinceMs: sinceMs, scope: .full)
        #expect(reader.emitted.isEmpty, "the keys stay: a file read again emits nothing")
    }

    /// An emitted record that may still change is let go once it ended before the current day's window.
    @Test func openRecordsSettleWhenTheDayMovesOn() throws {
        let directory = try TempDirectory()
        let start = "2026-11-21T10:00:00Z", startMs = Self.ms(start)
        try directory.write("user/data/token_usage/records/2026-11-21.json",
                            #"{"records":[\#(Self.record("s1", attempt: "c1", start: start))]}"#)
        try directory.write("home/projects/k/sessions/s1/metadata.json",
                            #"{"sessionId":"s1","lastTurn":{"turnId":"t1","status":"inprogress"}}"#)
        let reader = OpenBitFunReader(roots: [.location(directory.file("user").path), .location(directory.file("home").path)])
        reader.startup(sinceMs: Self.ms("2026-11-21T00:00:00Z"), nowMs: startMs + 3_600_000)
        #expect(reader.emitted.map(\.record.startMs) == [nil] && reader.openKeys == ["openbitfun:c1"],
                "untimed while its turn is in progress")
        let nextDay = Self.ms("2026-11-21T23:45:00Z")
        reader.cycle(nowMs: nextDay + 60_000, sinceMs: nextDay, scope: .full)
        #expect(reader.openKeys.isEmpty)
        try directory.write("home/projects/k/sessions/s1/turns/turn-0000.json",
                            #"{"turnId":"t1","modelRounds":[{"id":"r1","attemptCount":1,"ttftMs":600,"# +
                            #""firstVisibleOutputMs":600,"streamDurationMs":4000}]}"#)
        reader.cycle(nowMs: nextDay + 120_000, sinceMs: nextDay, scope: .full)
        #expect(reader.emitted.isEmpty)
    }

    /// Below a ledger or home no symbolic link is followed; the ledger or home itself may be one (METRICS 4.21
    /// *Folders*).
    @Test func linksBelowALedgerOrHomeAreNotFollowed() throws {
        let directory = try TempDirectory()
        let manager = FileManager.default
        let start = "2026-11-21T10:00:00Z"
        try directory.write("real/records/2026-11-21.json", #"{"records":[\#(Self.record("s1", attempt: "a1", start: start))]}"#)
        try directory.write("elsewhere/2026-11-21.json", #"{"records":[\#(Self.record("s1", attempt: "a2", start: start))]}"#)
        try manager.createDirectory(at: directory.file("user/data/token_usage"), withIntermediateDirectories: true)
        try manager.createSymbolicLink(atPath: directory.file("user/data/token_usage/records").path,
                                       withDestinationPath: directory.file("real/records").path)
        try manager.createSymbolicLink(atPath: directory.file("real/records/model-attempts").path,
                                       withDestinationPath: directory.file("elsewhere").path)
        let ledger = try #require(OpenBitFunRoot.location(directory.file("user").path).resolved.ledger)
        #expect(OpenBitFunPaths.ledgerDates(ledger).flatMap(\.paths) == [ledger + "/2026-11-21.json"],
                "a linked ledger is read, its linked model-attempts folder is not")

        let metadata = #"{"sessionId":"s1"}"#
        try directory.write("other/k/sessions/s1/metadata.json", metadata)
        try directory.write("home/projects/k1/sessions/s2/metadata.json", #"{"sessionId":"s2"}"#)
        try directory.write("home/projects/k1/sessions/s2/real-turns/turn-0000.json", #"{"turnId":"t1","modelRounds":[]}"#)
        try manager.createSymbolicLink(atPath: directory.file("home/projects/k1/sessions/s2/turns").path,
                                       withDestinationPath: directory.file("home/projects/k1/sessions/s2/real-turns").path)
        try manager.createSymbolicLink(atPath: directory.file("home/projects/k2").path,
                                       withDestinationPath: directory.file("other/k").path)
        try manager.createDirectory(at: directory.file("home/projects/k3"), withIntermediateDirectories: true)
        try manager.createSymbolicLink(atPath: directory.file("home/projects/k3/sessions").path,
                                       withDestinationPath: directory.file("other/k/sessions").path)
        let home = directory.file("home").path
        #expect(OpenBitFunPaths.sessionCandidates(home: home).map(\.id) == ["s2"], "linked keys and sessions are not read")
        #expect(OpenBitFunPaths.sessionCandidates(id: "s1", home: home).isEmpty)
        let session = OpenBitFunSessionFolder(folder: directory.file("home/projects/k1/sessions/s2").path)
        #expect(session.turn("t1") == nil && session.identity(withTurns: true).turns?.isEmpty == true,
                "a linked turns folder is not read")
    }

    // MARK: - History

    /// East of UTC a local day spans two UTC ledger dates (Asia/Taipei: the second starts at 08:00): a session with
    /// records in both counts once that day, also when one date is analysed again later (METRICS 4.21 *History*).
    @Test func aSessionCountsOncePerLocalDayAcrossLedgerDates() throws {
        let directory = try TempDirectory()
        let ledger = "user/data/token_usage/records/"
        let folder = "home/projects/k1/sessions/s1"
        try directory.write(folder + "/metadata.json", #"{"sessionId":"s1","workspacePath":"/w/app"}"#)
        func write(_ date: String, _ records: [String]) throws {
            try directory.write(ledger + "model-attempts/" + date + ".json", #"{"records":["# + records.joined(separator: ",") + "]}")
        }
        try write("2026-11-20", [Self.record("s1", attempt: "a1", start: "2026-11-20T23:00:00Z")])
        try write("2026-11-21", [Self.record("s1", attempt: "a2", start: "2026-11-21T01:00:00Z")])
        var configuration = MonitorConfiguration(enabledSources: [.openbitfun])
        configuration.locations[.openbitfun] = [.path(directory.file("user").path), .path(directory.file("home").path)]
        let taipei = try #require(TimeZone(identifier: "Asia/Taipei"))
        let analyzer = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        func day() throws -> DailyUsage {
            _ = try analyzer.run(configuration: configuration, options: HistoryAnalyzer.Options(timeZone: taipei))
            let days = analyzer.days(sources: [.openbitfun])
            #expect(days.map(\.day) == ["2026-11-21"])
            return try #require(days.first)
        }
        let first = try day()
        #expect(first.totals.requests == 2 && first.agents == 1, "one session on both sides of 08:00")

        try write("2026-11-21", [Self.record("s1", attempt: "a2", start: "2026-11-21T01:00:00Z"),
                                 Self.record("s2", attempt: "a3", start: "2026-11-21T02:00:00Z")])
        let later = try day()
        #expect(later.totals.requests == 3 && later.agents == 2, "the later date read again: s1 still once, s2 added")

        try write("2026-11-20", [Self.record("s1", attempt: "a1", start: "2026-11-20T23:00:00Z"),
                                 Self.record("s1", attempt: "a4", start: "2026-11-20T23:30:00Z")])
        let earlier = try day()
        #expect(earlier.totals.requests == 4 && earlier.agents == 2, "the earlier date read again")

        let utc = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        _ = try utc.run(configuration: configuration, options: HistoryAnalyzer.Options(timeZone: HistoryTests.utc))
        #expect(utc.days(sources: [.openbitfun]).map(\.agents) == [1, 2], "in UTC each date is its own day")
    }

    // MARK: - In a transcript session

    @Test func theSessionReadsTheStartupScenarioAndCountsItsSessions() throws {
        let copy = try OpenBitFunFixtureTests.Copy()
        let scenario = try OpenBitFunFixtureTests.scenario("startup")
        let todayStartMs = try #require(scenario.int64("todayStartMs")), nowMs = try #require(scenario.int64("nowMs"))
        let session = TranscriptSession(configuration: copy.configuration(scenario), clock: { nowMs })
        _ = session.seed(todayStartMs: todayStartMs)
        #expect(session.openbitfunLocation.available)
        #expect(copy.relative(session.openbitfunLocation.path)
            == "openbitfun/home/Library/Application Support/openbitfun/data/token_usage/records")
        #expect(session.sessionCounts(todayStartMs: todayStartMs)[.openbitfun] == scenario.int("sessionCount"))
        #expect(session.malformedLines == 4 && session.unreadableFileCount == 1)
        let agents = try #require(scenario["agents"] as? [String: [String: Any]])
        let wanted = Set(agents.values.flatMap { ($0["responses"] as? [[String: Any]] ?? []).compactMap { $0.string("key") } })
        #expect(Set(session.responses.map(\.key)) == wanted)
        #expect(session.responses.allSatisfy { $0.source == .openbitfun })
        #expect(session.watchedPaths.count == 2, "the ledger and the home")
        #expect(PerfFormula.latencySources.contains(.openbitfun))
    }
}
