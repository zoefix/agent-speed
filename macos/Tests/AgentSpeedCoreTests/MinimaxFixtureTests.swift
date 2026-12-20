import Foundation
import Testing
@testable import AgentSpeedCore

/// The shared MiniMax Code fixtures (`spec/fixtures/minimax`, `minimax-expected.json`, METRICS 4.24) through the live
/// source, its live reads and the history planner.
@Suite("MiniMax Code fixtures")
struct MinimaxFixtureTests {
    static var expected: [String: Any] { (try? Fixtures.json("minimax-expected.json")) ?? [:] }
    static let blankEnvironment = ["MINIMAX_DATA_DIR": "", "MAVIS_DATA_DIR": ""]

    /// A copy of `spec/fixtures/minimax`.
    final class Copy {
        let directory: TempDirectory
        var root: String { directory.path }
        var home: String { path("minimax/home") }

        init() throws {
            directory = try TempDirectory()
            try FileManager.default.copyItem(at: Fixtures.root.appendingPathComponent("minimax"),
                                             to: directory.file("minimax"))
        }

        func path(_ relative: String) -> String { directory.file(relative).path }
        func relative(_ path: String) -> String { String(path.dropFirst(root.count + 1)) }

        func roots(_ locations: [String], environment: [String: String] = MinimaxFixtureTests.blankEnvironment) -> [MinimaxRoot] {
            locations.flatMap { location -> [MinimaxRoot] in
                location == "@auto" ? MinimaxPaths.automaticRoots(environment: environment, home: home)
                    : [.location(path(location))]
            }
        }

        var createdFiles: [String] {
            let names = FileManager.default.enumerator(atPath: root)?.allObjects as? [String] ?? []
            return names.filter { $0.hasSuffix("-wal") || $0.hasSuffix("-shm") || $0.hasSuffix("-journal") }
        }
    }

    /// What the reader holds for each agent, in the shape of the expectation.
    struct Collected {
        var records: [String: [String: ResponseRecord]] = [:]
        var order: [String: [String]] = [:]

        mutating func add(_ update: MinimaxSource.Update) {
            for entry in update.upserts {
                let record = entry.upsert.record
                if records[record.agentId, default: [:]].updateValue(record, forKey: record.key) == nil {
                    order[record.agentId, default: []].append(record.key)
                }
            }
        }

        func responses(_ agent: String) -> [ResponseRecord] { (order[agent] ?? []).compactMap { records[agent]?[$0] } }
    }

    static func scenario(_ name: String) throws -> [String: Any] {
        let scenarios = try #require(expected["scenarios"] as? [String: Any])
        return try #require(scenarios[name] as? [String: Any])
    }

    static func compare(_ record: ResponseRecord, _ wanted: [String: Any], copy: Copy, _ label: String) {
        let label = label + " " + record.key
        #expect(record.key == wanted.string("key"), "\(label) key")
        #expect(copy.relative(record.agentId) == wanted.string("agentId"), "\(label) agent")
        #expect(record.startMs == wanted.int64("startMs"), "\(label) start")
        #expect(record.endMs == wanted.int64("endMs"), "\(label) end")
        #expect(record.firstMs == wanted.int64("firstMs"), "\(label) first")
        #expect(record.usage.input == wanted.int("input"), "\(label) input")
        #expect(record.usage.cachedInput == wanted.int("cachedInput"), "\(label) cached")
        #expect(record.usage.cacheWriteInput == wanted.int("cacheWriteInput"), "\(label) cache write")
        #expect(record.usage.cacheWrite1hInput == wanted.int("cacheWrite1hInput"), "\(label) 1h")
        #expect(record.usage.output == wanted.int("output"), "\(label) output")
        #expect(record.usage.reasoning == wanted.int("reasoning"), "\(label) reasoning")
        #expect(record.model == wanted.string("model"), "\(label) model")
        #expect(record.provider == wanted.string("provider"), "\(label) provider")
        #expect(record.isFinal == wanted["final"] as? Bool && record.fast == wanted["fast"] as? Bool, "\(label) flags")
        #expect(record.requestCount == 1 && record.source == .minimaxCode, "\(label) source")
    }

