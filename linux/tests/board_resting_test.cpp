#include <gtest/gtest.h>

#include "remote_live_support.hpp"

// DESIGN 2c Resting rows as the monitor computes them for the boards' sets: today's root agents of the set while none
// of its agents is listed, the latest first, idle, with their own 性能; and when they leave.
using namespace remote_live;

namespace {

constexpr std::int64_t kMinute = 60'000;
constexpr std::int64_t kNextDay = kDay + 86'400'000;

const hosts::Subset kEverything{};
const hosts::Subset kClaude{std::vector<SourceKind>{SourceKind::ClaudeCode}, std::nullopt};
const hosts::Subset kHostB{std::nullopt, std::vector<std::string>{kB}};
const hosts::Subset kCodexOnA{std::vector<SourceKind>{SourceKind::Codex}, std::vector<std::string>{kA}};

remote::RemoteAgent at(const std::string& host, const std::string& name, SourceKind source, std::int64_t lastLine, bool subagent = false) {
    auto a = agent(host, name, source, Phase::Idle, std::nullopt, lastLine);
    a.project = name;
    a.subagent = subagent;
    return a;
}

struct Harness {
    Harness() : monitor(emptyConfig()) {
        monitor.start(kNow, kDay);
        send({hostsOf({{kA, "devbox"}, {kB, "gpu"}}), status(kA, remote::StatusCode::Connected), status(kB, remote::StatusCode::Connected)});
        send({agentChange(at(kA, "old", SourceKind::Codex, kDay - kMinute)),
              agentChange(at(kA, "a", SourceKind::Codex, kNow - 40 * kMinute)),
              agentChange(at(kA, "b", SourceKind::Codex, kNow - 20 * kMinute)),
              agentChange(at(kA, "c", SourceKind::ClaudeCode, kNow - 30 * kMinute)),
              agentChange(at(kA, "kid", SourceKind::Codex, kNow - 15 * kMinute)),
              agentChange(at(kA, "flagged", SourceKind::ClaudeCode, kNow - 12 * kMinute, true)),
              agentChange(at(kA, "orphan", SourceKind::Codex, kNow - 25 * kMinute)),
              agentChange(at(kA, "gemini", SourceKind::Gemini, kNow - 11 * kMinute)),
              agentChange(at(kB, "d", SourceKind::Codex, kNow - 35 * kMinute)),
              agentChange(at(kB, "e", SourceKind::Codex, kNow - 50 * kMinute)),
              remote::feed::Parents{kA, {{agentId(kA, "kid"), agentId(kA, "a")}, {agentId(kA, "orphan"), agentId(kA, "gone")}}}});
        monitor.setRestingSubsets({kEverything, kClaude, kHostB, kCodexOnA});
    }
    void send(const std::vector<remote::FeedChange>& changes) { monitor.applyRemote(changes, kNow); }
    Snapshot snapshot(std::int64_t now = kNow, std::int64_t today = kDay) { return monitor.snapshot(now, today); }
    Monitor monitor;
};

std::vector<std::string> ids(const std::vector<AgentRow>& rows) {
    std::vector<std::string> out;
    for (const auto& r : rows) out.push_back(r.id);
    return out;
}

std::vector<std::string> named(const std::string& host, const std::vector<std::string>& names) {
    std::vector<std::string> out;
    for (const auto& n : names) out.push_back(agentId(host, n));
    return out;
}

}  // namespace

