import Foundation
import Testing
@testable import AgentSpeedCore

/// Orca's Codex homes (METRICS 4.2 *Orca's Codex homes*): every tree of `spec/fixtures/codex-homes-expected.json` built
/// in a temporary folder with its links and hard links, read once live and in the daily history, and followed while
/// accounts come and go.
@Suite("Orca's Codex homes")
struct OrcaCodexHomesTests {
    static var expected: [String: Any] {
        get throws { try Fixtures.json("codex-homes-expected.json") }
    }

    static let accounts = "data/orca/codex-accounts"
    static let day = "2026/12/01"
    /// 2026-12-01T00:00:00Z
    static let today: Int64 = 1_796_083_200_000

    /// A tree of the fixture: `home` is the user's folder, `data` Electron's app data folder in it.
    final class Tree {
        let directory: TempDirectory
        let root: String
        var configuration: MonitorConfiguration

        init(codexHome: String? = nil) throws {
            directory = try TempDirectory()
            root = LocationPaths.resolved(directory.path)
            configuration = MonitorConfiguration(enabledSources: [.codex])
            configuration.orcaHome = URL(fileURLWithPath: root + "/home", isDirectory: true)
            configuration.openclawHome = OpenClawHome(environment: ["OPENCLAW_STATE_DIR": root + "/claw"],
                                                      home: URL(fileURLWithPath: root + "/home", isDirectory: true))
            configuration.automaticRoots[.codex] = [
                URL(fileURLWithPath: root + "/" + (codexHome ?? "home/.codex") + "/sessions", isDirectory: true),
            ]
            try FileManager.default.createDirectory(atPath: root + "/home", withIntermediateDirectories: true)
        }

        private static let data = "home/Library/Application Support/"

        func path(_ relative: String) -> String {
            root + "/" + (relative.hasPrefix("data/") ? Self.data + relative.dropFirst(5) : relative)
        }

        func relative(_ path: String) -> String {
            let inside = String(path.dropFirst(root.count + 1))
            return inside.hasPrefix(Self.data) ? "data/" + inside.dropFirst(Self.data.count) : inside
        }

        func relativeNames(_ aliases: [String: String]) -> [String: String] {
            Dictionary(uniqueKeysWithValues: aliases.map { (relative($0.key), relative($0.value)) })
        }

