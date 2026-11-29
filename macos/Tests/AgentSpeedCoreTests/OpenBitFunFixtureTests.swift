import Darwin
import Foundation
import Testing
@testable import AgentSpeedCore

/// The shared OpenBitFun fixtures (`spec/fixtures/openbitfun`, `openbitfun-expected.json`, METRICS 4.21) through the
/// reader, the live source, the history and the `live` sequence of file states.
@Suite("OpenBitFun fixtures")
struct OpenBitFunFixtureTests {
    static var expected: [String: Any] { (try? Fixtures.json("openbitfun-expected.json")) ?? [:] }
    static let windowMs: Int64 = 15 * 60_000

    /// Sets a file's modification time to a Unix millisecond.
    static func setModified(_ path: String, ms: Int64) {
        let time = timespec(tv_sec: Int(ms / 1000), tv_nsec: Int(ms % 1000) * 1_000_000)
        var times = [time, time]
        _ = utimensat(AT_FDCWD, path, &times, 0)
    }

    /// A copy of `spec/fixtures/openbitfun` with the fixture's modification times; paths read as `openbitfun/…`.
    final class Copy {
        let directory: TempDirectory
        var root: String { directory.path }

        init() throws {
            directory = try TempDirectory()
            try FileManager.default.copyItem(at: Fixtures.root.appendingPathComponent("openbitfun"),
                                             to: directory.file("openbitfun"))
            let mtimes = try #require(OpenBitFunFixtureTests.expected["mtimes"] as? [String: NSNumber])
            for (relative, ms) in mtimes { OpenBitFunFixtureTests.setModified(path(relative), ms: ms.int64Value) }
        }

        func path(_ relative: String) -> String { directory.file(relative).path }
        func relative(_ path: String) -> String {
            path.hasPrefix(root + "/") ? String(path.dropFirst(root.count + 1)) : path
        }

        /// `@auto` is the automatic entry with the scenario's `home` as the macOS home folder and no variables.
        func roots(_ scenario: [String: Any]) -> [OpenBitFunRoot] {
            configuration(scenario).resolvedOpenbitfunRoots
        }

        func configuration(_ scenario: [String: Any]) -> MonitorConfiguration {
            var configuration = MonitorConfiguration(enabledSources: [.openbitfun])
            configuration.locations[.openbitfun] = (scenario["locations"] as? [String] ?? []).map {
                $0 == "@auto" ? .automatic : .path(path($0))
            }
            configuration.openbitfunAutomaticRoots = OpenBitFunPaths.automaticRoots(
                environment: [:], home: path(scenario.string("home") ?? "openbitfun/home"))
            return configuration
        }
    }

    static func scenario(_ name: String) throws -> [String: Any] {
        let scenarios = try #require(expected["scenarios"] as? [String: Any])
        return try #require(scenarios[name] as? [String: Any])
    }

    /// A response as `openbitfun_reference.py` writes it, agent ids relative to `relative`.
    static func view(_ record: ResponseRecord, relative: (String) -> String) -> [String: Any] {
        func value(_ number: Int64?) -> Any { number.map { NSNumber(value: $0) } ?? NSNull() }
        return [
            "key": record.key, "agentId": relative(record.agentId), "startMs": value(record.startMs),
            "endMs": NSNumber(value: record.endMs), "firstMs": value(record.firstMs),
            "model": (record.model as Any?) ?? NSNull(), "provider": (record.provider as Any?) ?? NSNull(), "final": record.isFinal, "fast": record.fast,
            "input": record.usage.input, "cachedInput": record.usage.cachedInput,
            "cacheWriteInput": record.usage.cacheWriteInput, "cacheWrite1hInput": record.usage.cacheWrite1hInput,
            "output": record.usage.output, "reasoning": record.usage.reasoning,
        ]
    }

    static func same(_ lhs: Any?, _ rhs: Any?) -> Bool {
        switch (lhs, rhs) {
        case (nil, nil): true
        case (nil, let value?), (let value?, nil): value is NSNull
        case (let left?, let right?): (left as AnyObject).isEqual(right)
        }
    }

    /// The responses each agent holds: the latest copy of each key, in first-emission order.
    static func responsesByAgent(_ emissions: [[OpenBitFunReader.Emission]]) -> [String: [ResponseRecord]] {
        var latest: [String: ResponseRecord] = [:]
        var order: [String] = []
        for emission in emissions.joined() {
            if latest.updateValue(emission.record, forKey: emission.record.key) == nil { order.append(emission.record.key) }
        }
        return Dictionary(grouping: order.compactMap { latest[$0] }, by: \.agentId)
    }

