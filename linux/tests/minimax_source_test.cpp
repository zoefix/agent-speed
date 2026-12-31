#include <gtest/gtest.h>

#include <algorithm>
#include <map>

#include "agentspeed/engine.hpp"
#include "agentspeed/fs_util.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/minimax_source.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/perf.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/traffic.hpp"
#include "fixture_support.hpp"
#include "minimax_test_support.hpp"

// MiniMax Code (METRICS 4.24): its roots and location list, live reading through the `-wal` while the runtime writes
// (new rows, snapshot rows rewritten in place, turns that end without a step, forks), the monitor and traffic.
// minimax_fixture_test replays the shared fixtures.
using namespace agentspeed;
using minimax_test::RuntimeDatabase;
using minimax_test::TempDir;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kDay = 1797465600000;  // 2026-12-17T00:00:00Z
constexpr std::int64_t kT = kDay + 9 * 3'600'000;

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

// The responses and tool calls of a source's reads, by key and in order.
struct Reads {
    std::vector<minimax::Update> updates;
    std::map<std::string, std::pair<ParsedResponse, bool>> responses;
    std::vector<minimax::Tool> tools;

    void take(std::vector<minimax::Update> next) {
        for (auto& update : next) {
            for (const auto& e : update.emitted) {
                if (e.response) {
                    responses[e.response->key] = {*e.response, e.completion};
                } else {
                    tools.push_back(*e.tool);
                }
            }
            updates.push_back(std::move(update));
        }
    }
};

minimax::Agent agentOf(const minimax::Source& source, const std::string& session) {
    for (const auto& agent : source.agents()) {
        if (agent.sessionId == session) return agent;
    }
    ADD_FAILURE() << "no agent for " << session;
    return {};
}

std::vector<minimax::Root> rootsOf(const std::string& location) {
    LocationLists lists;
    lists.set(RootFamily::MiniMaxCode, {DataLocation::at(location)});
    return SourceLocations::resolve(lists, environmentOf({}), "/nonexistent-home").miniMaxRoots;
}

}  // namespace

// MARK: - Roots and location lists

TEST(MiniMaxRoots, TheSourceAndItsListComeAfterCommandCode) {
    const auto& order = locationListOrder();
    EXPECT_EQ(order.size(), 24u);
    EXPECT_EQ(*std::next(order.rbegin()), RootFamily::MiniMaxCode) << "Linux has no Qianwen Go: after Command Code";
    EXPECT_EQ(listName(RootFamily::MiniMaxCode), "minimaxCode");
    EXPECT_EQ(listNamed("minimaxCode"), RootFamily::MiniMaxCode);
    EXPECT_EQ(familyOf(SourceKind::MiniMaxCode), RootFamily::MiniMaxCode);
    EXPECT_EQ(sourceId(SourceKind::MiniMaxCode), "minimaxCode");
    EXPECT_EQ(sourceFromId("minimaxCode"), SourceKind::MiniMaxCode);
    EXPECT_EQ(*std::next(MonitorConfig::allSources().rbegin()), SourceKind::MiniMaxCode) << "before Alma in the source order";
    EXPECT_EQ(MonitorConfig::allSources().size(), 25u);
}

// METRICS 6.9: first tokens from the decode time, reasoning inside the output, tool actions from the steps.
TEST(MiniMaxRoots, WhatThePerformanceScoreCanRead) {
    EXPECT_FALSE(perf::notRecorded(perf::Id::L, SourceKind::MiniMaxCode));
    EXPECT_TRUE(perf::notRecorded(perf::Id::R, SourceKind::MiniMaxCode));
    EXPECT_FALSE(perf::notRecorded(perf::Id::N, SourceKind::MiniMaxCode));
    EXPECT_FALSE(perf::notRecorded(perf::Id::H, SourceKind::MiniMaxCode));
    EXPECT_TRUE(work::hasActions(SourceKind::MiniMaxCode));

    engine::ThinkingWindow window;
    window.add(SourceKind::MiniMaxCode, 10, 4);
    window.add(SourceKind::Codex, 10, 4);
    EXPECT_EQ(window.weight, 20);
    EXPECT_EQ(window.reasoning, 4) << "MiniMax Code's weight adds nothing to the reasoning share";
    EXPECT_EQ(window.reasoningWeight, 10);
}

