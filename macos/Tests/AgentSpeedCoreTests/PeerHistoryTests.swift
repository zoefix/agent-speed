import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Peer history export")
struct PeerHistoryTests {
    static let emptyAggregate =
        #"{"requests":0,"input":0,"cachedInput":0,"cacheWriteInput":0,"output":0,"reasoning":0,"measuredOutput":0,"measuredMs":0,"unfinalized":0,"agents":0,"costMicroUsd":null,"unpricedRequests":null,"models":{},"unpriced":[],"modes":[]}"#

    let decoder = RelayLineDecoder(hostId: "8C0D6B0A-1111-4222-8333-944455556666")

    func message(_ line: Data, sourceLocation: SourceLocation = #_sourceLocation) -> RelayMessage? {
        guard case .message(let message) = decoder.decode(line) else {
            Issue.record("not a message: \(decoder.decode(line))", sourceLocation: sourceLocation)
            return nil
        }
        return message
    }

    func localDay() -> DailyUsage {
        DailyUsage(
            day: "2026-11-03", source: .codex,
            totals: TokenTotals(requests: 3, input: 1200, cachedInput: 0, cacheWriteInput: 0, output: 340, reasoning: 0),
            measuredOutput: 300, measuredMs: 2000, unfinalized: 0, agents: 1, peak: 99,
            models: [ModelUsage(model: "gpt-5.5", requests: 3, output: 340, measuredOutput: 300, measuredMs: 2000,
                                cost: CostTally(costMicroUsd: 1234, unpricedRequests: 0)),
                     ModelUsage(model: "a\"b", requests: 0, output: 0, measuredOutput: 0, measuredMs: 0,
                                cost: CostTally(costMicroUsd: 0, unpricedRequests: 0))],
            cost: CostTally(costMicroUsd: 1234, unpricedRequests: 0),
            modeUsage: [
                ExecutionModeUsage(model: "gpt-5.5",
                                   attribution: ExecutionModeAttribution(kind: .serviceTier, mode: "fast",
                                                                         evidence: "recorded", provider: "openai"),
                                   requests: 1, output: 100, measuredOutput: 90, measuredMs: 500),
                ExecutionModeUsage(model: "gpt-5.5",
                                   attribution: ExecutionModeAttribution(kind: .serviceTier, mode: "not a mode",
                                                                         evidence: "recorded", provider: "openai"),
                                   requests: 1, output: 1, measuredOutput: 1, measuredMs: 1),
            ],
            unpriced: UnpricedReading(requests: 3, facts: [
                UnpricedFact(key: UnpricedFactKey(model: "mystery", provider: nil, fast: false), requests: 1),
            ])
        )
    }

    @Test func aggregateMatchesTheRelayEncoding() {
        let json = PeerHistory.aggregateJSON(localDay())
        let expected = #"{"requests":3,"input":1200,"cachedInput":0,"cacheWriteInput":0,"output":340,"reasoning":0,"#
            + #""measuredOutput":300,"measuredMs":2000,"unfinalized":0,"agents":1,"costMicroUsd":1234,"unpricedRequests":0,"#
            + #""models":{"a\"b":[0,0,0,0,0,0],"gpt-5.5":[3,340,300,2000,1234,0]},"unpriced":[["mystery",null,false,false,1]],"#
            + #""modes":[["gpt-5.5","serviceTier","fast","recorded","openai",1,100,90,500]]}"#
        #expect(json == expected)
        #expect(!json.contains("\"peak\""))
    }

    @Test func emptyAggregateMatchesAZeroDay() {
        let day = DailyUsage(day: "2026-11-03", source: .codex, totals: TokenTotals(), measuredOutput: 0,
                             measuredMs: 0, unfinalized: 0, agents: 0, peak: 12, models: [])
        #expect(PeerHistory.aggregateJSON(day) == Self.emptyAggregate)
    }