    /// The `agents` of a scenario against the reader's agents and the responses they emitted.
    static func compareAgents(_ wanted: [String: [String: Any]], reader: OpenBitFunReader,
                              responses: [String: [ResponseRecord]], copy: Copy, label: String) {
        #expect(Set(reader.agents.keys.map(copy.relative)) == Set(wanted.keys), "\(label) agents")
        for (id, want) in wanted {
            guard let agent = reader.agents[copy.path(id)] else { continue }
            let state = agent.state
            let got: [String: Any?] = [
                "project": state.project, "cwdPath": state.cwdPath, "model": state.model, "isSubagent": state.isSubagent,
                "parentId": agent.parentId.map(copy.relative), "phase": state.phase.rawValue,
                "phaseSinceMs": state.phaseSinceMs, "inFlightStartMs": state.inFlightStartMs, "lastLineMs": state.lastLineMs,
            ]
            for (field, value) in got {
                #expect(same(value, want[field]), "\(label) \(id) \(field): \(String(describing: value))")
            }
            let records = (responses[agent.id] ?? []).map { view($0, relative: copy.relative) }
            let wantedResponses = want["responses"] as? [[String: Any]] ?? []
            #expect(records.map { $0["key"] as? String } == wantedResponses.map { $0["key"] as? String }, "\(label) \(id) keys")
            for (record, wantRecord) in zip(records, wantedResponses) {
                for (field, value) in wantRecord where !same(record[field], value) {
                    Issue.record("\(label) \(id) \(wantRecord["key"] ?? "") \(field): \(record[field] ?? "nil") != \(value)")
                }
            }
        }
    }

    static func compareCommon(_ scenario: [String: Any], reader: OpenBitFunReader, copy: Copy, label: String) {
        #expect(reader.ledgers.map(copy.relative) == scenario["ledgers"] as? [String], "\(label) ledgers")
        #expect(reader.homes.map(copy.relative) == scenario["homes"] as? [String], "\(label) homes")
        let malformed = Dictionary(uniqueKeysWithValues: reader.malformed.map { (copy.relative($0.key), $0.value) })
        #expect(malformed == (scenario["malformed"] as? [String: Int]), "\(label) malformed")
        #expect(reader.unreadable.map(copy.relative) == scenario["unreadable"] as? [String], "\(label) unreadable")
    }

    // MARK: - Roots