TEST(MiniMaxRoots, TheDataFolderAndTheProfileFolders) {
    const auto folder = [](std::map<std::string, std::string> env) { return minimax::dataFolder(environmentOf(std::move(env)), "/home/dev"); };
    EXPECT_EQ(folder({}), "/home/dev/.minimax");
    EXPECT_EQ(folder({{"MINIMAX_DATA_DIR", "  /srv/mm \t"}, {"MAVIS_DATA_DIR", "/srv/mavis"}}), "/srv/mm") << "trimmed";
    EXPECT_EQ(folder({{"MINIMAX_DATA_DIR", " "}, {"MAVIS_DATA_DIR", "/srv/mavis"}}), "/srv/mavis") << "the product's earlier name";
    EXPECT_EQ(folder({{"MINIMAX_DATA_DIR", ""}, {"MAVIS_DATA_DIR", "\n"}}), "/home/dev/.minimax");
    EXPECT_EQ(SourceLocations::defaultRoot(SourceKind::MiniMaxCode, environmentOf({{"MINIMAX_DATA_DIR", "/srv/mm"}}), "/h"), "/srv/mm");

    TempDir temp;
    for (const auto* name : {".minimax", ".minimax-work", ".minimax-a.b_c-1", ".minimax-a..b", ".minimax-dot.", ".minimax-", ".minimax-_x",
                             ".minimax-bad!name", ".mavis", ".minimax-code"}) {
        fs::create_directories(temp.path / name);
    }
    fs::create_directories(temp.path / (".minimax-" + std::string(64, 'p')));
    fs::create_directories(temp.path / (".minimax-" + std::string(65, 'q')));
    const auto home = temp.path.string();
    EXPECT_EQ(minimax::profileFolders(home), (std::vector<std::string>{temp.file(".minimax-a.b_c-1"), temp.file(".minimax-code"),
                                                                        temp.file(".minimax-" + std::string(64, 'p')), temp.file(".minimax-work")}))
        << "valid names in ordinal order; the installer's folder has no database";
    EXPECT_EQ(minimax::automaticFolders(environmentOf({{"MINIMAX_DATA_DIR", "/srv/mm"}}), home).front(), "/srv/mm");
    EXPECT_EQ(minimax::splitModel(std::string(" minimax/MiniMax-M3 ")), (std::pair<std::optional<std::string>, std::optional<std::string>>{"MiniMax-M3", "minimax"}));
    EXPECT_EQ(minimax::splitModel(std::string("custom_provider:x/a/b")).first, "a/b");
    EXPECT_EQ(minimax::splitModel(std::string("/MiniMax-M3")).second, std::nullopt);
    EXPECT_EQ(minimax::splitModel(std::string("minimax/")).first, "minimax/");
    EXPECT_EQ(minimax::splitModel(std::string("  ")).first, std::nullopt);
}