    static func compare(_ action: ToolAction, _ wanted: [String: Any], _ label: String) {
        #expect(action.tool == wanted.string("tool"), "\(label) tool")
        #expect(action.call.digest.hex == wanted.string("digest"), "\(label) digest")
        #expect(action.callMs == wanted.int64("callMs"), "\(label) call")
        #expect(action.resultMs == wanted.int64("resultMs"), "\(label) result")
        #expect(action.failed == wanted["failed"] as? Bool, "\(label) failed")
        #expect(action.model == wanted.string("model"), "\(label) model")
    }

    /// Every expected agent's view against the source's states, responses, actions and parents.
    static func compare(_ source: MinimaxSource, _ collected: Collected, _ agents: [String: [String: Any]], copy: Copy,
                        _ name: String) throws {
        let states = source.agentStates
        #expect(Set(states.keys.map(copy.relative)) == Set(agents.keys), "\(name) agents")
        let parents = source.parentLinks
        for (agent, wanted) in agents {
            let id = copy.path(agent)
            let state = try #require(states[id], "\(name) \(agent) state")
            let label = "\(name) \(agent)"
            #expect(state.project == wanted.string("project"), "\(label) project")
            #expect(state.cwdPath == wanted.string("cwdPath"), "\(label) cwd")
            #expect(state.model == wanted.string("model"), "\(label) model")
            #expect(state.isSubagent == wanted["isSubagent"] as? Bool, "\(label) sub-agent")
            #expect(parents[id].map(copy.relative) == wanted.string("parentId"), "\(label) parent")
            #expect(state.phase.rawValue == wanted.string("phase"), "\(label) phase")
            #expect(state.inFlightStartMs == wanted.int64("inFlightStartMs"), "\(label) in flight")
            #expect(state.lastLineMs == wanted.int64("lastLineMs"), "\(label) last line")
            #expect(state.malformedLines == wanted.int("malformedLines"), "\(label) malformed")
            let responses = try #require(wanted["responses"] as? [[String: Any]])
            let records = collected.responses(id)
            #expect(records.map(\.key) == responses.compactMap { $0.string("key") }, "\(label) keys")
            for (record, want) in zip(records, responses) { compare(record, want, copy: copy, label) }
            let actions = try #require(wanted["actions"] as? [[String: Any]])
            #expect(state.actions.actions.count == actions.count, "\(label) actions")
            for (action, want) in zip(state.actions.actions, actions) { compare(action, want, label) }
        }
    }

    @Test func locationsResolveToOneDatabase() throws {
        let copy = try Copy()
        let resolve = try #require(Self.expected["resolve"] as? [String: Any])
        for (location, wanted) in resolve {
            #expect(MinimaxRoot.location(copy.path(location)).database.map(copy.relative) == wanted as? String, "\(location)")
        }
    }

    @Test func theAutomaticEntryReadsTheDataFolderThenEveryProfile() throws {
        let copy = try Copy()
        let cases = try #require(Self.expected["automatic"] as? [String: [String: Any]])
        for (name, wanted) in cases {
            let raw = try #require(wanted["env"] as? [String: String])
            let environment = raw.mapValues { value in
                MinimaxPaths.trimmed(value) == nil ? value : copy.path(value)
            }
            let databases = MinimaxPaths.databases(MinimaxPaths.automaticRoots(environment: environment, home: copy.home))
            #expect(databases.map(copy.relative) == wanted["databases"] as? [String], "\(name)")
        }
    }

    /// The startup read with the scenario's window; the history scenarios (no window) read every session, which an early
    /// start of day does too, since every fixture session has `updated_at_ms`.
    @Test(arguments: ["startup", "history", "unsupported", "advisor"])
    func theLiveSourceReadsEveryScenario(_ name: String) throws {
        let scenario = try Self.scenario(name)
        let copy = try Copy()
        let roots = copy.roots(scenario["locations"] as? [String] ?? [])
        #expect(MinimaxPaths.databases(roots).map(copy.relative) == scenario["databases"] as? [String], "\(name) databases")
        let since = scenario.int64("sinceMs") ?? 0
        let source = MinimaxSource(roots: roots)
        var deduper = Deduper()
        let update = source.seed(todayStartMs: since + TranscriptSession.startupLookbackMs, deduper: &deduper)
        #expect(source.detected)
        let seeded = update.upserts.allSatisfy { $0.seeded }
        #expect(seeded, "startup responses raise no live event")
        var collected = Collected()
        collected.add(update)
        let agents = try #require(scenario["agents"] as? [String: [String: Any]])
        try Self.compare(source, collected, agents, copy: copy, name)
        #expect(source.hasUnsupported == (name == "unsupported"), "\(name) unsupported")
        #expect(copy.createdFiles.isEmpty, "reading creates no -wal, -shm or journal")
    }

