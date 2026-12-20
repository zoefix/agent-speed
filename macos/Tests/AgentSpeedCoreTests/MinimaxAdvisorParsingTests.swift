import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("MiniMax Code advisor results")
struct MinimaxAdvisorParsingTests {
    private func step(result: String) throws -> MinimaxMessage {
        let data = String(decoding: try JSONEncoder().encode(result), as: UTF8.self)
        let tool = #"{"tool_call_id":"a","tool_name":"advisor","tool_call_result_data":\#(data)}"#
        let row = #"{"usage":{"output_tokens":8},"tool_calls":[\#(tool)]}"#
        let message = Array(row.utf8).withUnsafeBytes { MinimaxMessage.parse($0) }
        return try #require(message)
    }

    @Test func onlyTheMatchingToolsResultIsParsedRegardlessOfMemberOrder() throws {
        let data = #""{\"details\":{\"inputTokens\":5}}""#
        let tools = #"""
            "tool_calls":[
                {"tool_call_result_data":\#(data),"tool_name":"read","tool_call_id":"read"},
                {"tool_name":"advisor","tool_call_result_data":\#(data),"tool_name":"run_code","tool_call_id":"run"},
                {"tool_name":"advisor","tool_call_result_data":\#(data),"tool_call_id":7},
                {"tool_name":"advisor","tool_call_id":"object","tool_call_result_data":{"details":{"inputTokens":9}}},
                {"tool_call_result_data":\#(data),"tool_name":"advisor","tool_call_id":"a","parent_tool_call_id":"run"},
                {"tool_name":"advisor_review","tool_call_id":"r","tool_call_result_data":\#(data)}
            ]
            """#
        var parsed: [String] = []
        func read(_ text: String, role: String? = "assistant") throws -> MinimaxMessage {
            let message = Array(text.utf8).withUnsafeBytes {
                MinimaxMessage.parse($0, role: role) { bytes, id in
                    parsed.append(id)
                    return MinimaxAdvisor.parse(bytes, id: id)
                }
            }
            return try #require(message)
        }
        let step = try read(#"{\#(tools),"usage":{}}"#)
        #expect(step.advisors.map(\.id) == ["a"])
        #expect(step.toolCalls.map(\.id) == ["read", "run", "object"], "a child call contributes usage but no action")
        let review = #"{\#(tools),"usage":{},"kind":"advisor_review"}"#
        let message = try read(review)
        #expect(message.kind(role: "assistant") == .review && message.advisors.map(\.id) == ["r"])
        _ = try read(review, role: "user")
        _ = try read(review, role: nil)
        _ = try read(#"{\#(tools)}"#)
        _ = try read(#"{\#(tools),"kind":"compaction"}"#)
        _ = try read(#"{\#(tools),"tool_calls":[],"usage":{}}"#)
        #expect(parsed == ["a", "r"])
    }

    @Test func aBadResultDoesNotLoseTheStepOrAction() throws {
        let deeplyNested = String(repeating: "[", count: 100_000)
        for result in [
            "", "{", "[]", "null", "{}", #"{"details":[]}"#, #"{"details":"bad"}"#,
            #"{"details":{"outputTokens":7}} trailing"#, #"{"details":{"inputTokens":1},"other":NaN}"#,
            #"{"details":{"outputTokens":7},"details":null}"#, #"{"details":{"inputTokens":1},"other":"# + deeplyNested,
            #"{"details":{"cacheReadTokens":2,"cacheWriteTokens":1,"inputTokens":false,"outputTokens":"4"}}"#,
        ] {
            let message = try step(result: result)
            #expect(message.advisors.isEmpty)
            #expect(message.counts.output == 8 && message.toolCalls.map(\.id) == ["a"])
        }
    }

    @Test func theLimitIsOneMiBOfDecodedUTF8() throws {
        let result = #"{"details":{"outputTokens":1},"extra":"界"}"#
        let exact = result + String(repeating: " ", count: (1 << 20) - result.utf8.count)
        let accepted = try step(result: exact)
        let oversized = try step(result: exact + " ")
        #expect(accepted.advisors.first?.usage.output == 1)
        #expect(oversized.advisors.isEmpty && oversized.toolCalls.count == 1)
    }

    @Test func advisorNumbersAreTruncatedCappedAndFiniteForTiming() throws {
        for duration in ["1e999", "-3", "0.9", "true", #""1000""#] {
            let message = try step(result: #"""
                {"details":{"durationMs":\#(duration),"inputTokens":1e999,"cacheReadTokens":12.9,
                            "cacheWriteTokens":-8,"outputTokens":4.5,"modelId":false,"providerId":"minimax"}}
                """#)
            let advisor = try #require(message.advisors.first)
            #expect(advisor.usage == TokenUsage(input: 1_000_000_000_000, cachedInput: 12, output: 4))
            #expect(advisor.durationMs == nil && advisor.model == nil && advisor.provider == nil)
        }
        let message = try step(result: #"{"details":{"durationMs":1e20,"inputTokens":1}}"#)
        let advisor = try #require(message.advisors.first)
        let record = MinimaxCalls.advisor(advisor, key: "minimaxCode:m#a", agentId: "s", rowMs: -10)
        #expect(record.startMs == Int64.min && !record.isMeasured)
        let earliest = MinimaxCalls.advisor(advisor, key: "minimaxCode:m#a", agentId: "s", rowMs: .min)
        #expect(earliest.startMs == Int64.min && !earliest.isMeasured)
    }
}