// METRICS 2.1 Editing: a data folder, its `v2` folder and its `v2/sqlite` folder name one database; the automatic entry
// reads the profile folders too, so the default location alone is added as a user location.
TEST(MiniMaxRoots, OneDatabaseIsOneLocation) {
    TempDir temp;
    RuntimeDatabase(temp.file(".minimax/v2/sqlite/runtime-state.sqlite"), false).close();
    RuntimeDatabase(temp.file(".minimax-work/v2/sqlite/runtime-state.sqlite"), false).close();
    RuntimeDatabase(temp.file("other/v2/sqlite/runtime-state.sqlite"), false).close();
    fs::create_directories(temp.path / "empty/v2/sqlite");
    const auto home = temp.path.string();
    const auto environment = environmentOf({});
    const auto key = [&](const std::string& relative) { return locationKey(temp.file(relative), RootFamily::MiniMaxCode); };
    EXPECT_EQ(key("other"), temp.file("other/v2/sqlite/runtime-state.sqlite"));
    EXPECT_EQ(key("other/v2"), key("other"));
    EXPECT_EQ(key("other/v2/sqlite"), key("other"));
    EXPECT_EQ(key("empty"), temp.file("empty/v2/sqlite/runtime-state.sqlite")) << "where the database would be";
    EXPECT_EQ(key("empty/v2/sqlite"), key("empty"));

    const auto automatic = automaticKeys(RootFamily::MiniMaxCode, LocationLists(), environment, home);
    EXPECT_EQ(automatic.keys, (std::vector<std::string>{temp.file(".minimax/v2/sqlite/runtime-state.sqlite"),
                                                         temp.file(".minimax-work/v2/sqlite/runtime-state.sqlite")}));
    LocationLists lists;
    EXPECT_EQ(lists.add(temp.file(".minimax/v2"), RootFamily::MiniMaxCode, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(temp.file(".minimax-work"), RootFamily::MiniMaxCode, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(temp.file("other"), RootFamily::MiniMaxCode, automatic), AddOutcome::Added);
    EXPECT_EQ(lists.add(temp.file("other/v2/sqlite"), RootFamily::MiniMaxCode, automatic), AddOutcome::AlreadyListed);
    EXPECT_TRUE(automaticIsWiderThanDefault(RootFamily::MiniMaxCode));
    EXPECT_FALSE(acceptsDatabaseFile(RootFamily::MiniMaxCode));
    LocationLists userOnly;
    userOnly.set(RootFamily::MiniMaxCode, {DataLocation::at(temp.file("other"))});
    EXPECT_EQ(userOnly.add(temp.file(".minimax"), RootFamily::MiniMaxCode, automatic), AddOutcome::Added) << "narrower than automatic";

    // The list resolves to the data folder, the profiles and each user location, each database read once.
    lists.set(RootFamily::MiniMaxCode, {DataLocation::automaticEntry(), DataLocation::at(temp.file("other")),
                                        DataLocation::at(temp.file(".minimax-work/v2"))});
    const auto l = SourceLocations::resolve(lists, environment, home);
    EXPECT_EQ(l.miniMaxRoots, (std::vector<minimax::Root>{minimax::Root::folder(temp.file(".minimax")), minimax::Root::profiles(home),
                                                         minimax::Root::location(temp.file("other")),
                                                         minimax::Root::location(temp.file(".minimax-work/v2"))}));
    EXPECT_EQ(minimax::databases(l.miniMaxRoots), (std::vector<std::string>{temp.file(".minimax/v2/sqlite/runtime-state.sqlite"),
                                                                            temp.file(".minimax-work/v2/sqlite/runtime-state.sqlite"),
                                                                            temp.file("other/v2/sqlite/runtime-state.sqlite")}));
    EXPECT_EQ(minimax::displayRoot(l.miniMaxRoots), temp.file(".minimax"));
    EXPECT_TRUE(l.fileRoots().empty() || l.fileRoots().back().first != RootFamily::MiniMaxCode) << "no transcript files";

    // Settings name the data folder; the entry is there when any database of the automatic set is.
    EXPECT_EQ(automaticShown(RootFamily::MiniMaxCode, environment, home), std::vector<std::string>{temp.file(".minimax")});
    EXPECT_EQ(defaultLocations(RootFamily::MiniMaxCode, environment, home),
              (std::vector<std::string>{temp.file(".minimax"), temp.file(".minimax-work")}));
    fs::remove_all(temp.path / ".minimax");
    const auto entry = locationEntry(RootFamily::MiniMaxCode, DataLocation::automaticEntry(), environment, home);
    EXPECT_TRUE(entry.exists) << "a profile's database";
    EXPECT_EQ(entry.reveal, temp.file(".minimax-work"));
    ASSERT_EQ(entry.shown.size(), 1u);
    EXPECT_FALSE(entry.shown.front().second);
    EXPECT_EQ(minimax::displayRoot(SourceLocations::resolve(LocationLists(), environment, home).miniMaxRoots), temp.file(".minimax-work"));
    EXPECT_TRUE(locationEntry(RootFamily::MiniMaxCode, DataLocation::at(temp.file("other/v2")), environment, home).exists);
    EXPECT_FALSE(locationEntry(RootFamily::MiniMaxCode, DataLocation::at(temp.file("empty")), environment, home).exists);
}

TEST(MiniMaxRoots, ADatabaseIsARegularFileNamedExactly) {
    TempDir temp;
    RuntimeDatabase(temp.file("real/v2/sqlite/runtime-state.sqlite"), false).close();
    fs::create_directories(temp.path / "linked/v2/sqlite");
    fs::create_symlink(temp.file("real/v2/sqlite/runtime-state.sqlite"), temp.file("linked/v2/sqlite/runtime-state.sqlite"));
    fs::create_directory_symlink(temp.path / "real", temp.path / "alias");
    EXPECT_EQ(minimax::resolveLocation(temp.file("linked")), std::nullopt) << "never a symbolic link";
    EXPECT_EQ(minimax::resolveLocation(temp.file("alias")), temp.file("alias/v2/sqlite/runtime-state.sqlite")) << "a data folder may be one";
    EXPECT_EQ(minimax::databases({minimax::Root::location(temp.file("real")), minimax::Root::location(temp.file("alias"))}),
              std::vector<std::string>{temp.file("real/v2/sqlite/runtime-state.sqlite")})
        << "one database, named twice";
}

// MARK: - Live reading

// The runtime keeps its rows in the `-wal` while it runs: the reader sees them without a checkpoint and never writes.
TEST(MiniMaxLive, NewRowsAreReadThroughTheWal) {
    TempDir temp;
    RuntimeDatabase db(temp.file("data/v2/sqlite/runtime-state.sqlite"));
    db.session("s1", kT, "/w/aurora");
    db.ingress("t1", "s1", "accepted", kT);
    db.row("s1", "u1", "user", "t1", kT, minimax_test::kUser);
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("data")), deduper);
    Reads reads;
    reads.take(source.seed(kDay));
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Generating);
    EXPECT_EQ(agentOf(source, "s1").inFlightStartMs, kT);
    EXPECT_TRUE(source.refresh().empty()) << "nothing changed";

    db.token("s1", "t1", "minimax/MiniMax-M3", kT + 100, 9000, 200, 1000);
    reads.take(source.refresh());
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Tools) << "a step ended and its tools run";
    db.row("s1", "m1", "assistant", "t1", kT + 2000, minimax_test::step(minimax_test::usage(9000, 200, 1000, 0, 800, 300), {minimax_test::tool("read", "c1")}));
    db.row("s1", "m2", "assistant", "t1", kT + 3000, minimax_test::step(minimax_test::usage(9100, 50, 1200, 0, 600, 200)));
    reads.take(source.refresh());
    ASSERT_TRUE(fs::exists(db.path() + "-wal"));
    ASSERT_EQ(reads.responses.size(), 2u);
    const auto& [first, completion] = reads.responses.at("minimaxCode:m1");
    EXPECT_TRUE(completion);
    EXPECT_FALSE(reads.updates.back().seeded);
    EXPECT_EQ(first.startMs, kT + 100) << "a step with tools: its token row's ts";
    EXPECT_EQ(first.endMs, kT + 900);
    EXPECT_EQ(first.firstMs, kT + 600);
    EXPECT_EQ(first.tokens.input, 10000);
    EXPECT_EQ(first.model, "MiniMax-M3");
    EXPECT_EQ(first.provider, "minimax");
    const auto& second = reads.responses.at("minimaxCode:m2").first;
    EXPECT_EQ(second.startMs, kT + 2400);
    EXPECT_EQ(second.model, "MiniMax-M3") << "the turn's model";
    ASSERT_EQ(reads.tools.size(), 1u);
    EXPECT_EQ(reads.tools[0].action.callMs, kT + 900);
    EXPECT_EQ(reads.tools[0].action.resultMs, kT + 2000);
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Idle);
    EXPECT_EQ(agentOf(source, "s1").lastLineMs, kT + 3000);
    EXPECT_EQ(source.activeSessionCount(kDay), 1);

    // Pricing: MiniMax's own ids through provider `minimax`; an id the table does not list stays unpriced.
    pricing::PriceBook prices;
    EXPECT_GT(prices.cost(first, "2026-12-17").value_or(0), 0);
    auto unknown = first;
    unknown.model = "MiniMax-Z9-Unreleased";
    EXPECT_EQ(prices.cost(unknown, "2026-12-17"), std::nullopt);
}

