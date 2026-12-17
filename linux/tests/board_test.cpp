#include <gtest/gtest.h>

#include "agentspeed/board.hpp"
#include "fixture_support.hpp"

using namespace agentspeed;
using namespace fixtures;

TEST(Board, RankingCases) {
    const auto text = readText(fixtureDir() / "board-ranking-cases.json");
    json::Document doc;
    ASSERT_TRUE(doc.parse(text));
    int checked = 0;
    for (const auto& item : doc.root()["cases"].elements()) {
        SCOPED_TRACE(*item["name"].string());
        board::Ranking ranking;
        for (const auto& tick : item["ticks"].elements()) {
            std::vector<board::Group> groups;
            for (const auto& g : tick["groups"].elements()) groups.push_back({*g["id"].string(), *g["live"].number(), *g["lastActiveMs"].truncated()});
            const auto [order, events] = ranking.tick(groups);
            std::vector<std::string> want;
            for (const auto& id : tick["order"].elements()) want.push_back(*id.string());
            EXPECT_EQ(order, want);
            std::string got = "[";
            for (const auto& e : events) {
                got += (got.size() > 1 ? "," : "") + std::string(R"({"type":")") + (e.type == board::RankEvent::Type::NewLeader ? "newLeader" : "overtake") +
                       R"(","id":")" + e.id + R"(","from":)" + std::to_string(e.from) + R"(,"to":)" + std::to_string(e.to) + "}";
            }
            EXPECT_EQ(got + "]", compactJson(tick["events"]));
            ++checked;
        }
    }
    EXPECT_GT(checked, 20);
}

// DESIGN 2c Resting rows: today's roots of the set, the latest line first, then by id (ordinal); the first 5.
TEST(Board, RestingRowsAreTodaysLatestRootsFirst) {
    const std::int64_t day = 1'800'000'000'000;
    const auto root = [](const char* id, std::int64_t last) { return board::RestingCandidate{id, SourceKind::Codex, "local", last}; };
    const std::vector<board::RestingCandidate> roots{root("yesterday", day - 1), root("midnight", day),   root("b", day + 5000),
                                                     root("a", day + 5000),       root("B", day + 5000),   root("late", day + 9000),
                                                     root("early", day + 1000)};
    EXPECT_EQ(board::restingRows(roots, {}, day), (std::vector<std::string>{"late", "B", "a", "b", "early"}));
    EXPECT_EQ(board::restingRows({root("yesterday", day - 1), root("midnight", day)}, {}, day), std::vector<std::string>{"midnight"});
    // The day change drops them all.
    EXPECT_TRUE(board::restingRows(roots, {}, day + 86'400'000).empty());
}

TEST(Board, RestingRowsFollowTheSetsSourcesAndHosts) {
    const std::int64_t day = 1'800'000'000'000;
    const std::vector<board::RestingCandidate> roots{{"codex-local", SourceKind::Codex, "local", day + 4},
                                                     {"claude-local", SourceKind::ClaudeCode, "local", day + 3},
                                                     {"codex-devbox", SourceKind::Codex, "devbox", day + 2},
                                                     {"claude-devbox", SourceKind::ClaudeCode, "devbox", day + 1}};
    const hosts::Subset claude{std::vector<SourceKind>{SourceKind::ClaudeCode}, std::nullopt};
    const hosts::Subset devbox{std::nullopt, std::vector<std::string>{"devbox"}};
    const hosts::Subset codexHere{std::vector<SourceKind>{SourceKind::Codex}, std::vector<std::string>{"local"}};
    EXPECT_EQ(board::restingRows(roots, claude, day), (std::vector<std::string>{"claude-local", "claude-devbox"}));
    EXPECT_EQ(board::restingRows(roots, devbox, day), (std::vector<std::string>{"codex-devbox", "claude-devbox"}));
    EXPECT_EQ(board::restingRows(roots, codexHere, day), std::vector<std::string>{"codex-local"});
    EXPECT_TRUE(board::restingRows(roots, hosts::Subset{std::vector<SourceKind>{SourceKind::Gemini}, std::nullopt}, day).empty());
}
