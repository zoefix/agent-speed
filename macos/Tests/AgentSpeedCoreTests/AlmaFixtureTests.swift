import Foundation
import Testing
@testable import AgentSpeedCore

/// The shared Alma fixtures (`spec/fixtures/alma`, `alma-expected.json`, METRICS 4.25) through the live source, its live
/// reads and the history planner.
@Suite("Alma fixtures")
struct AlmaFixtureTests {
    static var expected: [String: Any] { (try? Fixtures.json("alma-expected.json")) ?? [:] }

    /// A copy of `spec/fixtures/alma`.
    final class Copy {
        let directory: TempDirectory
        var root: String { directory.path }

        init() throws {
            directory = try TempDirectory()
            try FileManager.default.copyItem(at: Fixtures.root.appendingPathComponent("alma"), to: directory.file("alma"))
        }

        func path(_ relative: String) -> String { directory.file(relative).path }
        func relative(_ path: String) -> String { String(path.dropFirst(root.count + 1)) }

        /// Writes a state over a database in place, as SQLite does: the same file with other contents.
        func overwrite(_ database: String, with state: String, step: Int) throws {
            let bytes = try Data(contentsOf: directory.file(state))
            let handle = try FileHandle(forWritingTo: directory.file(database))
            try handle.truncate(atOffset: 0)
            try handle.write(contentsOf: bytes)
            try handle.close()
            try FileManager.default.setAttributes([.modificationDate: Date(timeIntervalSince1970: 1_800_000_000 + Double(step))],
                                                  ofItemAtPath: path(database))
        }

        var createdFiles: [String] {
            let names = FileManager.default.enumerator(atPath: root)?.allObjects as? [String] ?? []
            return names.filter { $0.hasSuffix("-wal") || $0.hasSuffix("-shm") || $0.hasSuffix("-journal") }
        }
    }

    /// The order of the expectations: `endMs`, then key.
    static func ordered(_ records: some Sequence<ResponseRecord>) -> [ResponseRecord] {
        records.sorted { ($0.endMs, $0.key) < ($1.endMs, $1.key) }
    }

    static func compare(_ records: [ResponseRecord], _ wanted: [[String: Any]], copy: Copy, _ label: String) {
        #expect(records.map(\.key) == wanted.compactMap { $0.string("key") }, "\(label) keys")
        for (record, want) in zip(records, wanted) {
            let label = label + " " + record.key
            #expect(copy.relative(record.agentId) == want.string("agentId"), "\(label) agent")
            #expect(record.startMs == want.int64("startMs"), "\(label) start")
            #expect(record.endMs == want.int64("endMs"), "\(label) end")
            #expect(record.firstMs == nil && want.int64("firstMs") == nil, "\(label) first")
            #expect(record.usage.input == want.int("input"), "\(label) input")
            #expect(record.usage.cachedInput == want.int("cachedInput"), "\(label) cached")
            #expect(record.usage.cacheWriteInput == want.int("cacheWriteInput"), "\(label) cache write")
            #expect(record.usage.cacheWrite1hInput == want.int("cacheWrite1hInput"), "\(label) 1h")
            #expect(record.usage.output == want.int("output"), "\(label) output")
            #expect(record.usage.reasoning == want.int("reasoning"), "\(label) reasoning")
            #expect(record.model == want.string("model"), "\(label) model")
            #expect(record.provider == want.string("provider"), "\(label) provider")
            #expect(record.isFinal == want["final"] as? Bool && record.fast == want["fast"] as? Bool, "\(label) flags")
            #expect(record.requestCount == want.int("requestCount") && record.source == .alma, "\(label) requests")
        }
    }

    /// Every expected agent against the source's states, parents and responses, and the calls no agent has.
    static func compare(_ source: AlmaSource, _ records: [String: ResponseRecord], _ wanted: [String: Any], copy: Copy,
                        _ name: String) throws {
        let agents = try #require(wanted["agents"] as? [String: [String: Any]])
        let states = source.agentStates
        #expect(Set(states.keys.map(copy.relative)) == Set(agents.keys), "\(name) agents")
        let parents = source.parentLinks
        for (agent, want) in agents {
            let id = copy.path(agent)
            let label = "\(name) \(agent)"
            let state = try #require(states[id], "\(label) state")
            #expect(state.project == want.string("project"), "\(label) project")
            #expect(state.cwdPath == want.string("cwdPath"), "\(label) cwd")
            #expect(state.model == want.string("model"), "\(label) model")
            #expect(state.isSubagent == want["isSubagent"] as? Bool, "\(label) sub-agent")
            #expect(parents[id].map(copy.relative) == want.string("parentId"), "\(label) parent")
            #expect(state.phase.rawValue == want.string("phase"), "\(label) phase")
            #expect(state.inFlightStartMs == want.int64("inFlightStartMs"), "\(label) in flight")
            #expect(state.lastLineMs == want.int64("lastLineMs"), "\(label) last line")
            #expect(state.malformedLines == want.int("malformedLines"), "\(label) malformed")
            #expect(state.actions.actions.isEmpty, "\(label): Alma stores no tool calls")
            compare(ordered(records.values.filter { $0.agentId == id }), try #require(want["responses"] as? [[String: Any]]),
                    copy: copy, label)
        }
        compare(ordered(records.values.filter { states[$0.agentId] == nil }), try #require(wanted["others"] as? [[String: Any]]),
                copy: copy, "\(name) others")
    }

    @Test func theAutomaticEntryIsTheDataFolder() throws {
        let cases = try #require(Self.expected["automatic"] as? [[String: Any]])
        for wanted in cases where wanted.string("platform") == "macos" {
            let folders = AlmaPaths.automaticFolders(environment: wanted["env"] as? [String: String] ?? [:],
                                                     home: wanted.string("home") ?? "")
            #expect(folders == wanted["folders"] as? [String])
        }
    }

