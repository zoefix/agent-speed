import Foundation
import Testing
@testable import AgentSpeedCore

/// Command Code (METRICS 4.22): the shared fixtures, roots and discovery, and the line rules the fixtures leave out.
@Suite("Command Code")
struct CommandCodeTests {
    static var fixtures: [String: Any] {
        get throws { try #require(try Fixtures.json("parser-expected.json")["commandCode"] as? [String: Any]) }
    }

    /// The fixture folder `commandcode` plays the config folder `~/.commandcode`.
    static var fixtureRoot: String {
        MonitorConfiguration.userRoot(Fixtures.root.appendingPathComponent("commandcode").path, family: .commandCode).path
    }

    // MARK: - Fixtures

    @Test func fixturesMatchTheReference() throws {
        let (expected, results) = try ParserFixtureTests.runFixtures()
        let files = try #require(expected["files"] as? [String: [String: Any]])
        let commandCode = files.filter { $0.key.hasPrefix("commandcode/") }
        #expect(commandCode.count == 6)
        for (relative, spec) in commandCode {
            let summary = OmpTests.summary(try #require(results[relative]))
            for (field, wanted) in spec where !["parentFile", "effort", "speed", "responseModes"].contains(field) {
                let actual = summary[field] ?? NSNull()
                #expect((actual as AnyObject).isEqual(wanted), "\(relative) \(field): \(actual)")
            }
        }
    }

    @Test func tracesMatchPhaseAfterEveryCheckpoint() throws {
        let traces = try #require(try Self.fixtures["traces"] as? [[String: Any]])
        #expect(traces.count >= 18)
        for trace in traces {
            let file = try #require(trace.string("file"))
            let afterLine = trace.int("afterLine")
            var deduper = try OmpTests.deduper(before: file)
            var parser = ParserFixtureTests.parser(for: file, fileID: 999)
            try GeminiTests.feed(file, into: &parser, deduper: &deduper, lines: afterLine)
            #expect(parser.state.phase.rawValue == trace.string("phase"), "\(file) line \(afterLine) phase")
            #expect(parser.state.inFlightStartMs == trace.int64("inFlightStartMs"), "\(file) line \(afterLine) inFlightStartMs")
        }
    }

    @Test func tailReadsTakeTheHeaderFirst() throws {
        #expect(TranscriptFamily.commandCode.headerLines == 1)
        try OmpTests.expectTailReads(try #require(try Self.fixtures["tailReads"] as? [[String: Any]]))
    }

    @Test func discoveryFindsOnlySessionFiles() throws {
        let wanted = try #require(try Self.fixtures["discover"] as? [String])
        let prefix = Fixtures.root.path + "/"
        var index = DirectoryIndex(root: Self.fixtureRoot, names: TranscriptFamily.commandCode.names)
        #expect(index.scan().map { String($0.dropFirst(prefix.count)) }.sorted() == wanted)

        // A changed path names a transcript by the same rules.
        func accepts(_ relative: String) -> Bool {
            TranscriptNames.commandCodeSession.accepts(relativeComponents: relative.split(separator: "/"))
        }
        #expect(accepts("users-dev-nova/6f1c2a9e.jsonl"))
        for path in ["stray.jsonl", ".trash/6f1c2a9e.jsonl", "users-dev-nova/6f1c2a9e/nested.jsonl", "users-dev-nova/.jsonl",
                     "users-dev-nova/6f1c2a9e.checkpoints.jsonl", "users-dev-nova/6f1c2a9e.prompts.jsonl",
                     "users-dev-nova/6f1c2a9e.jsonl.4242.tmp", "users-dev-nova/6f1c2a9e.meta.json"] {
            #expect(!accepts(path), "\(path)")
        }
    }

    // MARK: - Roots

    @Test func theRootIsInTheHomeThatHOMENames() {
        let home = URL(fileURLWithPath: "/home/dev", isDirectory: true)
        func root(_ environment: [String: String]) -> String {
            TranscriptLocations.commandCodeRoot(environment: environment, home: home).path
        }
        #expect(root([:]) == "/home/dev/.commandcode/projects")
        #expect(root(["HOME": "/srv/h"]) == "/srv/h/.commandcode/projects")
        #expect(root(["HOME": ""]) == "/home/dev/.commandcode/projects")
        #expect(root(["HOME": " \t\u{3000}"]) == "/home/dev/.commandcode/projects")
    }

    @Test func aUserLocationIsAConfigFolderOrItsProjectsFolder() {
        #expect(MonitorConfiguration().resolvedRoots(for: .commandCode) == [TranscriptLocations.defaultCommandCodeRoot.path])
        for chosen in ["/data/cc/.commandcode/", "/data/cc/.commandcode/projects"] {
            let configuration = MonitorConfiguration(commandCodeRoot: URL(fileURLWithPath: chosen, isDirectory: true))
            #expect(configuration.resolvedRoots(for: .commandCode) == ["/data/cc/.commandcode/projects"], "\(chosen)")
        }
        #expect(TranscriptFamily(.commandCode) == .commandCode && SourceKind.commandCode.transcriptFolder == .commandCode)
    }

    // MARK: - Lines

    static let path = "/Users/dev/.commandcode/projects/users-dev-nova/s1.jsonl"
    static let t0: Int64 = 1_792_497_600_000

    static func header(version: String = "3", at ms: Int64 = t0) -> String {
        #"{"type":"session","version":\#(version),"id":"s1","timestamp":"\#(OmpSessionTests.iso(ms))","cwd":"/Users/dev/nova"}"#
    }

    static func entry(_ type: String, _ id: String, at ms: Int64, _ members: String = "") -> String {
        #"{"type":"\#(type)","id":"\#(id)","parentId":null,"timestamp":"\#(OmpSessionTests.iso(ms))"\#(members)}"#
    }

    static func prompt(_ id: String, at ms: Int64, createdAt: Int64) -> String {
        entry("message", id, at: ms, #","message":{"role":"user","content":[{"type":"text","text":"q"}],"meta":{"createdAt":\#(createdAt)}}"#)
    }

    static func assistant(_ id: String, at ms: Int64, createdAt: String = "null", content: String = "[]",
                          usage: String = #"{"inputTokens":10,"outputTokens":20,"cacheReadTokens":0,"cacheWriteTokens":0}"#,
                          extra: String = "") -> String {
        entry("message", id, at: ms,
              #","message":{"role":"assistant","content":\#(content),"meta":{"createdAt":\#(createdAt)}},"usage":\#(usage),"model":"gpt-5.5"\#(extra)"#)
    }

    /// Every line through `TranscriptParser`, tool events included.
    static func feed(_ lines: [String], path: String = path, deduper: inout Deduper, fileID: FileID = 1)
        -> (state: AgentState, upserts: [ResponseUpsert]) {
        var parser = TranscriptParser(family: .commandCode, agentId: path, fileID: fileID)
        var upserts: [ResponseUpsert] = []
        for line in lines {
            Data(line.utf8).withUnsafeBytes { parser.consume(rawLine: $0, deduper: &deduper) { upserts.append($0) } }
        }
        return (parser.state, upserts)
    }

    @Test func onlyAVersionThreeHeaderIsRead() {
        for version in ["3", "3.0", "3e0"] {
            var deduper = Deduper()
            let (state, upserts) = Self.feed([Self.header(version: version), Self.assistant("a1", at: Self.t0 + 1000)],
                                             deduper: &deduper)
            #expect(upserts.count == 1 && state.project == "nova" && state.cwdPath == "/Users/dev/nova"
                && state.lastLineMs == Self.t0 + 1000, "\(version)")
        }
        for version in ["4", "2", "3.5", #""3""#, "true", "null"] {
            var deduper = Deduper()
            let (state, upserts) = Self.feed([Self.header(version: version), Self.assistant("a1", at: Self.t0 + 1000)],
                                             deduper: &deduper)
            #expect(upserts.isEmpty && state.project == nil && state.cwdPath == nil && state.lastLineMs == nil, "\(version)")
        }
        var deduper = Deduper()
        let (state, upserts) = Self.feed([
            Self.assistant("a0", at: Self.t0 - 500), Self.header(), Self.header(version: "4", at: Self.t0 + 500),
            Self.assistant("a1", at: Self.t0 + 1000),
        ], deduper: &deduper)
        #expect(upserts.map(\.record.key) == ["commandcode:a1:\(Self.t0 + 1000)"], "lines before the header and later headers")
        #expect(state.lastLineMs == Self.t0 + 1000)
    }

    @Test func inputIsAtLeastItsCacheParts() {
        var deduper = Deduper()
        let (_, upserts) = Self.feed([
            Self.header(),
            Self.assistant("a1", at: Self.t0 + 1000, usage: #"{"inputTokens":100,"outputTokens":7,"cacheReadTokens":300,"cacheWriteTokens":50,"cacheWriteTokens1h":80}"#),
            Self.assistant("a2", at: Self.t0 + 2000, usage: #"{"inputTokens":1000,"outputTokens":"9","cacheReadTokens":300,"cacheWriteTokens":-5,"costUsd":4}"#),
            Self.assistant("a3", at: Self.t0 + 3000, usage: #"{"inputTokens":0,"outputTokens":0,"cacheReadTokens":0,"cacheWriteTokens":0,"cacheWriteTokens1h":9}"#),
            Self.assistant("a4", at: Self.t0 + 4000, usage: "[]"),
        ], deduper: &deduper)
        #expect(upserts.map(\.record.usage) == [
            TokenUsage(input: 350, cachedInput: 300, cacheWriteInput: 50, cacheWrite1hInput: 50, output: 7),
            TokenUsage(input: 1000, cachedInput: 300),
        ])
        #expect(upserts.allSatisfy { $0.isCompletion && $0.record.provider == nil && $0.record.firstMs == nil })
    }

    @Test func aResponseEndsAtItsCreatedAtElseAtItsEntry() {
        var deduper = Deduper()
        let (_, upserts) = Self.feed([
            Self.header(),
            Self.prompt("u1", at: Self.t0 + 900, createdAt: Self.t0 + 100),
            Self.assistant("a1", at: Self.t0 + 900, createdAt: "\(Self.t0 + 800).9"),
            Self.assistant("a2", at: Self.t0 + 2000, createdAt: "0"),
            Self.assistant("a3", at: Self.t0 + 3000, createdAt: "1e999"),
            Self.assistant("a4", at: Self.t0 + 4000, createdAt: #""\#(Self.t0 + 3500)""#),
        ], deduper: &deduper)
        let rows = upserts.map { [$0.record.startMs.map(String.init) ?? "nil", String($0.record.endMs)] }
        #expect(rows == [["\(Self.t0 + 100)", "\(Self.t0 + 800)"], ["nil", "\(Self.t0 + 2000)"], ["nil", "\(Self.t0 + 3000)"],
                         ["nil", "\(Self.t0 + 4000)"]], "each start is taken once")
    }

    @Test func toolCallsEndWithTheirResponseAndNeverFail() {
        var deduper = Deduper()
        let calls = #"[{"type":"tool_use","id":"c1","name":"shell_command","input":{"command":"make"}},{"type":"tool_use","id":"c2","name":"read_file","input":"a.txt"}]"#
        let results = #"[{"type":"tool_result","tool_use_id":"c1","is_error":true,"content":"Error: exit 2"},{"type":"tool_result","tool_use_id":"c2","content":"x"}]"#
        let (state, _) = Self.feed([
            Self.header(),
            Self.prompt("u1", at: Self.t0 + 9000, createdAt: Self.t0 + 100),
            Self.assistant("a1", at: Self.t0 + 9000, createdAt: "\(Self.t0 + 2000)", content: calls),
            Self.entry("message", "r1", at: Self.t0 + 9000, #","message":{"role":"user","content":\#(results)}"#),
        ], deduper: &deduper)
        let actions = state.actions.actions
        #expect(actions.map(\.tool) == ["shell_command", "read_file"])
        #expect(actions.allSatisfy { $0.callMs == Self.t0 + 2000 && $0.resultMs == Self.t0 + 9000 && $0.failed == nil
            && $0.model == "gpt-5.5" })
        #expect(state.phase == .generating && state.inFlightStartMs == Self.t0 + 9000)
    }

    @Test func theModelIsTheLatestResponsesThatNamesOne() {
        var deduper = Deduper()
        let unnamed = Self.entry("message", "a2", at: Self.t0 + 300,
                                 #","message":{"role":"assistant","content":[],"meta":{"createdAt":null}},"usage":{"inputTokens":10,"outputTokens":20}"#)
        let (state, upserts) = Self.feed([Self.header(), Self.assistant("a1", at: Self.t0 + 200), unnamed], deduper: &deduper)
        #expect(upserts.count == 2)
        #expect(upserts.last?.record.model == nil)
        #expect(state.model == "gpt-5.5")
    }

    @Test func theEffortContextFollowsSelectionsModelsAndCalls() {
        var deduper = Deduper()
        let effort = { (id: String, ms: Int64, value: String) in
            Self.entry("effort_change", id, at: ms, #","effort":\#(value)"#)
        }
        var parser = TranscriptParser(family: .commandCode, agentId: Self.path, fileID: 1)
        var current: [String?] = []
        var modes: [String: String?] = [:]
        for line in [
            Self.header(),
            effort("e1", Self.t0 + 100, #""high""#),
            Self.assistant("a1", at: Self.t0 + 200, usage: #"{"inputTokens":0,"outputTokens":0}"#, extra: #","effort":"max""#),
            Self.assistant("a2", at: Self.t0 + 300, extra: #","effort":"low""#),
            effort("e2", Self.t0 + 400, #""auto""#),
            effort("e3", Self.t0 + 500, #""xhigh""#),
            Self.entry("model_change", "m1", at: Self.t0 + 600, #","model":"claude-sonnet-4-6""#),
            effort("e4", Self.t0 + 700, #""medium""#),
            Self.assistant("a3", at: Self.t0 + 800),
            effort("e5", Self.t0 + 900, "7"),
        ] {
            Data(line.utf8).withUnsafeBytes {
                parser.consume(rawLine: $0, deduper: &deduper) {
                    modes.updateValue($0.record.modes.effortAndSpeed.effort?.mode, forKey: $0.record.key)
                }
            }
            current.append(parser.state.modes.effortAndSpeed.effort.map { $0.mode + " " + $0.evidence })
        }
        #expect(current == [nil, "high selected", "high selected", "low recorded", nil, "xhigh selected", nil, "medium selected",
                            nil, nil])
        #expect(modes == ["commandcode:a2:\(Self.t0 + 300)": "low", "commandcode:a3:\(Self.t0 + 800)": nil],
                "a selection never reaches a response")
    }

    // MARK: - Source

    /// Reasoning stays inside the output (METRICS 4.22): the output adds its weight to *Live thinking* but nothing to
    /// the reasoning share, and the R component is not recorded (6.9).
    @Test func outputAddsNoReasoningShare() throws {
        var sums = IntelligenceSums()
        sums.add(output: 100, reasoning: 40, from: .commandCode)
        sums.add(output: 50, reasoning: 10, from: .claudeCode)
        #expect(sums.output == 150 && sums.thinking == 10 && sums.thinkingBase == 50)
        #expect(!SourceKind.commandCode.recordsReasoningApart && PerfFormula.notRecorded(.R, source: .commandCode))
        let record = ResponseRecord(key: "k", source: .commandCode, agentId: Self.path, model: "gpt-5.5", startMs: 0,
                                    endMs: 1000, usage: TokenUsage(input: 10, output: 20, reasoning: 5))
        var perf = PerfRecord()
        perf.addResponse(try #require(TimedResponse(record)), source: .commandCode)
        #expect(perf.n == 1 && perf.reasonN == 0 && perf.reasonOutput == 0)
    }

    @Test func sourceOrderAndProcessRow() {
        #expect(SourceKind.allCases.suffix(6) == [.commandCode, .qianwenGo, .minimaxCode, .almaSideChat, .alma, .almaTool]
            && TranscriptFolder.allCases.suffix(4) == [.commandCode, .qianwenGo, .minimaxCode, .alma])
        #expect(SourceSet(.commandCode).rawValue == 1 << 22)
        #expect(TranscriptFamily.commandCode.sources == [.commandCode] && TranscriptFamily.commandCode.folder == .commandCode)
        #expect(PerfFormula.hasActions(.commandCode) && PerfFormula.notRecorded(.L, source: .commandCode))
        let mac = AgentProcessRules(platform: TrafficPlatform(kind: .macos, home: "/Users/dev"))
        func source(_ executable: String, _ arguments: [String] = []) -> SourceKind? {
            mac.source(executable: executable, arguments: { arguments }, ancestorExecutables: [])
        }
        #expect(source("/opt/homebrew/bin/node", ["node", "/opt/homebrew/lib/node_modules/command-code/dist/index.mjs"]) == .commandCode)
        #expect(source("/Users/dev/.bun/bin/bun",
                       ["bun", "/Users/dev/.bun/install/global/node_modules/command-code/dist/index.mjs", "acp"]) == .commandCode)
        #expect(source("/opt/homebrew/bin/node", ["node", "/Users/dev/src/command-code/dist/index.mjs"]) == nil)
        #expect(source("/usr/local/bin/python3", ["python3", "/x/node_modules/command-code/dist/index.mjs"]) == nil)
        #expect(source("/usr/local/bin/cmd") == nil)
    }
}
