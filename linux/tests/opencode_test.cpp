#include <gtest/gtest.h>

#include "agentspeed/opencode.hpp"

// EXECUTION-MODES, OpenCode: the tier an OpenAI model id names (`-fast`, `-ultrafast`), beside the served tier.
using namespace agentspeed;

namespace {

opencode::SessionInfo session() {
    opencode::SessionInfo s;
    s.id = "ses_1";
    return s;
}

opencode::Row assistantRow(const std::string& provider, const std::string& model, const std::string& serviceTier = "") {
    const auto native = serviceTier.empty() ? std::string() : R"(,"native":{"serviceTier":")" + serviceTier + R"("})";
    opencode::Row row;
    row.id = "msg_1";
    row.sessionId = "ses_1";
    row.kind = opencode::RowKind::Assistant;
    row.data = opencode::readData(R"({"time":{"created":1000,"streamed":2000},"model":{"providerID":")" + provider + R"(","id":")" +
                                  model + R"("},"tokens":{"input":10,"output":5})" + native + "}");
    return row;
}

std::optional<ModeAttribution> responseSpeed(const opencode::Row& row) {
    const auto r = opencode::response(row, session());
    EXPECT_TRUE(r.has_value());
    return r ? effort_speed::speed(r->modes) : std::nullopt;
}

ModeAttribution openAiSpeed(const std::string& mode, const std::string& evidence) {
    return {ModeKind::Speed, mode, evidence, std::string("openai")};
}

}  // namespace

TEST(OpenCodeModes, AnOpenAiTierIdIsTheRecordedTier) {
    const auto ultrafast = assistantRow("openai", "gpt-6.2-sol-ultrafast");
    EXPECT_EQ(responseSpeed(ultrafast), openAiSpeed("ultrafast", "recorded"));
    EXPECT_EQ(effort_speed::speed(opencode::replay(session(), {ultrafast}).modes), openAiSpeed("ultrafast", "recorded")) << "current";
    EXPECT_EQ(responseSpeed(assistantRow("openai", "gpt-6.2-sol-fast")), openAiSpeed("fast", "recorded"));
    EXPECT_FALSE(responseSpeed(assistantRow("openai", "gpt-6.2-sol"))) << "no tier in the id";
}

TEST(OpenCodeModes, TheServedTierDecides) {
    EXPECT_EQ(responseSpeed(assistantRow("openai", "gpt-6.2-sol-fast", "default")), openAiSpeed("standard", "served"));
}

TEST(OpenCodeModes, OnlyTheOpenAiProvidersIdsNameATier) {
    EXPECT_FALSE(responseSpeed(assistantRow("anthropic", "claude-opus-5-5-fast")));
    EXPECT_FALSE(responseSpeed(assistantRow("azure", "gpt-6.2-sol-ultrafast")));
}