    @Test func modelsAreSplitFromTheirProvider() throws {
        let models = try #require(Self.expected["models"] as? [String: [Any]])
        #expect(!models.isEmpty)
        for (raw, wanted) in models {
            let split = AlmaCalls.split(raw)
            #expect(split.model == wanted[0] as? String && split.providerId == wanted[1] as? String, "\(raw)")
        }
    }

    @Test(arguments: ["startup", "copyAlone", "fewTables"])
    func theLiveSourceReadsEveryScenario(_ name: String) throws {
        let scenarios = try #require(Self.expected["scenarios"] as? [String: [String: Any]])
        let scenario = try #require(scenarios[name])
        let copy = try Copy()
        let roots = (scenario["locations"] as? [String] ?? []).map(copy.path)
        #expect(AlmaPaths.databases(in: roots).map(copy.relative) == scenario["databases"] as? [String], "\(name) databases")
        let source = AlmaSource(roots: roots)
        var deduper = Deduper()
        let since = try #require(scenario.int64("sinceMs"))
        let update = source.seed(todayStartMs: since + TranscriptSession.startupLookbackMs, deduper: &deduper)
        let seeded = update.upserts.allSatisfy { $0.seeded && $0.upsert.isCompletion }
        #expect(source.detected && seeded, "startup responses raise no live event")
        let records = Dictionary(uniqueKeysWithValues: update.upserts.map { ($0.upsert.record.key, $0.upsert.record) })
        try Self.compare(source, records, scenario, copy: copy, name)
        #expect(source.hasUnsupported == !(scenario["unsupported"] as? [String] ?? []).isEmpty, "\(name) unsupported")
        #expect(source.unreadableCount == 0 && copy.createdFiles.isEmpty, "reading creates no -wal, -shm or journal")
    }

    /// Each state copied over the live database in turn and read by the same reader: a step after a step, a turn that
    /// ends, a steered turn, rows a clean-up moved and a deleted thread.
    @Test func theLiveSequenceMatchesEveryStep() throws {
        let live = try #require(Self.expected["live"] as? [String: Any])
        let states = try #require(live["states"] as? [String])
        let steps = try #require(live["steps"] as? [[String: Any]])
        let database = try #require(live.string("database"))
        let since = try #require(live.int64("sinceMs"))
        let copy = try Copy()
        let source = AlmaSource(roots: [copy.path((database as NSString).deletingLastPathComponent)])
        var deduper = Deduper()
        var records: [String: ResponseRecord] = [:]
        var completions: [String] = []
        for (index, state) in states.enumerated() {
            try copy.overwrite(database, with: "alma/live-states/" + state, step: index)
            let update = index == 0
                ? source.seed(todayStartMs: since + TranscriptSession.startupLookbackMs, deduper: &deduper)
                : source.poll(deduper: &deduper)
            for entry in update.upserts {
                records[entry.upsert.record.key] = entry.upsert.record
                if entry.upsert.isCompletion { completions.append(entry.upsert.record.key) }
                // The rows of the last two states are not where they were: the startup window is read again, silently.
                #expect(entry.seeded == (index == 0 || index >= 4), "step \(index) \(entry.upsert.record.key)")
            }
            try Self.compare(source, records, steps[index], copy: copy, "live step \(index)")
        }
        #expect(completions.count == records.count && Set(completions) == Set(records.keys), "one completion per response")
        #expect(source.poll(deduper: &deduper).isEmpty, "nothing changed: nothing is read")
        #expect(copy.createdFiles.isEmpty)
    }

    /// The planner's dates before and after Alma's clean-up, stored the way the history stores them, and an analysis
    /// that starts after it.
    @Test func theHistoryKeepsTheDatesThatLostRows() throws {
        let history = try #require(Self.expected["history"] as? [String: Any])
        let states = try #require(history["states"] as? [String])
        let steps = try #require(history["steps"] as? [[String: [String: Any]]])
        let database = try #require(history.string("database"))
        let copy = try Copy()
        let roots = [copy.path((database as NSString).deletingLastPathComponent)]
        let planner = AlmaHistoryPlanner()
        var stored: [String: DevinHistoryEntry] = [:]
        for (index, state) in states.enumerated() {
            try copy.overwrite(database, with: "alma/history-states/" + state, step: index)
            let planned = planner.plan(roots: roots) { key, size, modified in
                guard let previous = stored[key] else { return false }
                return size < previous.size || (size == previous.size && modified == previous.modified)
            }
            for entry in planned { stored[entry.key] = entry }
            try Self.compare(stored, steps[index], database: database, copy: copy, "history step \(index)")
        }
        let planned = AlmaHistoryPlanner().plan(roots: roots) { _, _, _ in false }
        let fresh = try #require(history["fresh"] as? [String: [String: Any]])
        try Self.compare(Dictionary(uniqueKeysWithValues: planned.map { ($0.key, $0) }), fresh, database: database, copy: copy,
                         "fresh")
        #expect(copy.createdFiles.isEmpty)
    }

    static func compare(_ entries: [String: DevinHistoryEntry], _ dates: [String: [String: Any]], database: String, copy: Copy,
                        _ name: String) throws {
        #expect(Set(entries.keys.map(copy.relative)) == Set(dates.keys.map { database + "#" + $0 }), "\(name) dates")
        for (date, want) in dates {
            let entry = try #require(entries[copy.path(database) + "#" + date], "\(name) \(date)")
            #expect(entry.size == Int64(want.int("steps") + want.int("aux") + want.int("usage")), "\(name) \(date) rows")
            compare(ordered(entry.records), try #require(want["responses"] as? [[String: Any]]), copy: copy, "\(name) \(date)")
        }
    }
}
