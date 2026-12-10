import Foundation
import Testing
@testable import AgentSpeedCore

/// Orca's session folder (METRICS 4.8): one Antigravity root of the automatic entry, whose slots are stores.
@Suite("Orca's session folder")
struct OrcaSessionsTests {
    typealias AG = AntigravityBlobEncoder
    static let t0: Int64 = 1_792_573_200_000
    static let native = ["antigravity-cli", "antigravity", "antigravity-ide"]
    static let ids = (0..<7).map { String(format: "%08x-2222-4333-8444-555555555555.db", $0) }

    /// A temporary home (symbolic links resolved, so local and canonical paths agree) and its session folder.
    static func home(_ directory: TempDirectory) -> (home: URL, sessions: URL) {
        let home = URL(fileURLWithPath: canonical(directory.path), isDirectory: true)
        return (home, home.appendingPathComponent("Library/Application Support/orca/agy-sessions", isDirectory: true))
    }

    /// Antigravity alone, its automatic entry derived from `home` (no T3 Code store: `<home>/.t3` is missing).
    static func configuration(home: URL) -> MonitorConfiguration {
        var configuration = MonitorConfiguration(enabledSources: [.antigravity])
        configuration.automaticRoots[.antigravity] = TranscriptLocations.antigravityStores(environment: [:], home: home)
        return configuration
    }

    /// `<store>/conversations/<ids[index]>`.
    static func database(_ store: URL, _ index: Int) -> URL {
        store.appendingPathComponent("conversations/" + ids[index])
    }

    /// A conversation that names no workspace, with one finished response of `output` tokens; the writer stays open.
    static func conversation(_ path: URL, output: UInt64) throws -> ConversationWriter {
        try FileManager.default.createDirectory(at: path.deletingLastPathComponent(), withIntermediateDirectories: true)
        let writer = try ConversationWriter(path: path.path, trajectory: AG.trajectory(created: t0))
        try writer.step(0, type: AntigravityTests.planner, status: 3,
                        AntigravityTests.plannerDone(t0 + 100, t0 + 1100, output: output, id: path.lastPathComponent))
        return writer
    }

    static func canonical(_ path: String) -> String {
        guard let resolved = realpath(path, nil) else { return path }
        defer { free(resolved) }
        return String(cString: resolved)
    }

    @Test func automaticEntryEndsWithTheSessionFolderWhetherOrNotItExists() throws {
        let folders = TranscriptLocations.antigravityStores(environment: ["T3CODE_HOME": "relative"],
                                                            home: URL(fileURLWithPath: "/Users/dev", isDirectory: true))
        #expect(folders.map(\.path) == Self.native.map { "/Users/dev/.gemini/\($0)" }
            + ["/Users/dev/Library/Application Support/orca/agy-sessions"])

