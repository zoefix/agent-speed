import Foundation
import Testing
@testable import AgentSpeedCore

struct MagpieFastPricingTests {
    @Test func pricesOnlyMatchedOpenAIFastResponses() throws {
        let folder = try TempDirectory()
        let path = try folder.write("usage.jsonl", """
        {"response_id":"fast","agent":"codex","provider":"openai","host":"chatgpt.com","tier_sent":"priority"}
        {"response_id":"standard","agent":"codex","provider":"openai","host":"chatgpt.com","tier_sent":"priority","tier_served":"default"}
        {"response_id":"relay","agent":"codex","provider":"custom-relay","host":"relay.example","tier_sent":"priority","tier_served":"priority"}
        {"response_id":"unofficial-host","agent":"codex","provider":"openai","host":"relay.example","tier_sent":"priority"}
        {"response_id":"ultrafast","agent":"codex","provider":"openai","host":"chatgpt.com","tier_sent":"ultrafast"}
        """ + "\n")
        var parser = CodexParser(agentId: "codex", fileID: 1, magpiePricing: MagpieFastPricing(logPath: path.path))
        var deduper = Deduper()
        parser.consume(.line(CodexLine(timestampMs: 1, kind: .turnContext(model: "gpt-6.1-sol", cwd: nil))),
                       deduper: &deduper) { _ in }
        var records: [ResponseRecord] = []
        let usage = CodexRawUsage(input: 400_130, cached: 399_232, output: 456)
        for id in ["fast", "standard", "relay", "unofficial-host", "ultrafast", "without-gateway-row"] {
            let line = CodexLine(timestampMs: 2, kind: .modernUsage(responseId: id, threadId: nil, usage: usage))
            parser.consume(.line(line), deduper: &deduper) { records.append($0.record) }
        }
        #expect(records.map(\.fast) == [true, false, false, false, false, false])
        #expect(records.map { PriceBook.bundled.cost(of: $0) } == [180_557, 90_278, 90_278, 90_278, 90_278, 90_278])
    }

    @Test func picksUpAppendedRowsOnceComplete() throws {
        let folder = try TempDirectory()
        let path = try folder.write("usage.jsonl", "")
        let pricing = MagpieFastPricing(logPath: path.path)
        let row = #"{"response_id":"new","agent":"codex","provider":"openai","host":"api.openai.com","tier_sent":"priority","tier_served":"auto"}"#
        #expect(!pricing.isFast(responseID: "new"))
        try folder.append("usage.jsonl", row)
        #expect(!pricing.isFast(responseID: "new"))
        try folder.append("usage.jsonl", "\n")
        #expect(pricing.isFast(responseID: "new"))
    }
}
