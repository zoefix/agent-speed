import Foundation
import Testing
@testable import AgentSpeedCore

/// The shared Qianwen Go fixture (`spec/fixtures/qianwen-expected.json`, METRICS 4.23): the thread logs read whole in
/// the listed order with one dedupe set, discovery under a data root and under one account's `projects` folder, the
/// automatic root, and the text weights of the reasoning estimate. Kept apart from `parser-expected.json` because Linux
/// has no such source.
@Suite("Qianwen Go fixtures")
struct QianwenGoFixtureTests {
    static var expected: [String: Any] {
        get throws { try Fixtures.json("qianwen-expected.json") }
    }

    static func path(_ relative: String) -> String { Fixtures.root.appendingPathComponent(relative).path }

    /// Every file of `order`, line by line through `TranscriptParser` with its tool events, one shared dedupe set.
    static func run() throws -> [String: ParserFixtureTests.FileResult] {
        let order = try #require(try expected["order"] as? [String])
        var deduper = Deduper()
        var results: [String: ParserFixtureTests.FileResult] = [:]
        for (index, relative) in order.enumerated() {
            var parser = TranscriptParser(family: .qianwenGo, agentId: path(relative), fileID: FileID(index))
            var keys: [String] = []
            var latest: [String: ResponseRecord] = [:]
            var completions: [Bool] = []
            var reader = TranscriptReader(path: path(relative))
            let read = reader.read(onMalformed: { parser.noteMalformedLine() }) { line in
                parser.consume(rawLine: line, deduper: &deduper) { upsert in
                    completions.append(upsert.isCompletion == (latest[upsert.record.key] == nil))
                    if latest[upsert.record.key] == nil { keys.append(upsert.record.key) }
                    latest[upsert.record.key] = upsert.record
                }
            }
            #expect(!read.failed, "\(relative) readable")
            #expect(completions.allSatisfy { $0 }, "\(relative): the first emission of a key is its only completion")
            results[relative] = ParserFixtureTests.FileResult(state: parser.state, responses: keys.compactMap { latest[$0] })
        }
        return results
    }