        func build(_ entries: [[Any]]) throws {
            for entry in entries {
                let kind = try #require(entry[0] as? String), path = path(try #require(entry[1] as? String))
                if kind == "remove" {
                    try FileManager.default.removeItem(atPath: path)
                    continue
                }
                let folder = kind == "folder" ? path : (path as NSString).deletingLastPathComponent
                try FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true)
                switch kind {
                case "folder": break
                case "file":
                    let lines = try #require(entry[2] as? [String])
                    try write(path, lines, modified: entry.count > 3 ? 1_764_000_000 + (entry[3] as? NSNumber)!.doubleValue : nil)
                case "link":
                    try FileManager.default.createSymbolicLink(atPath: path, withDestinationPath: self.path(try #require(entry[2] as? String)))
                case "hardlink":
                    try FileManager.default.linkItem(atPath: self.path(try #require(entry[2] as? String)), toPath: path)
                default: Issue.record("unknown entry \(kind)")
                }
            }
        }

        func write(_ path: String, _ lines: [String], modified: TimeInterval? = nil) throws {
            try Data((lines.joined(separator: "\n") + "\n").utf8).write(to: URL(fileURLWithPath: path))
            if let modified {
                try FileManager.default.setAttributes([.modificationDate: Date(timeIntervalSince1970: modified)], ofItemAtPath: path)
            }
        }

        func append(_ path: String, _ lines: [String]) throws {
            let handle = try FileHandle(forWritingTo: URL(fileURLWithPath: path))
            defer { try? handle.close() }
            try handle.seekToEnd()
            try handle.write(contentsOf: Data((lines.joined(separator: "\n") + "\n").utf8))
        }
    }

    /// Keeps what the session tells the quota estimate.
    final class Sink: QuotaSpendSink, @unchecked Sendable {
        private(set) var homes = QuotaCodexHomes()
        func spend(_ record: ResponseRecord) {}
        func codexLines(_ lines: [QuotaCodexLine], creator: QuotaCodexCreator?) {}
        func codexHomes(_ homes: QuotaCodexHomes) { self.homes = homes }
    }

    static func rollout(_ name: String) -> String { day + "/rollout-2026-12-01T08-00-00-\(name).jsonl" }

    static func header(_ id: String) -> String {
        #"{"timestamp":"2026-12-01T08:00:00.000Z","type":"session_meta","payload":{"id":"\#(id)","cwd":"/work/atlas"}}"#
    }

    static func response(_ id: String, minute: Int, output: Int) -> String {
        #"{"timestamp":"2026-12-01T08:\#(minute < 10 ? "0" : "")\#(minute):05.000Z","type":"token_usage_record","payload":{"response_id":"\#(id)","usage":{"input_tokens":100,"cached_input_tokens":0,"output_tokens":\#(output),"reasoning_output_tokens":0}}}"#
    }

    /// The rollouts read, by the names of the fixture's tree.
    static func tracked(_ session: TranscriptSession, in tree: Tree) -> [String] {
        session.perfAgents().agents.map { tree.relative($0.id) }.sorted()
    }

    // MARK: - The fixture

    @Test func everyTreeGivesItsHomesAndEachRolloutOnce() throws {
        let cases = try #require(try Self.expected["cases"] as? [[String: Any]])
        #expect(cases.count == 7)
        for testCase in cases {
            let why = testCase.string("why") ?? "?"
            let wanted = try #require(testCase["expected"] as? [String: Any])
            let tree = try Tree(codexHome: testCase.string("codexHome"))
            try tree.build(try #require(testCase["tree"] as? [[Any]]))
            let homes = tree.configuration.orcaCodexHomes
            let roots = tree.configuration.resolvedRoots(for: .codex)
            #expect(roots.map(tree.relative) == wanted["roots"] as? [String], "\(why): roots")
            #expect(homes.accounts.map(tree.relative) == wanted["accounts"] as? [String], "\(why): accounts")
            #expect(homes.sharesHistory == wanted["sharedHistory"] as? Bool, "\(why): shared history")

            let sink = Sink()
            let session = TranscriptSession(configuration: tree.configuration, spendSink: sink)
            _ = session.seed(todayStartMs: 1_763_000_000_000)
            #expect(Self.tracked(session, in: tree) == (wanted["read"] as? [String])?.sorted(), "\(why): read")
            #expect(tree.relativeNames(sink.homes.names) == wanted["skipped"] as? [String: String], "\(why): skipped")
            #expect(sink.homes.several == (!homes.accounts.isEmpty || roots.count > 1), "\(why): several homes")
            var owners: [String: [String: Int]] = [:]
            for response in session.responses { owners[tree.relative(response.agentId), default: [:]][response.key] = response.usage.output }
            #expect(owners == wanted["owners"] as? [String: [String: Int]], "\(why): owners")

            // The history reads archives too, and nothing twice.
            let history = try HistoryScan.run(configuration: tree.configuration, timeZone: HistoryTests.utc)
            let archived = why.hasPrefix("shared history") ? 1 : 0
            #expect(history.days.reduce(0) { $0 + $1.totals.requests } == session.responses.count + archived, "\(why): history")
        }
    }

    @Test func homesComeAndGoWithoutARestart() throws {
        let steps = try #require(try Self.expected["live"] as? [[String: Any]])
        #expect(steps.count == 4)
        let tree = try Tree(), sink = Sink()
        try tree.build(try #require(steps[0]["do"] as? [[Any]]))
        let session = TranscriptSession(configuration: tree.configuration, spendSink: sink)
        _ = session.seed(todayStartMs: Self.today)
        var watched: [[String]] = []
        for (index, step) in steps.enumerated() {
            let why = step.string("why") ?? "?"
            if index > 0 {
                try tree.build(try #require(step["do"] as? [[Any]]))
                #expect(!session.openclawRootsChanged, "\(why): no restart")
                session.rediscover(todayStartMs: Self.today)
            }
            #expect(Self.tracked(session, in: tree) == step["read"] as? [String], "\(why): read")
            #expect(tree.relativeNames(sink.homes.names) == step["skipped"] as? [String: String], "\(why): skipped")
            watched.append(session.watchedPaths.map(tree.relative))
        }
        #expect(watched[0] == [Self.accounts] && watched[1] == ["home/.codex/sessions", Self.accounts])
        #expect(watched[2] == watched[1], "one watch serves every account")
        #expect(Set(session.responses.map(\.key)) == ["resp-1", "resp-2"], "a moved rollout's responses count once")
        #expect(sink.homes.orcaFolders.map(tree.relative) == [Self.accounts, "home/.local/share/orca/codex-accounts",
                                                              "data/orca/codex-runtime-home"], "found or not")
    }

    // MARK: - Linked rollouts while running

    @Test func aChangeOfAnyNameIsAChangeOfTheRolloutInUse() throws {
        let tree = try Tree()
        let used = "home/.codex/sessions/" + Self.rollout("a")
        let linked = "\(Self.accounts)/acct-1/home/sessions/" + Self.rollout("a")
        let later = "\(Self.accounts)/acct-1/home/sessions/2026/12/02/rollout-2026-12-01T08-00-00-a.jsonl"
        try tree.build([["file", used, [Self.header("s"), Self.response("r-1", minute: 1, output: 10)]],
                        ["hardlink", linked, used]])
        let session = TranscriptSession(configuration: tree.configuration)
        _ = session.seed(todayStartMs: Self.today)
        #expect(Self.tracked(session, in: tree) == [used])

        try tree.append(tree.path(linked), [Self.response("r-2", minute: 2, output: 20)])
        #expect(session.handleChanges(atCanonicalPaths: [tree.path(linked)]))
        // A name that appears between two rediscoveries, and Codex's own files beside the sessions.
        try tree.build([["hardlink", later, used]])
        try tree.append(tree.path(later), [Self.response("r-3", minute: 3, output: 30)])
        #expect(session.handleChanges(atCanonicalPaths: [tree.path(later)]))
        #expect(!session.handleChanges(atCanonicalPaths: [tree.path("\(Self.accounts)/acct-1/home/logs_2.sqlite")]))
        #expect(Self.tracked(session, in: tree) == [used])
        #expect(session.responses.map(\.usage.output).sorted() == [10, 20, 30])
        session.rediscover(todayStartMs: Self.today)
        #expect(Self.tracked(session, in: tree) == [used] && session.responses.count == 3)
    }

    @Test func aNewHomesHistoryIsNotReadFromItsBeginning() throws {
        let tree = try Tree()
        let yesterday = TimeInterval(Self.today) / 1000 - 86_400, now = Self.today + 8 * 3_600_000 + 2 * 60_000
        try tree.build([["file", "home/.codex/sessions/" + Self.rollout("a"), [Self.header("s")]]])
        let session = TranscriptSession(configuration: tree.configuration, clock: { now })
        _ = session.seed(todayStartMs: Self.today)
        let home = "\(Self.accounts)/acct-1/home"
        let old = tree.path(home + "/sessions/" + Self.rollout("old")), new = tree.path(home + "/sessions/" + Self.rollout("new"))
        try tree.build([["file", home + "/sessions/" + Self.rollout("new"), [Self.header("n"), Self.response("n-1", minute: 1, output: 5)]],
                        ["folder", home]])
        try tree.write(old, [Self.header("o"), Self.response("o-1", minute: 2, output: 7)], modified: yesterday)
        try tree.write(tree.path(home + "/config.toml"), [#"service_tier = "priority""#])
        session.rediscover(todayStartMs: Self.today)
        #expect(session.responses.map(\.key) == ["n-1"], "the old rollout starts at its end")
        let agent = session.advance(nowMs: now, todayStartMs: Self.today, emitsEvents: false).output.agents
            .first { $0.agent.id == new }?.agent
        #expect(EffortAndSpeed(facts: .empty, configured: agent?.configuredModes ?? .empty).speed?.mode == "fast", "its home's config.toml")

        try tree.append(old, [Self.response("o-2", minute: 3, output: 9)])
        #expect(session.handleChanges(atCanonicalPaths: [old]))
        #expect(Set(session.responses.map(\.key)) == ["n-1", "o-2"])
    }

    // MARK: - Homes

    @Test func atMost256AccountsCount() throws {
        let tree = try Tree()
        for index in 0..<258 {
            let folder = tree.path("\(Self.accounts)/a\(String(1000 + index).dropFirst())/home")
            try FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true)
        }
        let homes = tree.configuration.orcaCodexHomes
        #expect(homes.accounts.count == OrcaCodexHomes.accountLimit && homes.accounts.last?.hasSuffix("/a255/home") == true)
        #expect(homes.roots.isEmpty && homes.accountFolders.map(tree.relative) == [Self.accounts])
    }

    @Test func withoutOrcaNothingIsLookedAt() throws {
        let tree = try Tree()
        try tree.build([["file", "home/.codex/sessions/" + Self.rollout("a"), [Self.header("s")]], ["folder", "data/orca/agy-sessions"]])
        let homes = tree.configuration.orcaCodexHomes
        #expect(homes.accounts.isEmpty && homes.accountFolders.isEmpty && homes.roots.isEmpty && !homes.sharesHistory)
        let sink = Sink()
        let session = TranscriptSession(configuration: tree.configuration, spendSink: sink)
        _ = session.seed(todayStartMs: Self.today)
        #expect(sink.homes == QuotaCodexHomes() && session.watchedPaths.map(tree.relative) == ["home/.codex/sessions"])
        var hermetic = tree.configuration
        hermetic.orcaHome = nil
        #expect(hermetic.orcaCodexHomes == OrcaCodexHomes.none, "replaced automatic roots never look into the user's own folders")
    }

    @Test func anAccountsSessionsAreInTheDefaultLocationAlready() throws {
        let tree = try Tree()
        let sessions = "\(Self.accounts)/acct-1/home/sessions"
        try tree.build([["folder", sessions], ["folder", "home/.codex/sessions"]])
        let automatic = SourceLocations.automaticKeys(of: .codex, configuration: tree.configuration)
        var locations = SourceLocations()
        #expect(locations.add(tree.path(sessions), to: .codex, automatic: automatic) == .alreadyAutomatic)
        // Added by hand before it was found: listed, and read once.
        var configuration = tree.configuration
        configuration.locations[.codex] = [.automatic, .path(tree.path(sessions))]
        #expect(configuration.resolvedRoots(for: .codex).map(tree.relative) == ["home/.codex/sessions", sessions])
        configuration.locations[.codex] = [.path(tree.path("home/.codex/sessions"))]
        #expect(configuration.resolvedRoots(for: .codex).map(tree.relative) == ["home/.codex/sessions"], "one folder is narrower")
    }
}