// Programmatic tool calling: the snapshot row of a step whose `run_code` runs is replaced in place by the finished step.
TEST(MiniMaxLive, APendingRowRewrittenInPlaceBecomesAStep) {
    TempDir temp;
    RuntimeDatabase db(temp.file("data/v2/sqlite/runtime-state.sqlite"));
    db.session("s1", kT);
    db.ingress("t1", "s1", "accepted", kT);
    db.row("s1", "u1", "user", "t1", kT, minimax_test::kUser);
    db.token("s1", "t1", "minimax/MiniMax-M3", kT + 300, 8000, 150, 1000);
    const auto snapshot = db.row("s1", "x", "assistant", "t1", kT + 1000,
                                 minimax_test::pending({minimax_test::tool("run_code", "r1", 1), minimax_test::tool("read", "r2", 2, "r1")}));
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("data")), deduper);
    Reads reads;
    reads.take(source.seed(kDay));
    EXPECT_TRUE(reads.responses.empty());
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Tools);
    EXPECT_EQ(agentOf(source, "s1").lastLineMs, kT + 1000);

    db.replace(snapshot, kT + 4000,
               minimax_test::step(minimax_test::usage(8000, 150, 1000, 0, 900, 400),
                                  {minimax_test::tool("run_code", "r1", 2), minimax_test::tool("read", "r2", 2, "r1")}));
    reads.take(source.refresh());
    ASSERT_TRUE(reads.responses.contains("minimaxCode:x"));
    const auto& call = reads.responses.at("minimaxCode:x").first;
    EXPECT_EQ(call.startMs, kT + 300);
    EXPECT_EQ(call.endMs, kT + 1200);
    EXPECT_EQ(call.firstMs, kT + 800);
    ASSERT_EQ(reads.tools.size(), 1u) << "the tool run_code called is not the model's";
    EXPECT_EQ(reads.tools[0].action.tool, "run_code");
    EXPECT_EQ(reads.tools[0].action.resultMs, kT + 4000);
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Generating) << "its tools ended and the next request follows";
    EXPECT_EQ(agentOf(source, "s1").lastLineMs, kT + 4000);

    // A snapshot whose turn ended without a step stops being pending: a later rewrite is not read.
    const auto stale = db.row("s1", "y", "assistant", "t1", kT + 5000, minimax_test::pending({minimax_test::tool("run_code", "r3", 1)}));
    reads.take(source.refresh());
    db.ingress("t1", "s1", "aborted", kT, kT + 6000);
    reads.take(source.refresh());
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Idle);
    db.replace(stale, kT + 7000, minimax_test::step(minimax_test::usage(10, 5, 0, 0, 100, 50)));
    reads.take(source.refresh());
    EXPECT_FALSE(reads.responses.contains("minimaxCode:y"));
}

