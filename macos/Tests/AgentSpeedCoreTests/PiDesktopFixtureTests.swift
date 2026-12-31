import Foundation
import Testing
@testable import AgentSpeedCore

/// The shared PI-Desktop fixture (`spec/fixtures/pi-desktop-expected.json`, METRICS 4.13 *PI-Desktop*): transcripts read
/// whole in the listed order with one dedupe set, the state at checkpoints, a read from an offset, a replaced
/// transcript, the format of each file, discovery, the data folder and what a user location names.
@Suite("PI-Desktop fixtures")
struct PiDesktopFixtureTests {
    static let sample = "pi-desktop/data/sessions/9f3c1a52-6c1e-4f0a-9a1d-2b7c4d5e6f70.jsonl"
    static let withoutSession = "pi-desktop/data/sessions/570a0008-0000-4000-8000-000000000001.jsonl"

    static var expected: [String: Any] {
        get throws { try Fixtures.json("pi-desktop-expected.json") }
    }

    static func path(_ relative: String) -> String { Fixtures.root.appendingPathComponent(relative).path }

    struct Reading {
        var parser: TranscriptParser
        var responses: [ResponseRecord]
        var toolResults: Int

        /// The parser's state with what `pi.sqlite` says about the session, as the live session shows it.
        func state(of relative: String) -> AgentState {
            var state = parser.state
            guard parser.isPiDesktop else { return state }
            let path = PiDesktopFixtureTests.path(relative)
            let id = PiDesktopSession.id(ofTranscript: path)
            let session = PiDesktopSession.read(database: PiDesktopSession.database(ofTranscript: path), sessions: [id])[id]
            state.project = session?.project ?? state.project
            state.sessionModes = session?.modes ?? .empty
            return state
        }
    }

    /// A file's lines as the live reader delivers them: `source` holds another version of them, `limit` keeps the first
    /// ones, `previous` is the parser of the version this one replaced.
    static func read(_ relative: String, from source: String? = nil, limit: Int = .max, replacing previous: TranscriptParser? = nil,
                     id: FileID = 999, deduper: inout Deduper) throws -> Reading {
        var parser = TranscriptParser(family: .pi, agentId: path(relative), fileID: id)
        if let previous { parser.keepPiDesktopActions(of: previous) }
        var keys: [String] = []
        var latest: [String: ResponseRecord] = [:]
        var toolResults = 0
        var count = 0
        forEachLine(in: try Data(contentsOf: Fixtures.root.appendingPathComponent(source ?? relative))) { line in
            count += 1
            guard count <= limit else { return }
            parser.consume(rawLine: line, deduper: &deduper, emit: { upsert in
                if latest[upsert.record.key] == nil { keys.append(upsert.record.key) }
                latest[upsert.record.key] = upsert.record
            }, onToolResult: { _ in toolResults += 1 })
        }
        return Reading(parser: parser, responses: keys.compactMap { latest[$0] }, toolResults: toolResults)
    }

    /// Every file of `order`, up to but not including `last`.
    static func readAll(before last: String? = nil, deduper: inout Deduper) throws -> [String: Reading] {
        let order = try #require(try expected["order"] as? [String])
        var readings: [String: Reading] = [:]
        for (index, relative) in order.enumerated() {
            if relative == last { break }
            readings[relative] = try read(relative, id: FileID(index), deduper: &deduper)
        }
        return readings
    }

    static func responses(_ records: [ResponseRecord]) -> [[String: Any]] {
        let state = AgentState(source: .pi)
        return OmpTests.summary(ParserFixtureTests.FileResult(state: state, responses: records))["responses"] as? [[String: Any]] ?? []
    }

    // MARK: - Files

    @Test func everyFileMatchesTheReference() throws {
        let files = try #require(try Self.expected["files"] as? [String: [String: Any]])
        var deduper = Deduper()
        let readings = try Self.readAll(deduper: &deduper)
        #expect(files.count == 11 && readings.count == files.count)
        let parents = AgentParents.resolve(readings.map { relative, reading in
            AgentParents.Member(id: Self.path(relative), family: .pi, thread: reading.parser.state.thread)
        })
        for (relative, spec) in files {
            let reading = try #require(readings[relative], "missing \(relative)")
            let state = reading.state(of: relative)
            let summary = OmpTests.summary(ParserFixtureTests.FileResult(state: state, responses: reading.responses))
            for (field, wanted) in spec where !["parentFile", "phaseSinceMs", "effort", "speed", "responseModes"].contains(field) {
                let actual = summary[field] ?? NSNull()
                #expect((actual as AnyObject).isEqual(wanted), "\(relative) \(field): \(actual)")
            }
            if spec.keys.contains("phaseSinceMs") {
                #expect(state.phaseSinceMs == spec.int64("phaseSinceMs"), "\(relative) phaseSinceMs")
            }
            #expect(spec["parentFile"] is NSNull && parents[Self.path(relative)] == nil, "\(relative) parentFile")
            #expect(state.cwdPath == nil || !reading.parser.isPiDesktop, "the agent process runs elsewhere")
            #expect(reading.responses.allSatisfy { $0.source == .pi && $0.agentId == Self.path(relative) }, "\(relative) agent")
            expectModeFields(EffortAndSpeed(facts: state.modes, session: state.sessionModes, configured: .empty),
                             reading.responses, spec, relative)
        }
    }