        let directory = try TempDirectory()
        let (home, sessions) = Self.home(directory)
        let configuration = Self.configuration(home: home)
        let roots = configuration.resolvedRoots(for: .antigravity)
        #expect(roots == Self.native.map { home.path + "/.gemini/\($0)/conversations" } + [sessions.path],
                "the session folder itself is the root, not a `conversations` folder below it")
        #expect(roots.map { TranscriptFamily.antigravity.names(ofRoot: $0) }
            == [.antigravityDatabase, .antigravityDatabase, .antigravityDatabase, .orcaSlotDatabase])
        #expect(roots.allSatisfy { MonitorConfiguration.isReadable(root: $0, family: .antigravity) })

        // Missing at startup; created later, it is read like a native store that appears.
        let session = TranscriptSession(configuration: configuration)
        #expect(!session.hasAvailableRoot && session.watchedPaths.isEmpty)
        #expect(session.seed(todayStartMs: 0).filesDiscovered == 0)
        let writer = try Self.conversation(Self.database(sessions.appendingPathComponent("aa"), 0), output: 20)
        #expect(session.refreshAvailability() && session.hasAvailableRoot)
        #expect(session.watchedPaths == [sessions.path], "one watch for the whole session folder")
        #expect(session.rediscover(todayStartMs: 0))
        #expect(session.responses.map(\.usage.output) == [20])
        try writer.close()
    }

    @Test func discoveryReadsEverySlotsConversationsAndNothingElse() throws {
        let directory = try TempDirectory()
        let (home, sessions) = Self.home(directory)
        let manager = FileManager.default
        func touch(_ path: URL) throws {
            try manager.createDirectory(at: path.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data().write(to: path)
        }
        let found = ["aa", "bb"].enumerated().map { Self.database(sessions.appendingPathComponent($1), $0) }
        let writers = try zip(found, [20, 35] as [UInt64]).map { try Self.conversation($0, output: $1) }
        try touch(sessions.appendingPathComponent("bb/conversations/notes.db"))
        try touch(sessions.appendingPathComponent("bb/" + Self.ids[2]))
        try touch(sessions.appendingPathComponent(Self.ids[3]))
        try touch(sessions.appendingPathComponent("a-file"))
        try touch(Self.database(sessions.appendingPathComponent("dd-backup"), 4))
        try manager.createDirectory(at: sessions.appendingPathComponent("cc-without-conversations"),
                                    withIntermediateDirectories: true)
        let elsewhere = home.appendingPathComponent("elsewhere", isDirectory: true)
        try touch(Self.database(elsewhere, 5))
        try manager.createSymbolicLink(at: sessions.appendingPathComponent("ee-link"), withDestinationURL: elsewhere)
        try manager.createDirectory(at: sessions.appendingPathComponent("ff/conversations"), withIntermediateDirectories: true)
        try manager.createSymbolicLink(at: Self.database(sessions.appendingPathComponent("ff"), 6),
                                       withDestinationURL: Self.database(elsewhere, 5))

        var index = DirectoryIndex(root: sessions.path, names: .orcaSlotDatabase)
        #expect(index.scan().sorted() == found.map(\.path))
        let configuration = Self.configuration(home: home)
        let session = TranscriptSession(configuration: configuration)
        #expect(session.seed(todayStartMs: 0).filesDiscovered == 2)
        #expect(session.responses.map(\.usage.output).sorted() == [20, 35])
        let report = try HistoryScan.run(configuration: configuration, timeZone: HistoryTests.utc)
        #expect(report.filesDiscovered == 2 && report.days.map(\.totals.output) == [55])
        for writer in writers { try writer.close() }
    }

    /// A chat started while the monitor runs gets a new slot: the session folder's watch and rediscovery find it, with no
    /// root of its own; its project is `orca` and its configured value the home's `.gemini` one.
    @Test func aSlotCreatedWhileRunningIsReadLive() throws {
        let directory = try TempDirectory()
        let (home, sessions) = Self.home(directory)
        try directory.write(".gemini/config/config.json", #"{"userSettings":{"vertexServiceTier":"priority"}}"#)
        let first = try Self.conversation(Self.database(sessions.appendingPathComponent("aa"), 0), output: 20)
        let session = TranscriptSession(configuration: Self.configuration(home: home), clock: { Self.t0 + 60_000 })
        #expect(session.seed(todayStartMs: 0).filesDiscovered == 1)

        // FSEvents reports the new slot's WAL below the session folder, which stands for its database.
        let second = try Self.conversation(Self.database(sessions.appendingPathComponent("zz"), 1), output: 35)
        #expect(session.handleChanges(atCanonicalPaths: [Self.canonical(second.path + "-wal")]))
        #expect(session.responses.map(\.usage.output).sorted() == [20, 35])
        let backup = try Self.conversation(Self.database(sessions.appendingPathComponent("zz-backup"), 2), output: 99)
        #expect(!session.handleChanges(atCanonicalPaths: [Self.canonical(backup.path)]), "a `-backup` slot is never read")

        // A change the watch missed: rediscovery walks the session folder again.
        let third = try Self.conversation(Self.database(sessions.appendingPathComponent("mm"), 3), output: 7)
        #expect(session.rediscover(todayStartMs: 0))
        #expect(session.responses.map(\.usage.output).sorted() == [7, 20, 35])
        #expect(session.watchedPaths == [sessions.path])

        let (output, _) = session.advance(nowMs: Self.t0 + 60_000, todayStartMs: 0, emitsEvents: false)
        #expect(output.agents.map(\.agent.project) == Array(repeating: "orca", count: 3))
        #expect(output.agents.allSatisfy {
            EffortAndSpeed(facts: .empty, configured: $0.agent.configuredModes).speed?.mode == "fast"
        })
        for writer in [first, second, backup, third] { try writer.close() }
    }

    @Test func aSlotWithoutAWorkspaceShowsOrcaAndTakesTheHomesConfig() {
        let sessions = "/Users/dev/Library/Application Support/orca/agy-sessions"
        let project = { (store: String) in EngineAgent.fallbackProject(for: Self.database(URL(fileURLWithPath: store), 0).path) }
        #expect(project(sessions + "/3f9a0c") == "orca")
        #expect(project("/Users/dev/.gemini/antigravity-cli") == "antigravity-cli")
        #expect(project("/Users/dev/copy/agy-sessions/3f9a0c") == "orca", "however the slot's root was given")
        #expect(project("/Users/dev/.gemini/sessions/3f9a0c") == "orca", "Windows' cross-drive slots, read elsewhere")
        #expect(project("/Users/dev/other/sessions/3f9a0c") == "3f9a0c")
        #expect(TranscriptLocations.antigravityConfig(ofRoot: sessions) == "/Users/dev/.gemini/config/config.json")
        #expect(TranscriptLocations.antigravityConfig(ofRoot: sessions + "/") == "/Users/dev/.gemini/config/config.json")
    }

    @Test func userLocationsKeepTheirMeaning() throws {
        let directory = try TempDirectory()
        let (_, sessions) = Self.home(directory)
        let slot = sessions.appendingPathComponent("aa", isDirectory: true)
        let writer = try Self.conversation(Self.database(slot, 0), output: 20)

        // The session folder named as a user location is a store without `conversations`: it reads nothing.
        let named = MonitorConfiguration(enabledSources: [.antigravity], antigravityRoot: sessions)
        #expect(named.resolvedRoots(for: .antigravity) == [sessions.path + "/conversations"])
        #expect(TranscriptSession(configuration: named).seed(todayStartMs: 0).filesDiscovered == 0)

        // A slot named as one is a store, and still a slot.
        let store = MonitorConfiguration(enabledSources: [.antigravity], antigravityRoot: slot)
        #expect(store.resolvedRoots(for: .antigravity) == [slot.path + "/conversations"])
        let session = TranscriptSession(configuration: store)
        #expect(session.seed(todayStartMs: 0).filesDiscovered == 1)
        let (output, _) = session.advance(nowMs: Self.t0 + 60_000, todayStartMs: 0, emitsEvents: false)
        #expect(output.agents.map(\.agent.project) == ["orca"])
        try writer.close()
    }
}