// A failed or aborted turn writes no step: its ingress row ends it, read while the agent is not idle.
TEST(MiniMaxLive, AnEndedTurnMakesTheAgentIdle) {
    TempDir temp;
    RuntimeDatabase db(temp.file("data/v2/sqlite/runtime-state.sqlite"));
    db.session("s1", kT);
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("data")), deduper);
    source.seed(kDay);
    EXPECT_TRUE(source.agents().empty()) << "no row yet";

    db.ingress("t1", "s1", "accepted", kT);
    db.row("s1", "u1", "user", "t1", kT, minimax_test::kUser);
    source.refresh();
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Generating);
    db.ingress("t1", "s1", "failed", kT, kT + 2500);
    const auto updates = source.refresh();
    ASSERT_FALSE(updates.empty());
    const auto agent = agentOf(source, "s1");
    EXPECT_EQ(agent.phase, Phase::Idle);
    EXPECT_EQ(agent.inFlightStartMs, std::nullopt);
    EXPECT_EQ(agent.lastLineMs, kT + 2500);
}

// A fork copies the rows it keeps, with their `msg_id`, into a new session: the copies add only `lastLineMs`.
TEST(MiniMaxLive, AForksCopiesAddNoCalls) {
    TempDir temp;
    RuntimeDatabase db(temp.file("data/v2/sqlite/runtime-state.sqlite"));
    db.session("s1", kT, "/w/aurora");
    db.row("s1", "u1", "user", "t1", kT, minimax_test::kUser);
    const auto answer = minimax_test::step(minimax_test::usage(9000, 200, 0, 0, 800, 300));
    db.row("s1", "m1", "assistant", "t1", kT + 1000, answer);
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("data")), deduper);
    Reads reads;
    reads.take(source.seed(kDay));
    ASSERT_EQ(reads.responses.size(), 1u);

    db.session("s2", kT + 60'000, "/w/aurora-fork");
    db.row("s2", "u1", "user", "t1", kT, minimax_test::kUser);
    db.row("s2", "m1", "assistant", "t1", kT + 1000, answer);
    db.row("s2", "u2", "user", "t2", kT + 60'000, minimax_test::kUser);
    db.row("s2", "m2", "assistant", "t2", kT + 61'000, minimax_test::step(minimax_test::usage(9500, 100, 0, 0, 700, 200)));
    reads.take(source.refresh());
    ASSERT_EQ(reads.responses.size(), 2u);
    EXPECT_EQ(reads.responses.at("minimaxCode:m1").first.agentId, source.readers().front()->path() + "#s1") << "the original keeps it";
    EXPECT_EQ(reads.responses.at("minimaxCode:m2").first.agentId, source.readers().front()->path() + "#s2");
    EXPECT_EQ(agentOf(source, "s2").project, "aurora-fork");
    EXPECT_EQ(agentOf(source, "s2").phase, Phase::Idle);
    EXPECT_EQ(agentOf(source, "s2").lastLineMs, kT + 61'000);
}

// Two databases of the list: a session the first has is not read from the second, nor are calls the first owns.
TEST(MiniMaxLive, TheEarliestDatabaseKeepsItsSessionsAndCalls) {
    TempDir temp;
    const auto answer = minimax_test::step(minimax_test::usage(100, 10, 0, 0, 300, 100));
    for (const auto* folder : {".minimax", ".minimax-work"}) {
        RuntimeDatabase db(temp.file(std::string(folder) + "/v2/sqlite/runtime-state.sqlite"), false);
        db.session("shared", kT);
        db.row("shared", "m1", "assistant", "t1", kT + 1000, answer);
        db.session(std::string("own") + folder, kT);
        db.row(std::string("own") + folder, "m2", "assistant", "t2", kT + 2000, answer);
        db.close();
    }
    Deduper deduper;
    minimax::Source source(SourceLocations::resolve(LocationLists(), environmentOf({}), temp.path.string()).miniMaxRoots, deduper);
    Reads reads;
    reads.take(source.seed(kDay));
    ASSERT_EQ(source.readers().size(), 2u);
    std::set<std::string> agents;
    for (const auto& agent : source.agents()) agents.insert(agent.id);
    EXPECT_EQ(agents, (std::set<std::string>{temp.file(".minimax/v2/sqlite/runtime-state.sqlite#shared"),
                                             temp.file(".minimax/v2/sqlite/runtime-state.sqlite#own.minimax"),
                                             temp.file(".minimax-work/v2/sqlite/runtime-state.sqlite#own.minimax-work")}));
    EXPECT_EQ(reads.responses.at("minimaxCode:m2").first.agentId, temp.file(".minimax/v2/sqlite/runtime-state.sqlite#own.minimax"))
        << "a key another database owns adds nothing";
    EXPECT_EQ(source.activeSessionCount(kDay), 3);
}

// Many token rows: the old ones are forgotten, a recent step still meets its token row.
TEST(MiniMaxLive, OldTokenRowsAreForgottenRecentOnesStillMatch) {
    TempDir temp;
    RuntimeDatabase db(temp.file("data/v2/sqlite/runtime-state.sqlite"));
    db.session("s1", kT);
    db.row("s1", "u0", "user", "t0", kT - 8 * 3'600'000, minimax_test::kUser);
    db.execute("BEGIN");
    for (int i = 0; i < 8300; ++i) db.token("s1", "t0", "minimax/MiniMax-M3", kT - 8 * 3'600'000 + i, 100 + i, 10);
    db.execute("COMMIT");
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("data")), deduper);
    Reads reads;
    reads.take(source.seed(kDay));
    db.row("s1", "u1", "user", "t1", kT, minimax_test::kUser);
    db.token("s1", "t1", "minimax/MiniMax-M3", kT + 100, 500, 50);
    reads.take(source.refresh());
    EXPECT_EQ(agentOf(source, "s1").phase, Phase::Tools);
    db.row("s1", "m1", "assistant", "t1", kT + 3000, minimax_test::step(minimax_test::usage(500, 50, 0, 0, 900, 300), {minimax_test::tool("read", "c1")}));
    reads.take(source.refresh());
    ASSERT_TRUE(reads.responses.contains("minimaxCode:m1"));
    EXPECT_EQ(reads.responses.at("minimaxCode:m1").first.startMs, kT + 100);
    EXPECT_EQ(reads.responses.at("minimaxCode:m1").first.endMs, kT + 1000);
}

// A database replaced by another file is read again like at startup; its keys update their responses.
TEST(MiniMaxLive, AReplacedDatabaseIsReadAgain) {
    TempDir temp;
    const auto path = temp.file("data/v2/sqlite/runtime-state.sqlite");
    {
        RuntimeDatabase db(path, false);
        db.session("s1", kT);
        db.row("s1", "m1", "assistant", "t1", kT + 1000, minimax_test::step(minimax_test::usage(100, 10, 0, 0, 300, 100)));
    }
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("data")), deduper);
    Reads reads;
    reads.take(source.seed(kDay));
    ASSERT_TRUE(reads.responses.at("minimaxCode:m1").second);
    {
        RuntimeDatabase db(temp.file("next.sqlite"), false);
        db.session("s1", kT);
        db.row("s1", "m1", "assistant", "t1", kT + 1000, minimax_test::step(minimax_test::usage(100, 20, 0, 0, 300, 100)));
    }
    fs::rename(temp.file("next.sqlite"), path);
    reads.take(source.refresh());
    ASSERT_GE(reads.updates.size(), 2u);
    EXPECT_TRUE(reads.updates.back().seeded);
    EXPECT_FALSE(reads.responses.at("minimaxCode:m1").second) << "an update, not a new request";
    EXPECT_EQ(reads.responses.at("minimaxCode:m1").first.tokens.output, 20);
}