    @Test func everyFileMatchesTheReference() throws {
        let files = try #require(try Self.expected["files"] as? [String: [String: Any]])
        let results = try Self.run()
        #expect(files.count == 3 && results.count == files.count)
        for (relative, spec) in files {
            let result = try #require(results[relative], "missing \(relative)")
            let state = result.state
            #expect(state.source.rawValue == spec.string("source"), "\(relative) source")
            #expect(state.project == spec.string("project"), "\(relative) project")
            #expect(state.model == spec.string("model"), "\(relative) model")
            #expect(state.isSubagent == (spec["isSubagent"] as? Bool), "\(relative) isSubagent")
            #expect(state.phase.rawValue == spec.string("phase"), "\(relative) phase")
            #expect(state.inFlightStartMs == spec.int64("inFlightStartMs"), "\(relative) inFlightStartMs")
            #expect(state.lastLineMs == spec.int64("lastLineMs"), "\(relative) lastLineMs")
            #expect(state.malformedLines == spec.int("malformedLines"), "\(relative) malformedLines")

            let wanted = try #require(spec["responses"] as? [[String: Any]])
            #expect(result.responses.map(\.key) == wanted.compactMap { $0.string("key") }, "\(relative) keys")
            for (actual, want) in zip(result.responses, wanted) {
                let label = "\(relative) \(actual.key)"
                #expect(actual.startMs == want.int64("startMs"), "\(label) startMs")
                #expect(actual.endMs == want.int64("endMs"), "\(label) endMs")
                #expect(actual.firstMs == want.int64("firstMs"), "\(label) firstMs")
                #expect(actual.usage.input == want.int("input"), "\(label) input")
                #expect(actual.usage.cachedInput == want.int("cachedInput"), "\(label) cachedInput")
                #expect(actual.usage.cacheWriteInput == want.int("cacheWriteInput"), "\(label) cacheWriteInput")
                #expect(actual.usage.output == want.int("output"), "\(label) output")
                #expect(actual.usage.reasoning == want.int("reasoning"), "\(label) reasoning")
                #expect(actual.model == want.string("model"), "\(label) model")
                #expect(actual.isFinal == (want["final"] as? Bool), "\(label) final")
                #expect(actual.estimatedReasoning == (want["estimatedReasoning"] as? Bool), "\(label) estimatedReasoning")
                #expect(actual.source == .qianwenGo && actual.agentId == Self.path(relative), "\(label) agent")
                expectPricingFields(actual, want, label)
            }
            expectModeFields(fixtureCurrent(state, agentId: Self.path(relative)), result.responses, spec, relative)
            let actions = state.actions.actions.map(ParserFixtureTests.json)
            #expect(NSArray(array: actions).isEqual(to: try #require(spec["actions"] as? [[String: Any]])),
                    "\(relative) actions: \(actions)")
        }
    }

    @Test func noSessionHasAParent() throws {
        let files = try #require(try Self.expected["files"] as? [String: [String: Any]])
        let results = try Self.run()
        let parents = AgentParents.resolve(results.map { relative, result in
            AgentParents.Member(id: Self.path(relative), family: .qianwenGo, thread: result.state.thread)
        })
        for (relative, spec) in files {
            #expect(spec.keys.contains("parentFile") && spec["parentFile"] is NSNull, "\(relative) parentFile")
            #expect(parents[Self.path(relative)] == nil, "\(relative)")
        }
    }

    @Test func discoveryAndTheWatcherFindTheSameThreadLogs() throws {
        let discover = try #require(try Self.expected["discover"] as? [String: [String]])
        let strays = try #require(try Self.expected["notTranscripts"] as? [String])
        let prefix = Fixtures.root.path + "/"
        #expect(discover.count == 2)
        for (location, wanted) in discover {
            let root = Self.path(location)
            let names = TranscriptFamily.qianwenGo.names(ofRoot: root)
            var index = DirectoryIndex(root: root, names: names)
            #expect(index.scan().map { String($0.dropFirst(prefix.count)) }.sorted() == wanted, "\(location)")

            func accepts(_ relative: String) -> Bool {
                let path = Self.path(relative)
                guard path.hasPrefix(root + "/") else { return false }
                return names.accepts(relativeComponents: path.dropFirst(root.count + 1).split(separator: "/"))
            }
            for path in wanted { #expect(accepts(path), "\(location): \(path)") }
            for stray in strays { #expect(!accepts(stray), "\(location): \(stray)") }
        }
    }

    @Test func aProjectsFolderIsReadAsOneAccount() throws {
        let locations = try #require(try Self.expected["projectsFolder"] as? [String: Bool])
        #expect(locations.count == 3)
        for (location, isProjects) in locations {
            let root = Fixtures.root.path + "/" + location
            #expect(QianwenGoPaths.isProjectsFolder(root) == isProjects, "\(location)")
            #expect(TranscriptFamily.qianwenGo.names(ofRoot: root) == (isProjects ? .qianwenGoProjects : .qianwenGoSession))
        }
        #expect(QianwenGoPaths.isProjectsFolder("/data/u/PROJECTS") && !QianwenGoPaths.isProjectsFolder("/data/u/projects-old"))
    }

    @Test func theAutomaticRootIsInApplicationSupport() throws {
        let cases = try #require(try Self.expected["automatic"] as? [[String: Any]])
        let mac = try #require(cases.first { $0.string("platform") == "macos" })
        let home = URL(fileURLWithPath: try #require(mac.string("home")), isDirectory: true)
        #expect(QianwenGoPaths.automaticRoot(home: home).path == mac.string("root"))
        #expect(LiveMonitor.defaultQianwenGoRoot.path
            == FileManager.default.homeDirectoryForCurrentUser.path + "/Library/Application Support/Qianwen/qwen-agent")
    }

    @Test func textWeightsFollowTheDesktopApp() throws {
        let weights = try #require(try Self.expected["weights"] as? [String: Int])
        #expect(weights.count >= 10)
        for (text, weight) in weights {
            #expect(QianwenGoWeight.of(text) == weight, "\(text.unicodeScalars.map { String($0.value, radix: 16) })")
        }
    }
}
