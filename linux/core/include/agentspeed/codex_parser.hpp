#pragma once

#include <functional>

#include "agentspeed/quota/codex_line.hpp"
#include "agentspeed/transcript_parser.hpp"

namespace agentspeed {

// METRICS 4.2: Codex rollouts (`.jsonl`, and `.jsonl.zst` read whole, 5.3).
class CodexParser : public TranscriptParser {
public:
    CodexParser(std::string agentId, Deduper& deduper);
    void feed(std::string_view line, ResponseSink& sink) override;
    void reset() override;

    std::optional<std::int64_t> createdMs() const { return fileCreatedMs_; }
    const std::optional<std::string>& metaThreadId() const { return metaThreadId_; }
    const std::optional<std::string>& parentThreadId() const { return parentThreadId_; }
    AgentLink link() const override {
        return {agentId(), LinkKind::CodexThread, metaThreadId_, parentThreadId_, fileCreatedMs_, 0};
    }

    struct Usage {
        std::int64_t input = 0, cached = 0, cacheWrite = 0, output = 0, reasoning = 0, totalTokens = 0;
    };

    CopyFacts copyFacts() const override { return {fileCreatedMs_, subagentStartOrdinal_, false}; }

    // QUOTAS 3: every `event_msg` `token_count` line whose `payload.rate_limits` has a window, after the copied-history
    // checks (METRICS 3.5). Set before the first line: the first of them is told with the rollout's creator.
    using RateLimitObserver = std::function<void(const quota::RateLimitLine& line)>;
    void setRateLimitObserver(RateLimitObserver observer) { rateLimitObserver_ = std::move(observer); }

private:
    void handle(const json::Value& root, std::string_view text, ResponseSink& sink);
    void onInput(std::int64_t ts);
    void afterUsage(std::int64_t ts);
    void emitResponse(const std::string& key, const TokenCounts& tokens, std::int64_t ts, ResponseSink& sink,
                      const ExecutionModes& modes);
    void setContext(const ExecutionModes& context);
    void observeRateLimits(const json::Value& limits, std::int64_t ts);
    std::string threadId() const { return metaThreadId_ ? *metaThreadId_ : agentId(); }

    bool pathIsSubagent_;
    std::optional<std::int64_t> fileCreatedMs_;
    std::optional<std::int64_t> subagentStartOrdinal_;
    std::string myAgentPath_ = "/root";
    std::optional<std::string> metaThreadId_;
    std::optional<std::string> parentThreadId_;
    std::optional<std::string> provider_;
    std::optional<std::int64_t> pendingStartMs_;
    bool streaming_ = false;
    std::optional<std::int64_t> firstOutputMs_;
    bool sawModernUsage_ = false;
    std::optional<Usage> previousLegacyTotals_;
    // Facts that apply from their time on (EXECUTION-MODES, Codex); also the agent's current facts.
    ExecutionModes context_;
    RateLimitObserver rateLimitObserver_;
    // The latest turn start (`task_started`, `user_message`), else the first line read.
    std::optional<std::int64_t> turnMs_;
    // The key of the rollout's creator, and the time of its first line with a window.
    std::optional<std::string> creatorKey_;
    std::optional<std::int64_t> firstLimitsMs_;
};

}  // namespace agentspeed