    @Test func theAutomaticEntryFollowsTheVariablesOnMacOSAndLinux() throws {
        let cases = try #require(Self.expected["automatic"] as? [[String: Any]])
        let posix = cases.filter { $0.string("platform") != "windows" }
        #expect(posix.count == 8)
        for item in posix {
            let platform: OpenBitFunPaths.Platform = item.string("platform") == "linux" ? .linux : .macos
            let environment = item["env"] as? [String: String] ?? [:]
            let (ledger, home) = OpenBitFunPaths.automatic(environment: environment, home: try #require(item.string("home")),
                                                           platform: platform)
            #expect(ledger == item.string("ledger") && home == item.string("openbitfunHome"), "\(item)")
        }
        let roots = OpenBitFunPaths.automaticRoots(environment: [:], home: "/Users/dev")
        #expect(roots == [.ledger("/Users/dev/Library/Application Support/openbitfun/data/token_usage/records"),
                          .home("/Users/dev/.openbitfun")])
    }

    @Test func locationsResolveToALedgerAHomeOrBoth() throws {
        let copy = try Copy()
        let resolve = try #require(Self.expected["resolve"] as? [String: [String: Any]])
        #expect(resolve.count == 8)
        for (location, wanted) in resolve {
            let (ledger, home) = OpenBitFunRoot.location(copy.path(location)).resolved
            #expect(ledger.map(copy.relative) == wanted.string("ledger"), "\(location) ledger")
            #expect(home.map(copy.relative) == wanted.string("home"), "\(location) home")
        }
    }

    // MARK: - Scenarios

    /// The startup read of a day: the agents, their responses, the waiting record and the session count.
    @Test func theStartupReadMatchesTheScenario() throws {
        let scenario = try Self.scenario("startup")
        let copy = try Copy()
        let todayStartMs = try #require(scenario.int64("todayStartMs")), nowMs = try #require(scenario.int64("nowMs"))
        let reader = OpenBitFunReader(roots: copy.roots(scenario))
        reader.startup(sinceMs: todayStartMs - Self.windowMs, nowMs: nowMs)
        Self.compareCommon(scenario, reader: reader, copy: copy, label: "startup")
        #expect(reader.detected == scenario["detected"] as? Bool)
        #expect(reader.sessionCount(todayStartMs: todayStartMs) == scenario.int("sessionCount"))
        #expect(reader.waitingKeys == scenario["waiting"] as? [String])
        let agents = try #require(scenario["agents"] as? [String: [String: Any]])
        Self.compareAgents(agents, reader: reader, responses: Self.responsesByAgent([reader.emitted]), copy: copy,
                           label: "startup")
        #expect(reader.emitted.allSatisfy { $0.seeded })
    }

    /// The analysis of every ledger file (`history`, `locations`): agents, responses and parents with no waiting.
    @Test(arguments: ["history", "locations"])
    func theAnalysisReadsEveryLedgerFile(_ name: String) throws {
        let scenario = try Self.scenario(name)
        let copy = try Copy()
        let reader = OpenBitFunReader(roots: copy.roots(scenario))
        reader.complete()
        Self.compareCommon(scenario, reader: reader, copy: copy, label: name)
        let agents = try #require(scenario["agents"] as? [String: [String: Any]])
        Self.compareAgents(agents, reader: reader, responses: Self.responsesByAgent([reader.emitted]), copy: copy, label: name)
    }

    /// The history contributions per ledger date: identities, and the keys each date owns (METRICS 4.21 *History*).
    @Test(arguments: ["history", "locations"])
    func theContributionsMatchTheScenario(_ name: String) throws {
        let scenario = try Self.scenario(name)
        let copy = try Copy()
        let entries = OpenBitFunHistoryPlanner().plan(roots: copy.roots(scenario)) { _, _, _ in false }
        let wanted = try #require(scenario["contributions"] as? [String: [String: Any]])
        #expect(Set(entries.map { copy.relative($0.key) }) == Set(wanted.keys), "\(name) contributions")
        var deduper = Deduper.hashed()
        for entry in entries {
            let want = try #require(wanted[copy.relative(entry.key)])
            let files = Dictionary(uniqueKeysWithValues: entry.files.map { (copy.relative($0.path), [$0.size, $0.modifiedMs]) })
            #expect(files == want["files"] as? [String: [Int64]], "\(entry.key) files")
            let sessions = Dictionary(uniqueKeysWithValues: entry.sessions.map {
                (copy.relative($0.path), [$0.size, $0.modifiedMs])
            })
            #expect(sessions == want["sessions"] as? [String: [Int64]], "\(entry.key) sessions")
            let owned = entry.records.filter { deduper.claim($0.key, for: entry.fileID) != .otherFile }.map(\.key)
            _ = deduper.finishFile()
            #expect(owned == want["keys"] as? [String], "\(entry.key) keys")
        }
    }

    /// The UTC day totals through the history analysis; a second run reads nothing.
    @Test(arguments: ["history", "locations"])
    func theHistoryMatchesTheDayTotals(_ name: String) throws {
        let scenario = try Self.scenario(name)
        let copy = try Copy()
        let analyzer = try HistoryAnalyzer(database: HistoryDatabase.inMemory())
        let configuration = copy.configuration(scenario)
        let options = HistoryAnalyzer.Options(timeZone: HistoryTests.utc)
        let first = try analyzer.run(configuration: configuration, options: options)
        let days = analyzer.days(sources: [.openbitfun])
        let wanted = try #require(scenario["history"] as? [String: [String: Any]])
        #expect(days.map(\.day) == wanted.keys.sorted(), "\(name) days")
        for day in days {
            let want = try #require(wanted[day.day])
            let label = "\(name) \(day.day)"
            #expect(day.totals.requests == want.int("requests"), "\(label) requests")
            #expect(day.totals.input == want.int("input") && day.totals.output == want.int("output"), "\(label) tokens")
            #expect(day.totals.cachedInput == want.int("cachedInput"), "\(label) cached")
            #expect(day.totals.cacheWriteInput == want.int("cacheWriteInput"), "\(label) cache write")
            #expect(day.totals.reasoning == want.int("reasoning"), "\(label) reasoning")
            #expect(day.measuredOutput == want.int("measuredOutput") && day.measuredMs == want.int64("measuredMs"),
                    "\(label) measured")
            #expect(day.agents == want.int("agents"), "\(label) agents")
            let models = try #require(want["models"] as? [String: [String: Any]])
            #expect(day.models.count == models.count, "\(label) models")
            for model in day.models {
                let modelWant = try #require(models[model.model], "\(label) \(model.model)")
                #expect(model.requests == modelWant.int("requests") && model.output == modelWant.int("output"),
                        "\(label) \(model.model)")
                #expect(model.measuredOutput == modelWant.int("measuredOutput")
                    && model.measuredMs == modelWant.int64("measuredMs"), "\(label) \(model.model) measured")
            }
        }
        #expect(first.filesAnalyzed == (scenario["contributions"] as? [String: Any])?.count)
        let second = try analyzer.run(configuration: configuration, options: options)
        #expect(second.filesAnalyzed == 0, "nothing changed: nothing is read again")
    }

    /// The startup scenario through the live source: seeded upserts, every agent handed over, parents.
    @Test func theLiveSourceSeedsTheStartupScenario() throws {
        let scenario = try Self.scenario("startup")
        let copy = try Copy()
        let todayStartMs = try #require(scenario.int64("todayStartMs")), nowMs = try #require(scenario.int64("nowMs"))
        let source = OpenBitFunSource(roots: copy.roots(scenario), clock: { nowMs })
        #expect(source.detected)
        let update = source.seed(todayStartMs: todayStartMs)
        #expect(update.upserts.allSatisfy { $0.seeded } && update.upserts.allSatisfy { $0.upsert.isCompletion })
        let agents = try #require(scenario["agents"] as? [String: [String: Any]])
        #expect(Set(update.agents.keys.map(copy.relative)) == Set(agents.keys))
        #expect(source.activeSessionCount(todayStartMs: todayStartMs) == scenario.int("sessionCount"))
        let parents = source.parentLinks
        for (id, want) in agents {
            #expect(parents[copy.path(id)].map(copy.relative) == want.string("parentId"), "\(id) parent")
            #expect(update.agents[copy.path(id)]?.source == .openbitfun)
            let keys = (want["responses"] as? [[String: Any]] ?? []).compactMap { $0.string("key") }
            #expect(update.upserts.filter { $0.upsert.record.agentId == copy.path(id) }.map(\.upsert.record.key) == keys,
                    "\(id) upserts")
        }
        #expect(source.poll().isEmpty, "nothing changed: nothing is emitted again")
        #expect(source.rediscover(todayStartMs: todayStartMs).upserts.isEmpty)
    }

    // MARK: - Live

    /// `live`: file states replayed in order; each read emits exactly what the reference emits (METRICS 4.21 *Updates*).
    @Test func theLiveSequenceUpdatesResponsesAsTheyGetTiming() throws {
        let live = try #require(Self.expected["live"] as? [String: Any])
        let steps = try #require(live["steps"] as? [[String: Any]])
        let todayStartMs = try #require(live.int64("todayStartMs"))
        let directory = try TempDirectory()
        let scratch = directory.file("live").path
        let relative: (String) -> String = { $0.hasPrefix(scratch + "/") ? String($0.dropFirst(scratch.count + 1)) : $0 }
        let locations = try #require(live["locations"] as? [String])
        let reader = OpenBitFunReader(roots: locations.map { .location((scratch as NSString).appendingPathComponent($0)) })
        var reads = 0
        for (index, step) in steps.enumerated() {
            if let write = step.string("write") {
                let path = (scratch as NSString).appendingPathComponent(write)
                try FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent,
                                                        withIntermediateDirectories: true)
                let text: Data = if let text = step.string("text") {
                    Data(text.utf8)
                } else {
                    try JSONSerialization.data(withJSONObject: try #require(step["doc"]))
                }
                try text.write(to: URL(fileURLWithPath: path))
                Self.setModified(path, ms: try #require(step.int64("mtime")))
                continue
            }
            reads += 1
            let nowMs = try #require(step.int64("nowMs"))
            if step.string("read") == "startup" {
                reader.startup(sinceMs: todayStartMs - Self.windowMs, nowMs: nowMs)
            } else {
                reader.cycle(nowMs: nowMs, sinceMs: todayStartMs - Self.windowMs, scope: .full)
            }
            let label = "step \(index + 1)"
            let emitted = reader.emitted.map { Self.view($0.record, relative: relative) }
            let wanted = try #require(step["emitted"] as? [[String: Any]])
            #expect(emitted.map { $0["key"] as? String } == wanted.map { $0["key"] as? String }, "\(label) emitted")
            for (record, want) in zip(emitted, wanted) {
                for (field, value) in want where !Self.same(record[field], value) {
                    Issue.record("\(label) \(want["key"] ?? "") \(field): \(record[field] ?? "nil") != \(value)")
                }
            }
            if let malformed = step["malformed"] as? [String: Int] {
                let got = Dictionary(uniqueKeysWithValues: reader.malformed.map { (relative($0.key), $0.value) })
                #expect(got == malformed, "\(label) malformed")
            }
            let agents = try #require(step["agents"] as? [String: [String: Any]])
            #expect(Set(reader.agents.keys.map(relative)) == Set(agents.keys), "\(label) agent ids")
            for (id, want) in agents {
                let state = try #require(reader.agents[(scratch as NSString).appendingPathComponent(id)]?.state)
                let got: [String: Any?] = ["phase": state.phase.rawValue, "phaseSinceMs": state.phaseSinceMs,
                                           "lastLineMs": state.lastLineMs]
                for (field, value) in want { #expect(Self.same(got[field] ?? nil, value), "\(label) \(id) \(field)") }
            }
        }
        #expect(reads == steps.filter { $0["read"] != nil }.count && reads >= 8)
    }

    /// The same sequence through the live source's watcher path: the changed paths name what to read again, then the
    /// periodic rediscovery tries the waiting records again.
    @Test func theWatcherPathReadsWhatChanged() throws {
        let live = try #require(Self.expected["live"] as? [String: Any])
        let steps = try #require(live["steps"] as? [[String: Any]])
        let todayStartMs = try #require(live.int64("todayStartMs"))
        let directory = try TempDirectory()
        let scratch = LocationPaths.resolved(directory.path) + "/live"
        let locations = try #require(live["locations"] as? [String])
        let clock = OSAllocatedNow()
        let source = OpenBitFunSource(roots: locations.map { .location((scratch as NSString).appendingPathComponent($0)) },
                                      clock: { clock.value })
        var changed: Set<String> = []
        var emitted: [[String]] = []
        for step in steps {
            if let write = step.string("write") {
                let path = (scratch as NSString).appendingPathComponent(write)
                try FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent,
                                                        withIntermediateDirectories: true)
                try Data((step.string("text") ?? "").utf8).write(to: URL(fileURLWithPath: path))
                Self.setModified(path, ms: try #require(step.int64("mtime")))
                changed.insert(path)
                continue
            }
            clock.value = try #require(step.int64("nowMs"))
            var updates: [OpenBitFunSource.Update]
            if step.string("read") == "startup" {
                updates = [source.seed(todayStartMs: todayStartMs)]
            } else {
                updates = [source.handleChanges(atCanonicalPaths: changed)]
                updates.append(source.rediscover(todayStartMs: todayStartMs))
            }
            changed = []
            let upserts = updates.flatMap(\.upserts)
            emitted.append(upserts.map(\.upsert.record.key))
            // Startup and the roots that appear while running (`late`) are read as at startup: no live events.
            #expect(upserts.allSatisfy {
                $0.seeded == (step.string("read") == "startup" || $0.upsert.record.agentId.hasPrefix(scratch + "/late/"))
            })
        }
        let wanted = steps.compactMap { $0["emitted"] as? [[String: Any]] }.map { $0.compactMap { $0.string("key") } }
        #expect(emitted == wanted)
    }

    // MARK: - Traffic

    @Test func theCommandLineEditionAndTheDesktopExecutableAreAgentProcesses() {
        let mac = AgentProcessRules(platform: TrafficPlatform(kind: .macos, home: "/Users/dev"))
        let windows = AgentProcessRules(platform: TrafficPlatform(kind: .windows, home: "C:\\Users\\dev"))
        func source(_ rules: AgentProcessRules, _ executable: String) -> SourceKind? {
            rules.source(executable: executable, arguments: { [] }, ancestorExecutables: [])
        }
        #expect(source(mac, "/Applications/OpenBitFun.app/Contents/MacOS/openbitfun-desktop") == .openbitfun)
        #expect(source(mac, "/Users/dev/.local/bin/openbitfun") == .openbitfun)
        #expect(source(mac, "/Applications/OpenBitFun.app/Contents/MacOS/openbitfun-miniapp-shell") == nil)
        #expect(source(windows, "C:\\Users\\dev\\AppData\\Local\\OpenBitFun\\OpenBitFun-Desktop.exe") == .openbitfun)
    }
}

/// A mutable clock value the live source reads.
final class OSAllocatedNow: @unchecked Sendable {
    private let lock = NSLock()
    private var current: Int64 = 0

    var value: Int64 {
        get { lock.withLock { current } }
        set { lock.withLock { current = newValue } }
    }
}