TEST(MiniMaxLive, ADatabaseWithoutTheRequiredColumnsIsUnsupported) {
    TempDir temp;
    const auto path = temp.file("old/v2/sqlite/runtime-state.sqlite");
    fs::create_directories(fs::path(path).parent_path());
    sqlite::Connection::open(path, sqlite::OpenMode::ReadWrite)
        .execute("CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL, updated_at_ms INTEGER NOT NULL)");
    Deduper deduper;
    minimax::Source source(rootsOf(temp.file("old")), deduper);
    EXPECT_TRUE(source.seed(kDay).empty() || source.agents().empty());
    EXPECT_TRUE(source.available());
    EXPECT_TRUE(source.unsupported());
}

// MARK: - Monitor

// Through the monitor: the source row, today's sessions without sub-agents, parents, working folders and actions.
TEST(MiniMaxMonitor, TheFixtureHomeThroughTheMonitor) {
    TempDir temp;
    fs::copy(fixtures::fixtureDir() / "minimax/home/.minimax", temp.path / ".minimax", fs::copy_options::recursive);
    RootSettings s;
    s.miniMaxCode = temp.file(".minimax");
    MonitorConfig config;
    config.locations = SourceLocations::resolve(s, processEnvironment(), "/nonexistent-home");
    config.enabled = {SourceKind::MiniMaxCode};
    Monitor monitor(config);
    const auto now = kDay + 14 * 3'600'000;
    monitor.start(now, kDay);
    const auto snap = monitor.snapshot(now, kDay);
    const auto row = std::find_if(snap.sources.begin(), snap.sources.end(), [](const SourceRow& r) { return r.source == SourceKind::MiniMaxCode; });
    ASSERT_NE(row, snap.sources.end());
    EXPECT_TRUE(row->available);
    EXPECT_EQ(row->path, temp.file(".minimax"));
    EXPECT_EQ(monitor.sessionCount(SourceKind::MiniMaxCode, kDay), 3) << "atlas, the fork and the failed turn; not the sub-agent";
    const auto database = temp.file(".minimax/v2/sqlite/runtime-state.sqlite");
    EXPECT_EQ(monitor.parentOf(database + "#mvs_s2explore"), database + "#mvs_s1atlas");
    EXPECT_EQ(monitor.cwdOf(database + "#mvs_s1atlas"), "/Users/dev/projects/atlas");
    EXPECT_EQ(monitor.agents().at(database + "#mvs_s1atlas").model, "MiniMax-M3");
    const auto* actions = monitor.actionsFor(database + "#mvs_s1atlas");
    ASSERT_NE(actions, nullptr);
    ASSERT_EQ(actions->actions().size(), 2u);
    EXPECT_EQ(actions->actions()[0].tool, "read");
    EXPECT_TRUE(actions->actions()[0].seeded);
    EXPECT_EQ(snap.warnings.malformedLines, 3);
    std::int64_t requests = 0;
    for (const auto& r : monitor.responses()) requests += r.source == SourceKind::MiniMaxCode ? 1 : 0;
    EXPECT_EQ(requests, 8);
}

