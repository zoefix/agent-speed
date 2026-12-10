#pragma once

#include <cstdint>
#include <optional>
#include <string>

#include "agentspeed/transcript_parser.hpp"

namespace agentspeed {

namespace commandcode {

enum class Kind { Other, Session, Message, EffortChange, ModelChange };
enum class Role { Other, User, Assistant };

// One line of a Command Code transcript, with only what METRICS 4.22 reads.
struct Line {
    Kind kind = Kind::Other;
    bool supported = false;  // a header whose `version` is the number 3
    std::optional<std::string> id, cwd, model, effort;
    std::optional<std::int64_t> timestampMs, createdMs;
    Role role = Role::Other;
    bool usesTools = false, hasToolResults = false, hasUsage = false;
    TokenCounts tokens;
};

Line readLine(const json::Value& root);
// `message.meta.createdAt` truncated when it is a finite number above 0: a response's end, an input's time.
std::optional<std::int64_t> createdMs(const json::Value& message);
// An assistant entry's dedupe key, `commandcode:<id>:<timestamp ms>`, which copies of the entry keep.
std::string responseKey(const std::string& id, std::int64_t timestampMs);

}  // namespace commandcode

// METRICS 4.22: Command Code sessions, whose rounds are written after their tools ran.
class CommandCodeParser : public TranscriptParser {
public:
    CommandCodeParser(std::string agentId, Deduper& deduper);
    void feed(std::string_view line, ResponseSink& sink) override;
    void reset() override;
    // No parents: sub-agents leave no transcript, and a fork or clone is a session of its own (METRICS 6.7).
    AgentLink link() const override { return {agentId(), LinkKind::CommandCodeSession, std::nullopt, std::nullopt, headerMs_, 0}; }
    CopyFacts copyFacts() const override;

private:
    void apply(const commandcode::Line& line, ResponseSink& sink);
    void applyAssistant(const commandcode::Line& line, std::int64_t ts, ResponseSink& sink);

    bool headerSeen_ = false;
    bool readsEntries_ = false;
    std::optional<std::int64_t> headerMs_;
    std::optional<std::int64_t> pendingStartMs_;
};

}  // namespace agentspeed