    /// The history planner reads the same calls as the history read of the reference (every row of every database).
    @Test(arguments: ["history", "unsupported"])
    func theHistoryPlannerReadsTheSameCalls(_ name: String) throws {
        let scenario = try Self.scenario(name)
        let copy = try Copy()
        let roots = copy.roots(scenario["locations"] as? [String] ?? [])
        let planner = MinimaxHistoryPlanner()
        let planned = planner.plan(roots: roots) { _, _, _ in false }
        var deduper = Deduper.hashed()
        var byAgent: [String: [ResponseRecord]] = [:]
        var calls: [String: Int] = [:]
        for database in planned {
            for entry in try #require(planner.read(database, deduper: &deduper)) {
                let records = entry.records.filter { deduper.claim($0.key, for: database.fileID) != .otherFile }
                _ = deduper.finishFile()
                if !records.isEmpty { byAgent[copy.relative(entry.key)] = records }
                calls[copy.relative(entry.key)] = entry.completions.filter {
                    if case .call = $0 { return true } else { return false }
                }.count
            }
        }
        let agents = try #require(scenario["agents"] as? [String: [String: Any]])
        let withCalls = agents.filter { !(($0.value["responses"] as? [Any]) ?? []).isEmpty }
        #expect(Set(byAgent.keys) == Set(withCalls.keys), "\(name) agents with calls")
        for (agent, wanted) in agents {
            let responses = try #require(wanted["responses"] as? [[String: Any]])
            let records = byAgent[agent] ?? []
            #expect(records.map(\.key) == responses.compactMap { $0.string("key") }, "\(name) \(agent) keys")
            for (record, want) in zip(records, responses) { Self.compare(record, want, copy: copy, "\(name) history") }
            let finished = (wanted["actions"] as? [[String: Any]] ?? []).filter { $0["resultMs"] is NSNumber }
            #expect((calls[agent] ?? 0) == finished.count, "\(name) \(agent) finished calls")
        }
        let again = planner.plan(roots: roots) { _, _, _ in true }
        #expect(again.isEmpty, "nothing changed: nothing is read again")
        #expect(copy.createdFiles.isEmpty)
    }

    /// Each state copied over the live database in turn and read again by the same reader: a pending row rewritten in
    /// place, a token row of an applied step, a turn's ingress status and a new session whose turn failed.
    @Test func theLiveSequenceMatchesEveryStep() throws {
        let live = try #require(Self.expected["live"] as? [String: Any])
        let states = try #require(live["states"] as? [String])
        let steps = try #require(live["steps"] as? [[String: [String: Any]]])
        let copy = try Copy()
        let database = copy.path("minimax/live/v2/sqlite/runtime-state.sqlite")
        let source = MinimaxSource(roots: [.location(copy.path("minimax/live"))])
        var deduper = Deduper()
        var collected = Collected()
        for (index, state) in states.enumerated() {
            let bytes = try Data(contentsOf: URL(fileURLWithPath: copy.path("minimax/live-states/" + state)))
            let handle = try FileHandle(forWritingTo: URL(fileURLWithPath: database))
            try handle.truncate(atOffset: 0)
            try handle.write(contentsOf: bytes)
            try handle.close()
            try FileManager.default.setAttributes([.modificationDate: Date(timeIntervalSince1970: 1_800_000_000 + Double(index))],
                                                  ofItemAtPath: database)
            let update: MinimaxSource.Update
            if index == 0 {
                let since = try #require(live["sinceMs"] as? NSNumber).int64Value
                update = source.seed(todayStartMs: since + TranscriptSession.startupLookbackMs, deduper: &deduper)
            } else {
                update = source.poll(deduper: &deduper)
                let live = update.upserts.allSatisfy { !$0.seeded }
                #expect(live, "step \(index): live responses")
            }
            collected.add(update)
            try Self.compare(source, collected, steps[index], copy: copy, "live step \(index)")
        }
        #expect(copy.createdFiles.isEmpty)
    }
}