    @Test func linesRoundTripAndTheDigestCoversTheExactText() throws {
        var record = PerfRecord()
        record.n = 2
        record.outputSum = 340
        record.durationMsSum = 2000
        record.latencyBins[3] = 2
        record.toolLnSum = 17.25
        record.activeMs = 60_000
        let perf = PerfDayRecord(key: PerfRecordKey(day: "2026-11-03", source: .codex, model: "gpt-5.5"), record: record)
        let lines = PeerHistory.lines(usage: [localDay()], perf: [perf], analyzed: 4)
        #expect(lines.count == 3)
        guard case .historyDay(let day) = message(lines[0]) else { return }
        guard case .historyPerf(let decodedPerf) = message(lines[1]) else { return }
        guard case .historyDone(let sent, let analyzed) = message(lines[2]) else { return }
        #expect(sent == 1 && analyzed == 4)
        #expect(day.aggregateJSON == PeerHistory.aggregateJSON(localDay()))
        #expect(day.digest == RemoteHistoryDigest.digest(
            aggregateJSON: day.aggregateJSON, perf: [(model: decodedPerf.model, json: decodedPerf.recordJSON)]))
        #expect(day.aggregate.requests == 3 && day.aggregate.models["a\"b"]?.requests == 0)
        #expect(day.aggregate.modes.count == 1 && day.aggregate.modes[0].mode == "fast")
        #expect(decodedPerf.record.n == 2 && decodedPerf.record.latencyBins[3] == 2)
        #expect(decodedPerf.record.toolLnSum == 17.25)
        #expect(decodedPerf.recordJSON == PeerHistory.recordJSON(record))
    }

    @Test func unchangedDigestSendsOnlyHistoryDone() throws {
        let lines = PeerHistory.lines(usage: [localDay()], perf: [], analyzed: 7)
        guard case .historyDay(let day) = message(lines[0]) else { return }
        let again = PeerHistory.lines(usage: [localDay()], perf: [], held: [day.digestKey: day.digest], analyzed: 7)
        #expect(again.count == 1)
        #expect(message(again[0]) == .historyDone(days: 0, analyzed: 7))
    }

    @Test func remoteRowsAndImpossibleDaysAreLeftOut() {
        var remote = localDay()
        remote.host = "8C0D6B0A-1111-4222-8333-944455556666"
        let ancient = DailyUsage(day: "1999-12-31", source: .codex, totals: TokenTotals(requests: 1),
                                 measuredOutput: 0, measuredMs: 0, unfinalized: 0, agents: 1, peak: nil, models: [])
        let days = PeerHistory.days(usage: [remote, ancient, localDay()], perf: [
            PerfDayRecord(key: PerfRecordKey(day: "1999-01-01", source: .gemini, model: "x"), record: PerfRecord()),
        ])
        #expect(days.map(\.key) == ["2026-11-03/codex"])
    }

    @Test func performanceWithoutAnAggregateUsesAnEmptyOne() throws {
        var record = PerfRecord()
        record.n = 1
        let lines = PeerHistory.lines(usage: [], perf: [
            PerfDayRecord(key: PerfRecordKey(day: "2026-11-04", source: .gemini, model: "flash"), record: record),
        ])
        guard case .historyDay(let day) = message(lines[0]) else { return }
        guard case .historyPerf(let perf) = message(lines[1]) else { return }
        #expect(day.aggregateJSON == Self.emptyAggregate)
        #expect(day.source == .gemini && perf.model == "flash" && perf.record.n == 1)
        #expect(day.digest == RemoteHistoryDigest.digest(aggregateJSON: day.aggregateJSON,
                                                         perf: [(model: perf.model, json: perf.recordJSON)]))
    }

    @Test @MainActor func localPeerHistoryIsEmptyBeforeTheServiceStarts() {
        let service = HistoryService(store: HistoryStore(),
                                     storeURL: URL(fileURLWithPath: "/private/tmp/agent-speed-peer-history-unused.sqlite"))
        #expect(service.localPeerHistory() == .empty)
    }

    @Test func aModelTheDecoderWouldRejectIsOmitted() throws {
        let day = DailyUsage(
            day: "2026-11-03", source: .codex, totals: TokenTotals(requests: 1), measuredOutput: 0, measuredMs: 0,
            unfinalized: 0, agents: 1, peak: nil,
            models: [ModelUsage(model: "ok", requests: 1, output: 1),
                     ModelUsage(model: "bad\u{0000}name", requests: 9, output: 9)]
        )
        let lines = PeerHistory.lines(usage: [day], perf: [
            PerfDayRecord(key: PerfRecordKey(day: "2026-11-03", source: .codex, model: "bad\u{0000}name"),
                          record: PerfRecord()),
        ])
        guard case .historyDay(let decoded) = message(lines[0]) else { return }
        #expect(Set(decoded.aggregate.models.keys) == ["ok"])
        #expect(lines.count == 2)
    }
}