// MARK: - Traffic

TEST(MiniMaxTraffic, TheNpmPackageIsTheAgent) {
    using namespace traffic;
    Env env;
    env.platform = Platform::Linux;
    env.home = "/home/dev";
    const auto process = [](std::string exe, std::vector<std::string> args) {
        Process p;
        p.pid = 10;
        p.exe = std::move(exe);
        p.args = std::move(args);
        return p;
    };
    EXPECT_EQ(matchSource(env, process("/usr/bin/node", {"node", "/usr/lib/node_modules/@minimax-ai/code/cli.js", "exec", "go"}), {}),
              SourceKind::MiniMaxCode);
    EXPECT_EQ(matchSource(env, process("/home/dev/.minimax-code/node/bin/node", {"node", "/home/dev/.minimax-code/lib/node_modules/@minimax-ai/code/cli.js"}), {}),
              SourceKind::MiniMaxCode)
        << "the installer's own Node.js";
    EXPECT_EQ(matchSource(env, process("/usr/bin/node", {"node", "/home/dev/src/minimax-code/dist/cli.js"}), {}), std::nullopt)
        << "a source checkout is not the package";
    EXPECT_EQ(matchSource(env, process("/usr/bin/python3", {"python3", "/usr/lib/node_modules/@minimax-ai/code/cli.js"}), {}), std::nullopt)
        << "a script host only";
}