TEST(BoardResting, TodaysRootsOfEachIdleSetLatestFirst) {
    Harness h;
    const auto snap = h.snapshot();
    ASSERT_TRUE(snap.agents.empty());
    ASSERT_EQ(snap.restingSets.size(), 4u);
    // Five, whatever the size: e (the oldest root) is left out; yesterday's agent, a sub-agent with a tracked parent,
    // one marked a sub-agent by its source and one of a source that is not enabled never come.
    auto everything = named(kA, {"b", "orphan", "c"});
    everything.push_back(agentId(kB, "d"));
    everything.push_back(agentId(kA, "a"));
    EXPECT_EQ(ids(snap.restingSets[0]), everything);
    EXPECT_EQ(ids(snap.restingSets[1]), named(kA, {"c"}));
    EXPECT_EQ(ids(snap.restingSets[2]), named(kB, {"d", "e"}));
    EXPECT_EQ(ids(snap.restingSets[3]), named(kA, {"b", "orphan", "a"}));
    for (const auto& row : snap.restingSets[0]) {
        EXPECT_EQ(row.phase, Phase::Idle) << row.id;
        EXPECT_EQ(row.depth, 0) << row.id;
        EXPECT_FALSE(row.parentId) << row.id;
        EXPECT_FALSE(row.subagent) << row.id;
        EXPECT_EQ(row.liveOutput, 0) << row.id;
        ASSERT_TRUE(row.perf) << row.id;
    }
    EXPECT_EQ(snap.restingSets[0][0].project, "b");
    EXPECT_EQ(snap.restingSets[0][0].model, "gpt-5.5");
    EXPECT_EQ(snap.restingSets[0][0].host, kA);
}

TEST(BoardResting, ARowCarriesItsOwnRestingScore) {
    Harness h;
    std::vector<remote::FeedChange> responses;
    for (int i = 0; i < 4; ++i) {
        const auto end = kNow - (28 - 2 * i) * kMinute;
        responses.push_back(response(record("b" + std::to_string(i), kA, end - 20'000, end, 400, "b"), kA, false));
    }
    h.send(responses);
    const auto rows = h.snapshot().restingSets[3];
    ASSERT_EQ(ids(rows), named(kA, {"b", "orphan", "a"}));
    ASSERT_TRUE(rows[0].perf && rows[0].perf->score.score);
    EXPECT_EQ(rows[0].perf->score.form, perf::Form::Resting);
    EXPECT_TRUE(rows[0].perf->score.provisional);
    EXPECT_EQ(rows[2].perf->score.form, perf::Form::None) << "no response in the window: no score";
}

TEST(BoardResting, AListedAgentEndsTheSetsRestingRowsAtOnce) {
    Harness h;
    h.send({agentChange(at(kA, "busy", SourceKind::Codex, kNow - 1000))});
    auto snap = h.snapshot();
    ASSERT_EQ(snap.agents.size(), 1u);
    EXPECT_TRUE(snap.restingSets[0].empty());
    EXPECT_TRUE(snap.restingSets[3].empty());
    // Sets the agent is not in keep theirs.
    EXPECT_EQ(ids(snap.restingSets[1]), named(kA, {"c"}));
    EXPECT_EQ(ids(snap.restingSets[2]), named(kB, {"d", "e"}));
    // Ten minutes later it has left the list and leads the resting rows.
    snap = h.snapshot(kNow + 11 * kMinute);
    ASSERT_TRUE(snap.agents.empty());
    EXPECT_EQ(ids(snap.restingSets[3]), named(kA, {"busy", "b", "orphan", "a"}));
}

TEST(BoardResting, RowsLeaveAtTheDayChange) {
    Harness h;
    EXPECT_EQ(h.snapshot(kNextDay - 1000).restingSets[0].size(), 5u);
    const auto snap = h.snapshot(kNextDay + 1000, kNextDay);
    for (const auto& rows : snap.restingSets) EXPECT_TRUE(rows.empty());
}

TEST(BoardResting, RowsLeaveWithTheirAgentAndTheirHost) {
    Harness h;
    h.send({remote::feed::AgentRemoved{agentId(kA, "b")}});
    EXPECT_EQ(ids(h.snapshot().restingSets[3]), named(kA, {"orphan", "a"}));
    h.send({remote::feed::RemoveHost{kB}});
    const auto snap = h.snapshot();
    EXPECT_EQ(ids(snap.restingSets[0]), named(kA, {"orphan", "c", "a"}));
    EXPECT_TRUE(snap.restingSets[2].empty());
}

TEST(BoardResting, WithoutBoardsNothingIsComputed) {
    Harness h;
    h.monitor.setRestingSubsets({});
    EXPECT_TRUE(h.snapshot().restingSets.empty());
}
