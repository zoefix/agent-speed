import Foundation
import Testing
@testable import AgentSpeedCore

/// Qianwen Go (METRICS 4.23): the line rules the shared fixture leaves out, the estimated reasoning on the card and in
/// the live window, history, discovery, live appends and the agent host's traffic row. Synthetic data only.
@Suite("Qianwen Go")
struct QianwenGoTests {
    static let t: Int64 = 1_795_000_000_000
    static let log = "profile/projects/atlas/sessions/thread/thread-events.jsonl"
    /// The data root of the temporary folders.
    static let root = "qwen-agent"

    static func event(_ ms: Int64, _ type: String, _ payload: String, base: Int64 = t, turn: String = "prompt") -> String {
        #"{"schemaVersion":2,"timestamp":"\#(OmpSessionTests.iso(base + ms))","type":"\#(type)","turnId":"\#(turn)","payload":\#(payload)}"#
    }

    static func item(_ ms: Int64, _ item: String, base: Int64 = t) -> String {
        event(ms, "canonical_item", #"{"item":\#(item)}"#, base: base)
    }

    static func usage(_ ms: Int64, _ id: String, source: String = "provider", tools: Bool = false, base: Int64 = t) -> String {
        let time = OmpSessionTests.iso(base + ms)
        return item(ms + 10, #"{"kind":"usage","usageSource":"\#(source)","id":"t0-usage","llmId":"\#(id)","model":"qwen4-max","first_content_ms":120,"createdAt":"\#(time)","finishedAt":"\#(time)","stopReason":"\#(tools ? "tool_use" : "end_turn")","usage":{"input_tokens":100,"cache_read_input_tokens":500,"cache_creation_input_tokens":20,"output_tokens":180}}"#, base: base)
    }

    static func start(base: Int64 = t) -> String { event(0, "turn_started", #"{"model":"qwen4-max"}"#, base: base) }
    static let meta = event(0, "session_meta", #"{"session":{"cwd":"/Users/dev/atlas","effort":"xhigh"}}"#)

    /// Lines through `TranscriptParser` with their tool events, keeping every emission.
    struct Feeder {
        var parser: TranscriptParser
        var upserts: [ResponseUpsert] = []
        var deduper: Deduper

        init(path: String = QianwenGoTests.log, fileID: FileID = 1, deduper: Deduper = Deduper()) {
            parser = TranscriptParser(family: .qianwenGo, agentId: path, fileID: fileID)
            self.deduper = deduper
        }

        var state: AgentState { parser.state }

        /// The latest emission of each key, in first-emission order.
        var latest: [ResponseRecord] {
            var order: [String] = []
            var records: [String: ResponseRecord] = [:]
            for upsert in upserts {
                if records[upsert.record.key] == nil { order.append(upsert.record.key) }
                records[upsert.record.key] = upsert.record
            }
            return order.compactMap { records[$0] }
        }

        mutating func feed(_ lines: String...) {
            for line in lines {
                Data(line.utf8).withUnsafeBytes { bytes in
                    parser.consume(rawLine: bytes, deduper: &deduper) { upserts.append($0) }
                }
            }
        }
    }

    // MARK: - Lines

    @Test func waitsForAllToolsAndUsesProviderBoundariesAndSessionEffort() throws {
        var feeder = Feeder()
        feeder.feed(Self.meta, Self.start())
        #expect(feeder.state.phase == .generating && feeder.state.inFlightStartMs == Self.t && feeder.state.project == "atlas")
        feeder.feed(
            Self.item(3000, #"{"kind":"tool-call","callId":"a","toolName":"Read","revision":0,"input":{"x":1}}"#),
            Self.item(3000, #"{"kind":"tool-call","callId":"b","toolName":"List"}"#),
            Self.usage(3000, "one", tools: true),
            Self.item(3400, #"{"kind":"tool-call","callId":"a","toolName":"Read","revision":1}"#),
            Self.item(4000, #"{"kind":"tool-output","callId":"a","isError":false}"#)
        )
        #expect(feeder.state.phase == .tools)
        let response = try #require(feeder.latest.first)
        #expect(feeder.latest.count == 1)
        #expect(response.startMs == Self.t && response.firstMs == Self.t + 120 && response.endMs == Self.t + 3000)
        #expect(response.usage == TokenUsage(input: 620, cachedInput: 500, cacheWriteInput: 20, output: 180))
        #expect(response.modes.effortAndSpeed.effort?.mode == "xhigh" && response.model == "qwen4-max")
        feeder.feed(
            Self.item(9000, #"{"kind":"tool-output","callId":"b","isError":true}"#),
            Self.usage(9100, "snapshot", source: "compact-snapshot"),
            Self.event(9300, "history_replacement", #"{"replacementItems":[{"kind":"usage","usageSource":"provider","llmId":"old","usage":{"output_tokens":5}}]}"#)
        )
        #expect(feeder.state.phase == .generating && feeder.state.inFlightStartMs == Self.t + 9000)
        feeder.feed(Self.usage(12000, "two"), Self.usage(12000, "two"), Self.event(13000, "turn_completed", #"{"status":"completed"}"#))
        #expect(feeder.upserts.count == 2)
        #expect(feeder.latest[1].startMs == Self.t + 9000 && feeder.latest[1].endMs == Self.t + 12000)
        #expect(feeder.state.phase == .idle)
        let actions = feeder.state.actions.actions
        #expect(actions.map(\.tool) == ["Read", "List"] && actions.map(\.failed) == [false, true])
        #expect(actions[1].resultMs == Self.t + 9000 && actions.allSatisfy { $0.model == "qwen4-max" })
        #expect(PerfFormula.latencySources.contains(.qianwenGo) && PerfFormula.hasActions(.qianwenGo))
        #expect(SourceKind.qianwenGo.recordsReasoningApart && !PerfFormula.notRecorded(.R, source: .qianwenGo))
    }

    @Test(arguments: [(0, 0), (34, 34), (201, 180)])
    func providerBreakdownsOverrideTheTextShareEvenAtZero(count: Int, expected: Int) throws {
        var feeder = Feeder()
        feeder.feed(
            Self.start(),
            Self.item(3000, #"{"kind":"reasoning","llmId":"a","text":"thought"}"#),
            Self.item(3000, #"{"kind":"usage","usageSource":"provider","llmId":"a","usage":{"output_tokens":180,"output_tokens_details":{"reasoning_tokens":\#(count)}}}"#)
        )
        let response = try #require(feeder.latest.first)
        #expect(response.usage.reasoning == expected && response.usage.output == 180 && !response.estimatedReasoning)
    }

    @Test func outputSharesBelongToOneCallAndSkipDuplicatesToolRevisionsAndUserText() throws {
        var feeder = Feeder()
        let thought = Self.item(3000, #"{"kind":"reasoning","id":"t0","llmId":"a","text":"思"}"#)
        feeder.feed(
            Self.start(), thought, thought,
            Self.item(3000, #"{"kind":"reasoning","id":"t0","llmId":"b","text":"other"}"#),
            Self.item(3000, #"{"kind":"message","role":"user","llmId":"a","text":"ignored"}"#),
            Self.item(3000, #"{"kind":"tool-call","callId":"call","llmId":"a","toolName":"Read","input":{}}"#),
            Self.item(3000, #"{"kind":"tool-call","callId":"call","llmId":"a","revision":1,"toolName":"Read","input":{}}"#),
            Self.usage(3000, "a", tools: true), Self.usage(3000, "a", tools: true)
        )
        // One Han character weighs as much as `Read` and `{}`; repeats, user text and approval updates add nothing.
        let response = try #require(feeder.latest.first)
        #expect(feeder.upserts.count == 1)
        #expect(response.usage == TokenUsage(input: 620, cachedInput: 500, cacheWriteInput: 20, output: 180, reasoning: 90))
        #expect(response.estimatedReasoning)
        feeder.feed(Self.event(3100, "turn_completed", #"{"status":"aborted_streaming"}"#), Self.start(), Self.usage(5000, "b"))
        #expect(feeder.latest[1].usage.reasoning == 0 && !feeder.latest[1].estimatedReasoning)
    }

    @Test func requestIdFallbackAndResetDoNotCarryThinkingIntoTheNextCall() throws {
        let usage = Self.item(3000, #"{"kind":"usage","usageSource":"provider","reqId":"r","usage":{"output_tokens":60}}"#)
        let thought = Self.item(3000, #"{"kind":"reasoning","reqId":"r","text":"a\nb"}"#)
        let answer = Self.item(3000, #"{"kind":"message","reqId":"r","role":"assistant","text":"xyz"}"#)
        var feeder = Feeder()
        feeder.feed(Self.start(), thought, answer, usage)
        #expect(feeder.latest.map(\.usage.reasoning) == [30] && feeder.latest.first?.key == "qianwenGo:r")
        // A file reset starts a new parser: nothing pending survives it.
        var reset = Feeder(deduper: feeder.deduper)
        reset.feed(Self.start(), thought)
        var again = Feeder(deduper: reset.deduper)
        again.feed(Self.start(), usage)
        let update = try #require(again.upserts.first)
        #expect(again.upserts.count == 1 && !update.isCompletion && update.record.usage.reasoning == 0)
    }

    @Test func aPartialReadDoesNotInventSpeedAndCopiesAndSnapshotsDoNotAddRequests() throws {
        var first = Feeder()
        first.feed(" ", "{", "[]",
                   Self.usage(100, "old").replacingOccurrences(of: #""schemaVersion":2"#, with: #""schemaVersion":3"#),
                   Self.usage(900, "orphan"), Self.usage(1000, "snapshot", source: "compact-snapshot"))
        #expect(first.state.malformedLines == 2)
        let orphan = try #require(first.latest.first)
        #expect(first.latest.count == 1 && orphan.startMs == nil && orphan.firstMs == nil && orphan.isFinal)
        var copy = Feeder(path: "/copy/thread-events.jsonl", fileID: 2, deduper: first.deduper)
        copy.feed(Self.start(), Self.usage(900, "orphan"))
        #expect(copy.upserts.isEmpty, "the first file owns the key")
        var reread = Feeder(deduper: copy.deduper)
        reread.feed(Self.start(), Self.event(200, "turn_completed", #"{"status":"aborted_streaming"}"#))
        #expect(reread.state.phase == .idle && reread.state.inFlightStartMs == nil)
        reread.feed(Self.usage(2000, "new"))
        #expect(reread.latest.first?.startMs == nil, "no open prompt: no start")
    }

    @Test func linesOutsideTheSchemaAreSkippedWithoutCountingAsMalformed() {
        var feeder = Feeder()
        let skipped = [
            #"{"schemaVersion":2.0,"timestamp":"2026-11-30T02:00:00Z","type":"turn_started","payload":{}}"#,
            #"{"schemaVersion":2,"timestamp":"not a time","type":"turn_started","payload":{}}"#,
            #"{"schemaVersion":2,"timestamp":"2026-11-30T02:00:00Z","type":"turn_started","payload":[]}"#,
            #"{"schemaVersion":2,"timestamp":"2026-11-30T02:00:00Z","type":"session_meta","payload":{"session":"x"}}"#,
            #"{"schemaVersion":2,"timestamp":"2026-11-30T02:00:00Z","type":"agent_progress","payload":{}}"#,
            #"{"schemaVersion":2,"timestamp":"2026-11-30T02:00:00Z","type":"canonical_item","payload":{"item":{"kind":"tool-call","toolName":"x"}}}"#,
        ]
        for line in skipped { feeder.feed(line) }
        #expect(feeder.state.lastLineMs == nil && feeder.state.malformedLines == 0 && feeder.state.phase == .idle)
        // A part without a call id is still an event.
        feeder.feed(Self.item(500, #"{"kind":"reasoning","text":"x"}"#))
        #expect(feeder.state.lastLineMs == Self.t + 500)
    }

    // MARK: - Weights

    @Test func toolInputsWeighAsTheLineStoresThem() throws {
        func reasoning(input: String) throws -> Int {
            var feeder = Feeder()
            feeder.feed(
                Self.start(),
                Self.item(1000, #"{"kind":"reasoning","llmId":"a","text":"xxxxxxxxxx"}"#),
                Self.item(1000, #"{"kind":"tool-call","callId":"c","llmId":"a","toolName":"","input":\#(input)}"#),
                Self.item(2000, #"{"kind":"usage","usageSource":"provider","llmId":"a","usage":{"output_tokens":100}}"#)
            )
            return try #require(feeder.latest.first).usage.reasoning
        }
        #expect(try reasoning(input: "null") == 71, "10 ÷ (10 + 4)")
        #expect(try reasoning(input: #""ab""#) == 71, "a string with its quotes")
        #expect(try reasoning(input: #"{ "a" : 1 }"#) == 48, "spaces as written: 10 ÷ 21")
        #expect(try reasoning(input: #""\u4e00""#) == 56, "an escape weighs as written: 10 ÷ 18")
        #expect(QianwenGoWeight.of("一\u{1F600}a") == 9)
    }

    @Test func theEstimateRoundsHalfUpExactly() {
        var parts = QianwenGoParts()
        parts.add(QianwenGoPart(kind: .reasoning, callId: "a", itemId: "r", weight: 1))
        parts.add(QianwenGoPart(kind: .message, callId: "a", itemId: "m", weight: 1))
        #expect(parts.estimate(output: 3) == 2 && parts.estimate(output: 1) == 1 && parts.estimate(output: 0) == 0)
        parts.add(QianwenGoPart(kind: .message, callId: "a", itemId: "m", weight: 1))
        parts.add(QianwenGoPart(kind: .toolCall, callId: "a", itemId: "m", weight: 1))
        #expect(parts.estimate(output: 300) == 100, "an id counts once per kind")
        var huge = QianwenGoParts()
        huge.add(QianwenGoPart(kind: .reasoning, callId: "a", itemId: nil, weight: 1 << 40))
        huge.add(QianwenGoPart(kind: .reasoning, callId: "a", itemId: nil, weight: 1 << 40))
        #expect(huge.estimate(output: 1_000_000_000_000) == 1_000_000_000_000, "parts without an id always count")
    }

    // MARK: - Card, live window and history

    /// Three prompts of one call each, 5 s apart from start to end: reasoning `ab` (2) beside an answer of 13, so
    /// 180 × 2 ÷ 15 = 24 reasoning tokens a call.
    static func reasoningCalls(base: Int64) -> String {
        (0..<3).flatMap { (n: Int64) -> [String] in
            let end = n * 6000 + 5000
            let id = "request-\(n)"
            return [
                event(n * 6000, "turn_started", #"{"model":"qwen4-max"}"#, base: base),
                item(end, #"{"kind":"reasoning","id":"r","llmId":"\#(id)","text":"ab"}"#, base: base),
                item(end, #"{"kind":"message","id":"m","llmId":"\#(id)","role":"assistant","text":"abcdefghijklm"}"#, base: base),
                usage(end, id, base: base),
            ]
        }.joined(separator: "\n") + "\n"
    }

    @Test func cardAndLiveWindowShowReasoningAsPartOfTheMeasuredOutput() throws {
        let directory = try TempDirectory()
        let now = Clock.milliseconds(Date()) / 1000 * 1000
        let base = now - 17_000
        try directory.write(Self.root + "/" + Self.log, Self.reasoningCalls(base: base))
        let configuration = MonitorConfiguration(enabledSources: [.qianwenGo], qianwenGoRoot: directory.file(Self.root))
        let session = TranscriptSession(configuration: configuration)
        let today = SessionTests.startOfToday()
        _ = session.seed(todayStartMs: today)
        let output = session.advance(nowMs: now, todayStartMs: today, emitsEvents: false).output
        let agent = try #require(output.agents.first)
        #expect(output.agents.count == 1 && agent.agent.source == .qianwenGo)
        let reasoning = try #require(agent.perf?.component(.R))
        #expect(reasoning.samples == 3 && reasoning.estimated && abs((reasoning.measure ?? 0) - 4.8) < 1e-9)
        #expect(agent.perf?.component(.T)?.estimated == false)
        #expect(abs(agent.intelligence.thinking - 4.8) < 1e-9 && agent.intelligence.estimatedThinking)
        #expect(abs(output.live.output - 36) < 1e-9)
        #expect(output.sourceIntelligence[.qianwenGo]?.estimatedThinking == true && output.intelligence.estimatedThinking)
        if base >= today {
            #expect(output.today.requests == 3 && output.today.output == 540 && output.today.reasoning == 72)
        }
        _ = directory
    }

    @Test func aCountedReasoningIsNeverMarked() {
        func record(_ key: String, estimated: Bool) -> ResponseRecord {
            ResponseRecord(key: key, source: .qianwenGo, agentId: "a", model: "m", startMs: 0, endMs: 1000,
                           usage: TokenUsage(output: 100, reasoning: 20), estimatedReasoning: estimated)
        }
        let counted = PerfEvaluation.evaluate(source: .qianwenGo, responses: (0..<3).map { record("k\($0)", estimated: false) },
                                              actions: [], nowMs: 2000)
        #expect(counted.component(.R)?.isPresent == true && counted.component(.R)?.estimated == false)
        let mixed = PerfEvaluation.evaluate(source: .qianwenGo,
                                            responses: [record("a", estimated: false), record("b", estimated: true),
                                                        record("c", estimated: false)],
                                            actions: [], nowMs: 2000)
        #expect(mixed.component(.R)?.estimated == true)

        var sums = IntelligenceSums()
        sums.add(output: 50, reasoning: 10, from: .claudeCode)
        #expect(!sums.estimatedThinking)
        sums.add(output: 50, reasoning: 0, from: .qianwenGo, estimated: true)
        #expect(!sums.estimatedThinking, "no reasoning, nothing estimated")
        sums.add(output: 50, reasoning: 5, from: .deepseek, estimated: true)
        #expect(!sums.estimatedThinking, "a source without a reasoning share adds no mark")
        var other = IntelligenceSums()
        other.add(output: 10, reasoning: 2, from: .qianwenGo, estimated: true)
        sums.add(other)
        #expect(sums.estimatedThinking && sums.scaled(by: 0.5).estimatedThinking)
    }

    @Test func theReasoningBreakdownSurvivesReopening() throws {
        let directory = try TempDirectory()
        try directory.write(Self.root + "/" + Self.log, Self.reasoningCalls(base: Self.t), modified: Date(timeIntervalSince1970: 1_795_000_100))
        let configuration = MonitorConfiguration(enabledSources: [.qianwenGo], qianwenGoRoot: directory.file(Self.root))
        let store = directory.file("store/history.sqlite").path
        do {
            let analyzer = try HistoryAnalyzer(database: HistoryDatabase(path: store))
            let report = try analyzer.run(configuration: configuration, options: HistoryAnalyzer.Options(timeZone: HistoryTests.utc))
            #expect(report.filesAnalyzed == 1)
        }
        let reopened = try HistoryAnalyzer(database: HistoryDatabase(path: store))
        let report = try reopened.run(configuration: configuration, options: HistoryAnalyzer.Options(timeZone: HistoryTests.utc))
        #expect(report.filesAnalyzed == 0)
        let day = try #require(reopened.days(sources: [.qianwenGo]).first)
        #expect(day.totals.reasoning == 72 && day.totals.requests == 3 && day.agents == 1)
        let record = try #require(try reopened.perfRecords().first)
        #expect(record.key.source == .qianwenGo)
        #expect(record.record.reasonN == 3 && record.record.reasonOutput == 72 && record.record.reasonDurationMsSum == 15000)
        let pooled = PerfPooled(record.record, source: .qianwenGo)
        #expect(abs((pooled.components.first { $0.id == .R }?.measure ?? 0) - 4.8) < 1e-9)
    }

    // MARK: - Discovery and live appends

    @Test func discoveryAndWatcherAgreeOnAccountsDepthAndFileName() throws {
        let directory = try TempDirectory()
        let first = try directory.write(Self.root + "/" + Self.log, Self.meta).path
        let second = try directory.write(Self.root + "/other/projects/b/sessions/s2/thread-events.jsonl", Self.meta).path
        let strays = [
            "thread-events.jsonl",
            "profile/projects/atlas/sessions/thread/shell-runtime.jsonl",
            "profile/projects/atlas/sessions/thread/media/thread-events.jsonl",
            "resources/packages/x/sessions/a/thread-events.jsonl",
            ".old/projects/p/sessions/s/thread-events.jsonl",
            "profile/projects/atlas/sessions/t4/Thread-Events.jsonl",
        ]
        for stray in strays { try directory.write(Self.root + "/" + stray, Self.meta) }
        let root = directory.file(Self.root).path
        let names = TranscriptFamily.qianwenGo.names(ofRoot: root)
        #expect(names == .qianwenGoSession)
        var index = DirectoryIndex(root: root, names: names)
        #expect(index.scan().sorted() == [second, first].sorted())
        func accepts(_ names: TranscriptNames, _ relative: String) -> Bool {
            names.accepts(relativeComponents: relative.split(separator: "/"))
        }
        #expect(accepts(names, Self.log) && accepts(names, "other/projects/b/sessions/s2/thread-events.jsonl"))
        for stray in strays { #expect(!accepts(names, stray), "\(stray)") }

        let projects = directory.file(Self.root + "/profile/projects").path
        let projectNames = TranscriptFamily.qianwenGo.names(ofRoot: projects)
        #expect(projectNames == .qianwenGoProjects)
        var projectIndex = DirectoryIndex(root: projects, names: projectNames)
        #expect(projectIndex.scan().count == 1)
        #expect(accepts(projectNames, "atlas/sessions/thread/thread-events.jsonl"))
        #expect(!accepts(projectNames, "b/sessions/s2/x/thread-events.jsonl") && !accepts(projectNames, Self.log))
        #expect(TranscriptDiscovery.enumerate(root: root, names: names, maxFiles: 1).count == 1)
    }

    @Test func aSymlinkedFolderIsNeverFollowed() throws {
        let directory = try TempDirectory()
        try directory.write("elsewhere/sessions/s/thread-events.jsonl", Self.meta)
        try directory.write("root/u/projects/real/sessions/s/thread-events.jsonl", Self.meta)
        try FileManager.default.createSymbolicLink(atPath: directory.file("root/u/projects/linked").path,
                                                   withDestinationPath: directory.file("elsewhere").path)
        var index = DirectoryIndex(root: directory.file("root").path, names: .qianwenGoSession)
        #expect(index.scan().map { $0.hasSuffix("/real/sessions/s/thread-events.jsonl") } == [true])
    }

    @Test func liveAppendPublishesSixtyOutputTokensPerSecondAndCountsTheCallOnce() throws {
        let directory = try TempDirectory()
        let now = Clock.milliseconds(Date()) / 1000 * 1000
        let base = now - 3100
        try directory.write(Self.root + "/" + Self.log, Self.event(0, "session_meta", #"{"session":{"cwd":"/Users/dev/atlas"}}"#, base: base)
                            + "\n" + Self.start(base: base) + "\n")
        let configuration = MonitorConfiguration(enabledSources: [.qianwenGo], qianwenGoRoot: directory.file(Self.root))
        let session = TranscriptSession(configuration: configuration, clock: { now })
        let today = SessionTests.startOfToday()
        let seeded = session.seed(todayStartMs: today)
        #expect(seeded.filesDiscovered == 1)
        let initial = session.advance(nowMs: base + 100, todayStartMs: today, emitsEvents: true).output
        #expect(initial.agents.first?.agent.phase == .generating)

        let usage = Self.usage(3000, "live", base: base)
        let resolved = try #require(realpath(directory.file(Self.root + "/" + Self.log).path, nil))
        let canonical = String(cString: resolved)
        free(resolved)
        try directory.append(Self.root + "/" + Self.log, String(usage.prefix(20)))
        _ = session.handleChanges(atCanonicalPaths: [canonical])
        #expect(session.advance(nowMs: base + 2000, todayStartMs: today, emitsEvents: true).output.today.requests == 0)
        try directory.append(Self.root + "/" + Self.log, String(usage.dropFirst(20)) + "\n")
        #expect(session.handleChanges(atCanonicalPaths: [canonical]))
        let (output, events) = session.advance(nowMs: now, todayStartMs: today, emitsEvents: true)
        let completed = events.compactMap { event -> ResponseSummary? in
            if case .responseCompleted(let summary) = event { return summary }
            return nil
        }
        let summary = try #require(completed.first)
        #expect(completed.count == 1 && summary.source == .qianwenGo && summary.project == "atlas" && summary.model == "qwen4-max")
        #expect(abs((summary.speed ?? 0) - 60) < 1e-9, "180 tokens in 3 s")
        #expect(output.todayBySource[.qianwenGo]?.requests == 1 && output.todayBySource[.qianwenGo]?.output == 180
            && output.todayBySource[.qianwenGo]?.input == 620)
        try directory.append(Self.root + "/" + Self.log, usage + "\n")
        _ = session.handleChanges(atCanonicalPaths: [canonical])
        #expect(session.advance(nowMs: now + 100, todayStartMs: today, emitsEvents: true).output.today.requests == 1)
        _ = directory
    }

    // MARK: - Traffic

    @Test func onlyTheDedicatedAgentHostCountsAsQianwenGoTraffic() {
        let windows = AgentProcessRules(platform: TrafficPlatform(kind: .windows, home: #"C:\Users\dev"#))
        let mac = AgentProcessRules(platform: TrafficPlatform(kind: .macos, home: "/Users/dev"))
        func source(_ rules: AgentProcessRules, _ path: String) -> SourceKind? {
            rules.source(executable: path, arguments: { nil }, ancestorExecutables: [])
        }
        #expect(source(windows, #"D:\Programs\QianwenApp\5.4.2\agent_host\agent_host.exe"#) == .qianwenGo)
        #expect(source(windows, #"D:\Programs\QianwenApp\5.4.2\agent_host\agent_node_launcher.exe"#) == .qianwenGo)
        #expect(source(windows, #"D:\Programs\QianwenApp\qianwen.exe"#) == nil)
        #expect(source(windows, #"C:\Other\agent_host\agent_host.exe"#) == nil)
        let framework = "/Applications/Qianwen.app/Contents/Frameworks/Qianwen Framework.framework"
        let host = "/Helpers/agent_host.app/Contents/MacOS/agent_host"
        #expect(source(mac, framework + "/Versions/5.4.5.332" + host) == .qianwenGo)
        #expect(source(mac, framework + host) == .qianwenGo, "through the framework's Helpers link")
        #expect(source(mac, "/Users/dev/Applications/Qianwen.app/Contents/Frameworks/Qianwen Framework.framework" + host) == .qianwenGo)
        #expect(source(mac, framework + "/Versions/5.4.5.332/Helpers/Qianwen Helper.app/Contents/MacOS/Qianwen Helper") == nil)
        #expect(source(mac, "/Applications/Qianwen.app/Contents/MacOS/Qianwen") == nil)
        #expect(source(mac, framework + "/Versions//Helpers/agent_host.app/Contents/MacOS/agent_host") == nil)
        #expect(source(mac, framework + "/Versions/a/b" + host) == nil)
        #expect(source(mac, "/opt/tools/agent_host.app/Contents/MacOS/agent_host") == nil)
        #expect(source(mac, "/usr/local/bin/agent_host") == nil)
    }

    @Test func theSharedTrafficCasesMatch() throws {
        let cases = try #require(try (Fixtures.json("traffic-cases.json")["qianwenGo"] as? [String: Any])?["cases"] as? [[String: Any]])
        #expect(cases.count == 3)
        for testCase in cases {
            let name = testCase.string("name") ?? "?"
            let result = TrafficCaseRunner(testCase).run()
            var failures: [String] = []
            TrafficCaseRunner.diff("", want: testCase["expected"], got: result, into: &failures)
            #expect(failures.isEmpty, "\(name): \(failures.joined(separator: "; "))")
        }
    }

    // MARK: - Quota (QUOTAS 6, 9.11)

    @Test func theAppRunsByItsBundleWhereverItIsInstalled() {
        func apps(_ rows: [[String: Any]]) -> QuotaApps {
            let inspector = FixtureInspector()
            let all: [[String: Any]] = [["pid": 1, "ppid": 0, "start": 0, "exe": "/sbin/launchd"]] + rows
            inspector.update(all)
            let table = ProcessTable(platform: TrafficPlatform(kind: .macos, home: "/Users/dev"))
            table.refresh(all.map(FixtureInspector.entry), inspector: inspector, nowMs: 1000)
            return QuotaApps.of(table, inspector: inspector)
        }
        let app = "/Users/dev/Applications/Qianwen.app/Contents/MacOS/Qianwen"
        let host = "/Applications/Qianwen.app/Contents/Frameworks/Qianwen Framework.framework/Helpers/agent_host.app/Contents/MacOS/agent_host"
        #expect(apps([["pid": 10, "ppid": 1, "start": 100, "exe": app, "bundle": "com.alibaba.tongyi"]]).runs(.qianwenGo))
        #expect(!apps([["pid": 10, "ppid": 1, "start": 100, "exe": app, "bundle": "com.example.other"]]).runs(.qianwenGo))
        let agent = apps([["pid": 11, "ppid": 1, "start": 100, "exe": host, "bundle": "com.alibaba.tongyi.agent-host"]])
        #expect(agent.runs(.qianwenGo) && !agent.qianwenApp && agent.agents == [.qianwenGo])
        #expect(!QuotaApps.none.runs(.qianwenGo))
    }

    @Test func theReaderGivesTheWindowsWithThePoints() throws {
        let temp = try TempDirectory()
        try Data(QianwenFixture.log([QianwenFixture.batch(5, [(QianwenFixture.key, QianwenFixture.storage(QianwenFixture.body))])]))
            .write(to: temp.file("000003.log"))
        var reader = QianwenGoQuotaReader(folder: temp.url)
        #expect(reader.snapshot == nil)
        let changed = reader.refresh()
        #expect(changed)
        let snapshot = try #require(reader.snapshot)
        #expect(snapshot.source == .qianwenGo && snapshot.observedMs == QianwenFixture.now && snapshot.availablePoints == 12345)
        #expect(snapshot.windows.map(\.kind) == [.fiveHour, .sevenDay])
        reader.reset()
        #expect(reader.snapshot == nil)
        #expect(QianwenGoQuotaReader.defaultFolder(home: URL(fileURLWithPath: "/Users/dev")).path
            == "/Users/dev/Library/Application Support/Qianwen/Default/Local Storage/leveldb")
    }

    @Test func sourceOrderAndRegistrations() {
        #expect(SourceKind.allCases.suffix(5) == [.qianwenGo, .minimaxCode, .almaSideChat, .alma, .almaTool]
            && TranscriptFolder.allCases.suffix(3) == [.qianwenGo, .minimaxCode, .alma])
        #expect(SourceSet(.qianwenGo).rawValue == 1 << 23)
        #expect(TranscriptFamily(.qianwenGo) == .qianwenGo && TranscriptFamily.qianwenGo.sources == [.qianwenGo]
            && TranscriptFamily.qianwenGo.folder == .qianwenGo && SourceKind.qianwenGo.transcriptFolder == .qianwenGo)
        #expect(TranscriptFamily.qianwenGo.headerLines == 0 && ToolEventExtractor.reads(.qianwenGo))
        #expect(MonitorConfiguration().resolvedRoots(for: .qianwenGo) == [TranscriptLocations.defaultQianwenGoRoot.path])
        for chosen in ["/data/qwen-agent", "/data/qwen-agent/u1/projects"] {
            let configuration = MonitorConfiguration(qianwenGoRoot: URL(fileURLWithPath: chosen, isDirectory: true))
            #expect(configuration.resolvedRoots(for: .qianwenGo) == [chosen], "a location is read where it is")
        }
        #expect(SourceLocations.locationKey("/data/qwen-agent", folder: .qianwenGo)
            != SourceLocations.locationKey("/data/qwen-agent/u1/projects", folder: .qianwenGo))
        #expect(CharacterVendors.fallback(for: .qianwenGo) == "alibaba")
    }
}