    /// The session of issue #138 gives the totals its reporter named.
    @Test func theReportersSessionHasTheReportersTotals() throws {
        var deduper = Deduper()
        let usage = try Self.read(Self.sample, deduper: &deduper).responses.map(\.usage)
        let cached = usage.reduce(0) { $0 + $1.cachedInput }, written = usage.reduce(0) { $0 + $1.cacheWriteInput }
        #expect(usage.reduce(0) { $0 + $1.input } - cached - written == 6900)
        #expect(cached == 5200 && written == 100)
        #expect(usage.reduce(0) { $0 + $1.output } == 810 && usage.reduce(0) { $0 + $1.reasoning } == 180)
    }

    /// Seeding and the history decode whole files off the session's thread, with the format their first line names.
    @Test func filesDecodedAheadGiveTheSame() throws {
        let order = try #require(try Self.expected["order"] as? [String])
        var live = Deduper(), ahead = Deduper()
        for (index, relative) in order.enumerated() {
            let wanted = try Self.read(relative, id: FileID(index), deduper: &live)
            var parser = TranscriptParser(family: .pi, agentId: Self.path(relative), fileID: FileID(index))
            var reader = TranscriptReader(path: Self.path(relative), headerLines: TranscriptFamily.pi.headerLines)
            let output = TranscriptDecoder.decode(.pi, reader: &reader, tools: true)
            var keys: [String] = []
            var latest: [String: ResponseRecord] = [:]
            var toolResults = 0
            parser.setSeeding(true)
            parser.consume(output.lines, tools: output.tools, deduper: &ahead, emit: { upsert in
                if latest[upsert.record.key] == nil { keys.append(upsert.record.key) }
                latest[upsert.record.key] = upsert.record
            }, onToolResult: { _ in toolResults += 1 })
            #expect(parser.isPiDesktop == wanted.parser.isPiDesktop, "\(relative)")
            #expect(keys.compactMap { latest[$0] } == wanted.responses, "\(relative) responses")
            #expect(toolResults == wanted.toolResults, "\(relative) tool results")
            let state = parser.state, liveState = wanted.parser.state
            #expect(state.phase == liveState.phase && state.phaseSinceMs == liveState.phaseSinceMs
                && state.inFlightStartMs == liveState.inFlightStartMs && state.lastLineMs == liveState.lastLineMs
                && state.model == liveState.model && state.malformedLines == liveState.malformedLines, "\(relative) state")
            #expect(state.actions.actions.map(\.callMs) == liveState.actions.actions.map(\.callMs))
            #expect(state.actions.actions.allSatisfy { $0.seeded && $0.call.digest == .empty }, "\(relative) seeded actions")
        }
    }

    @Test func tracesMatchTheStateAfterEveryCheckpoint() throws {
        let traces = try #require(try Self.expected["traces"] as? [[String: Any]])
        #expect(traces.count >= 30)
        for trace in traces {
            let file = try #require(trace.string("file"))
            var deduper = Deduper()
            _ = try Self.readAll(before: file, deduper: &deduper)
            let state = try Self.read(file, limit: trace.int("afterLine"), deduper: &deduper).parser.state
            let label = "\(file) line \(trace.int("afterLine"))"
            #expect(state.phase.rawValue == trace.string("phase"), "\(label) phase")
            #expect(state.phaseSinceMs == trace.int64("phaseSinceMs"), "\(label) phaseSinceMs")
            #expect(state.inFlightStartMs == trace.int64("inFlightStartMs"), "\(label) inFlightStartMs")
        }
    }

    @Test func readsFromAnOffsetTakeTheHeaderFirst() throws {
        let reads = try #require(try Self.expected["tailReads"] as? [[String: Any]])
        #expect(!reads.isEmpty)
        for read in reads {
            let file = try #require(read.string("file"))
            var deduper = Deduper()
            _ = try Self.readAll(before: file, deduper: &deduper)
            var parser = TranscriptParser(family: .pi, agentId: Self.path(file), fileID: 999)
            var keys: [String] = []
            var reader = TranscriptReader(path: Self.path(file), start: .end(try #require(read.int64("offset"))),
                                          headerLines: TranscriptFamily.pi.headerLines)
            let result = reader.read { bytes in
                parser.consume(rawLine: bytes, deduper: &deduper) { upsert in
                    if !keys.contains(upsert.record.key) { keys.append(upsert.record.key) }
                }
            }
            #expect(!result.failed && parser.isPiDesktop, "\(file)")
            #expect(parser.state.phase.rawValue == read.string("phase"), "\(file) phase")
            #expect(parser.state.inFlightStartMs == read.int64("inFlightStartMs"), "\(file) inFlightStartMs")
            #expect(parser.state.lastLineMs == read.int64("lastLineMs"), "\(file) lastLineMs")
            #expect(keys == read["responseKeys"] as? [String], "\(file) responseKeys")
        }
    }

    /// A sub-agent ended in the background and an answer was written again: PI-Desktop replaced the file.
    @Test func aReplacedTranscriptUpdatesWhatItGave() throws {
        let rewrites = try #require(try Self.expected["rewrites"] as? [[String: Any]])
        #expect(!rewrites.isEmpty)
        for rewrite in rewrites {
            let file = try #require(rewrite.string("file"))
            var deduper = Deduper()
            _ = try Self.readAll(before: file, deduper: &deduper)
            let before = try Self.read(file, from: try #require(rewrite.string("before")), deduper: &deduper)
            let after = try Self.read(file, replacing: before.parser, deduper: &deduper)
            #expect(before.parser.state.phase.rawValue == rewrite.string("phaseBefore"))
            #expect(after.parser.state.phase.rawValue == rewrite.string("phase") && after.parser.state.model == rewrite.string("model"))
            var merged = before.responses
            for record in after.responses {
                if let index = merged.firstIndex(where: { $0.key == record.key }) { merged[index] = record } else { merged.append(record) }
            }
            let responses = Self.responses(merged)
            #expect(NSArray(array: responses).isEqual(to: try #require(rewrite["responses"] as? [Any])), "\(file): \(responses)")
            let actions = after.parser.state.actions.actions.map(ParserFixtureTests.json)
            #expect(NSArray(array: actions).isEqual(to: try #require(rewrite["actions"] as? [Any])), "\(file): \(actions)")
            #expect(before.toolResults + after.toolResults == rewrite.int("toolResults"), "a result read again counts once")
        }
    }

    // MARK: - Locations and files

    @Test func theFirstLineDecidesTheFormat() throws {
        let formats = try #require(try Self.expected["formats"] as? [String: Bool])
        #expect(formats.count == 11 && Set(formats.values) == [true, false])
        for (relative, isPiDesktop) in formats {
            let data = try Data(contentsOf: Fixtures.root.appendingPathComponent(relative))
            let line = data.prefix { $0 != UInt8(ascii: "\n") }
            #expect(Array(line).withUnsafeBytes(PiDesktopLineExtractor.isHeader) == isPiDesktop, "\(relative)")
        }
        for text in [#"{"type":"session","id":"s1"}"#, #"{"type":"session","sessionId":7}"#, #"{"type":"message","sessionId":"s"}"#,
                     #"["storage"]"#, #"{"type":"storage""#, ""] {
            #expect(!Array(text.utf8).withUnsafeBytes(PiDesktopLineExtractor.isHeader), "\(text)")
        }
    }

    /// The header of a transcript that lost its session is a `storage` line.
    @Test func aStorageHeaderIsFoundOnlyInTheFirstLine() throws {
        let header = try #require(OmpHeader.headerLine(atPath: Self.path(Self.withoutSession), maxLineBytes: 1 << 20))
        #expect(header.withUnsafeBytes(PiDesktopLineExtractor.isHeader))
        let directory = try TempDirectory()
        try directory.write("s.jsonl", #"{"type":"title"}"# + "\n" + #"{"type":"storage","schema":2}"# + "\n")
        #expect(OmpHeader.headerLine(atPath: directory.file("s.jsonl").path, maxLineBytes: 1 << 20) == nil)
    }

    @Test func aUserLocationNamesItsTranscripts() throws {
        let locations = try #require(try Self.expected["locations"] as? [String: String])
        let discover = try #require(try Self.expected["discover"] as? [String: [String]])
        let strays = try #require(try Self.expected["strays"] as? [String])
        let prefix = Fixtures.root.path + "/"
        #expect(locations.count == 3 && discover.count == 2 && strays.count == 5)
        for (location, root) in locations {
            var configuration = MonitorConfiguration(piRoot: URL(fileURLWithPath: Self.path(location), isDirectory: true))
            configuration.enabledSources = [.pi]
            #expect(configuration.resolvedRoots(for: .pi) == [Self.path(root)], "\(location)")
            guard let wanted = discover[location] else { continue }
            var index = DirectoryIndex(root: Self.path(root), names: .piSession)
            #expect(index.scan().map { String($0.dropFirst(prefix.count)) }.sorted() == wanted, "\(location)")
        }
        let root = try #require(locations["pi-desktop/data"]) + "/"
        func accepts(_ relative: String) -> Bool {
            relative.hasPrefix(root) && TranscriptNames.piSession.accepts(relativeComponents: relative.dropFirst(root.count).split(separator: "/"))
        }
        #expect(accepts(Self.sample))
        for stray in strays {
            #expect(FileStat.lstat(Self.path(stray))?.isRegularFile == true && !accepts(stray), "\(stray)")
        }
    }

    @Test func theDataFolderFollowsTheVariableAndThePointer() throws {
        let cases = try #require(try Self.expected["dataFolders"] as? [[String: Any]]).filter { $0.string("platform") == "macos" }
        #expect(cases.count == 6)
        for testCase in cases {
            let why = testCase.string("why") ?? "?"
            let directory = try TempDirectory()
            let user = try #require(testCase.string("home"))
            func moved(_ field: String) throws -> String {
                let path = try #require(testCase.string(field))
                return path.hasPrefix(user + "/") ? directory.path + path.dropFirst(user.count) : path
            }
            let home = PiHome(environment: testCase["env"] as? [String: String] ?? [:], home: directory.url)
            let pointerPath = try moved("pointerPath"), data = try moved("data")
            #expect(home.desktopPointer.path == pointerPath, "\(why)")
            if let pointer = testCase["pointer"], !(pointer is NSNull) {
                try Self.write(pointer: try JSONSerialization.data(withJSONObject: pointer), of: home)
            }
            #expect(home.desktopDataFolder.path == data, "\(why)")
            #expect(home.allRoots.last?.path == data + "/sessions", "\(why)")
        }
    }

    /// The pointer counts only as a regular file of at most 1 MiB that holds JSON; the folder it left is not read too.
    @Test func thePointerIsARegularSmallFile() throws {
        let directory = try TempDirectory()
        let home = PiHome(environment: [:], home: directory.url)
        let own = home.roots.map(\.path)
        let left = directory.path + "/.pi-desktop/sessions"
        let document = Data(#"{"version":1,"roots":{"data":"/Volumes/Big/pi","browser":"/Volumes/Big/pi"},"backups":[]}"#.utf8)
        #expect(home.allRoots.map(\.path) == own + [left])
        try Self.write(pointer: document, of: home)
        #expect(home.allRoots.map(\.path) == own + ["/Volumes/Big/pi/sessions"])
        try Self.write(pointer: document.dropLast(), of: home)
        #expect(home.allRoots.map(\.path) == own + [left], "not JSON")
        try Self.write(pointer: document + Data(repeating: UInt8(ascii: " "), count: 1 << 20), of: home)
        #expect(home.allRoots.map(\.path) == own + [left], "too large")
        try FileManager.default.removeItem(at: home.desktopPointer)
        try document.write(to: directory.file("elsewhere.json"))
        try FileManager.default.createSymbolicLink(at: home.desktopPointer, withDestinationURL: directory.file("elsewhere.json"))
        #expect(home.allRoots.map(\.path) == own + [left], "a symbolic link")
    }

    private static func write(pointer document: Data, of home: PiHome) throws {
        try FileManager.default.createDirectory(at: home.desktopPointer.deletingLastPathComponent(), withIntermediateDirectories: true)
        try document.write(to: home.desktopPointer)
    }

    // MARK: - Processes (METRICS 10.5)

    @Test func theSharedTrafficCasesMatch() throws {
        let cases = try #require(try (Fixtures.json("traffic-cases.json")["piDesktop"] as? [String: Any])?["cases"] as? [[String: Any]])
        #expect(cases.count == 3)
        // The table knows the paths of macOS and Windows.
        for testCase in cases where TrafficPlatform.Kind(rawValue: testCase.string("platform") ?? "") != nil {
            var failures: [String] = []
            TrafficCaseRunner.diff("", want: testCase["expected"], got: TrafficCaseRunner(testCase).run(), into: &failures)
            #expect(failures.isEmpty, "\(testCase.string("name") ?? "?"): \(failures.joined(separator: "; "))")
        }
    }

    @Test func argumentsAreReadOfItsExecutableOnly() {
        let mac = AgentProcessRules(platform: TrafficPlatform(kind: .macos, home: "/Users/dev"))
        let app = "/Applications/PI-Desktop.app/Contents/"
        #expect(mac.needsArguments(executable: app + "MacOS/PI-Desktop", bundleIdentifier: { nil }))
        #expect(!mac.needsArguments(executable: app + "Frameworks/PI-Desktop Helper.app/Contents/MacOS/PI-Desktop Helper",
                                    bundleIdentifier: { nil }))
        #expect(!mac.needsArguments(executable: app + "Resources/bin/pi-desktop-host-core", bundleIdentifier: { nil }))
    }
}
