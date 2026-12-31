#include <gtest/gtest.h>

#include <algorithm>
#include <map>
#include <set>

#include "agentspeed/actions.hpp"
#include "agentspeed/alma_source.hpp"
#include "agentspeed/character/store.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/perf.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/traffic.hpp"
#include "alma_test_support.hpp"

// Alma (METRICS 4.25): its roots and location list, live reading through the `-wal` while Alma writes, databases that are
// damaged, replaced or named twice, the monitor and traffic. alma_fixture_test replays the shared fixtures.
using namespace agentspeed;
using alma_test::ChatDatabase;
using alma_test::TempDir;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kDay = 1798502400000;  // 2026-12-29T00:00:00Z
constexpr std::int64_t kT = kDay + 9 * 3'600'000;

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

std::map<std::string, alma::Agent> agentsOf(const alma::Source& source) {
    std::map<std::string, alma::Agent> out;
    for (auto& agent : source.agents()) out[agent.id] = std::move(agent);
    return out;
}

std::vector<std::string> keysOf(const alma::Update& update) {
    std::vector<std::string> out;
    for (const auto& [response, completion] : update.responses) out.push_back(response.key);
    return out;
}

}  // namespace

// MARK: - Roots and location list

TEST(AlmaRoots, TheSourceAndItsListComeLast) {
    const auto& order = locationListOrder();
    EXPECT_EQ(order.size(), 24u);
    EXPECT_EQ(order.back(), RootFamily::Alma);
    EXPECT_EQ(listName(RootFamily::Alma), "alma");
    EXPECT_EQ(listNamed("alma"), RootFamily::Alma);
    EXPECT_EQ(familyOf(SourceKind::Alma), RootFamily::Alma);
    EXPECT_EQ(sourceId(SourceKind::Alma), "alma");
    EXPECT_EQ(sourceFromId("alma"), SourceKind::Alma);
    EXPECT_EQ(*MonitorConfig::allSources().rbegin(), SourceKind::Alma) << "last in the source order";
    EXPECT_EQ(MonitorConfig::allSources().size(), 25u);
}

// METRICS 6.9: no first tokens and no actions; reasoning and caches are counted apart.
TEST(AlmaRoots, WhatThePerformanceScoreCanRead) {
    EXPECT_TRUE(perf::notRecorded(perf::Id::L, SourceKind::Alma));
    EXPECT_TRUE(perf::notRecorded(perf::Id::N, SourceKind::Alma));
    EXPECT_FALSE(perf::notRecorded(perf::Id::R, SourceKind::Alma));
    EXPECT_FALSE(perf::notRecorded(perf::Id::H, SourceKind::Alma));
    EXPECT_FALSE(work::hasActions(SourceKind::Alma));
}

// METRICS 2.1 Editing: the automatic entry reads the desktop app's folder and the server's; the first is the default
// location, so adding it back restores the entry.
TEST(AlmaRoots, TheAutomaticEntryAndTheSameLocations) {
    TempDir temp;
    const auto desktop = temp.file(".config/alma"), server = temp.file(".local/share/alma"), custom = temp.file("custom");
    ChatDatabase(alma::databaseOf(server), false).close();
    ChatDatabase(alma::databaseOf(custom), false).close();
    fs::create_directories(desktop);
    const auto home = temp.path.string();
    const auto environment = environmentOf({});
    EXPECT_EQ(SourceLocations::defaultRoot(SourceKind::Alma, environment, home), desktop);
    const auto automatic = automaticKeys(RootFamily::Alma, LocationLists(), environment, home);
    EXPECT_EQ(automatic.keys, (std::vector<std::string>{alma::databaseOf(desktop), alma::databaseOf(server)}));

    auto l = SourceLocations::resolve(LocationLists(), environment, home);
    EXPECT_EQ(l.almaRoots, (std::vector<std::string>{desktop, server}));
    EXPECT_EQ(alma::databases(l.almaRoots), std::vector<std::string>{alma::databaseOf(server)});
    EXPECT_EQ(alma::displayRoot(l.almaRoots), server) << "the first folder that has a database";
    EXPECT_TRUE(l.fileRoots().empty() || l.fileRoots().back().first != RootFamily::Alma) << "no transcript files";

    LocationLists lists;
    EXPECT_EQ(lists.add(server, RootFamily::Alma, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(custom, RootFamily::Alma, automatic), AddOutcome::Added);
    EXPECT_EQ(lists.add(custom + "/", RootFamily::Alma, automatic), AddOutcome::AlreadyListed);
    EXPECT_EQ(SourceLocations::resolve(lists, environment, home).almaRoots, (std::vector<std::string>{desktop, server, custom}));
    EXPECT_FALSE(l.readsSame(SourceLocations::resolve(lists, environment, home)));
    lists.remove(RootFamily::Alma, DataLocation::automaticEntry());
    EXPECT_FALSE(automaticIsWiderThanDefault(RootFamily::Alma));
    EXPECT_EQ(lists.add(desktop, RootFamily::Alma, automatic), AddOutcome::RestoredAutomatic);
    EXPECT_FALSE(acceptsDatabaseFile(RootFamily::Alma));

    // Settings name both folders; each is there when it holds the database.
    const auto entry = locationEntry(RootFamily::Alma, DataLocation::automaticEntry(), environment, home);
    EXPECT_EQ(entry.shown, (std::vector<std::pair<std::string, bool>>{{desktop, false}, {server, true}}));
    EXPECT_TRUE(entry.exists);
    EXPECT_EQ(entry.reveal, server);
    EXPECT_TRUE(locationEntry(RootFamily::Alma, DataLocation::at(custom), environment, home).exists);
    EXPECT_FALSE(locationEntry(RootFamily::Alma, DataLocation::at(desktop), environment, home).exists);

    // `$ALMA_DATA_DIR` replaces both.
    const auto moved = environmentOf({{"ALMA_DATA_DIR", custom}, {"XDG_CONFIG_HOME", "/cfg"}});
    EXPECT_EQ(SourceLocations::resolve(LocationLists(), moved, home).almaRoots, std::vector<std::string>{custom});
}

TEST(AlmaRoots, ADatabaseIsARegularFileNamedExactly) {
    TempDir temp;
    ChatDatabase(temp.file("real/chat_threads.db"), false).close();
    fs::create_directories(temp.path / "linked");
    fs::create_symlink(temp.file("real/chat_threads.db"), temp.file("linked/chat_threads.db"));
    fs::create_directory_symlink(temp.path / "real", temp.path / "alias");
    EXPECT_TRUE(alma::databases({temp.file("linked")}).empty()) << "never a symbolic link";
    EXPECT_EQ(alma::databases({temp.file("alias")}), std::vector<std::string>{temp.file("alias/chat_threads.db")}) << "a data folder may be one";
    EXPECT_EQ(alma::databases({temp.file("real"), temp.file("alias")}), std::vector<std::string>{temp.file("real/chat_threads.db")})
        << "one database, named twice";
}

// MARK: - Other agents

// METRICS 4.25: a provider of the type `acp`, `acp` itself, or an id that ends in `-acp`, as those of Alma's own entries do.
TEST(AlmaCalls, OtherAgentsAreToldByTheirProvider) {
    alma::Providers providers;
    providers.types = {{"p1", "anthropic"}, {"mine", "acp"}, {"claude-sub", "claude-subscription"}};
    for (const auto* id : {"acp", "codex-acp", "antigravity-acp", "pi-acp", "claude-code-acp", "mine"}) {
        EXPECT_TRUE(providers.isOtherAgent(std::string(id))) << id;
    }
    for (const auto* id : {"p1", "claude-sub", "gone", "acp-proxy", "macp", "codex-ACP", "", "plugin:openai-codex-auth:openai-codex"}) {
        EXPECT_FALSE(providers.isOtherAgent(std::string(id))) << id;
    }
    EXPECT_FALSE(providers.isOtherAgent(std::nullopt));
}

// The ids of Alma's own entries stay in the rows after the provider was deleted: no call, no agent, no phase.
TEST(AlmaCalls, ADeletedProviderOfAnotherAgentStillTells) {
    TempDir temp;
    ChatDatabase db(temp.file("alma/chat_threads.db"));
    db.op("m1", "handed", kT, "chat", "codex-acp:gpt-6.3-astra", "codex-acp");
    db.step("m1", 1, kT + 8000, "call_llm", 6000, 120, 8000);
    db.op("m2", "own", kT, "chat", "plugin:openai-codex-auth:openai-codex:gpt-6.3-astra", "plugin:openai-codex-auth:openai-codex");
    db.step("m2", 1, kT + 9000, "call_llm", 500, 50);
    db.execute("INSERT INTO aux_usage_records(id, purpose, model, thread_id, input_tokens, output_tokens, timestamp) VALUES "
               "('aux_handed', 'tool', 'codex-acp:gpt-6.3-astra', 'handed', 800, 8, '" + alma_test::iso(kT + 10'000) + "')");
    Deduper deduper;
    alma::Source source({temp.file("alma")}, deduper);
    const auto updates = source.seed(kDay);
    ASSERT_EQ(updates.size(), 1u);
    ASSERT_EQ(keysOf(updates[0]), std::vector<std::string>{"alma:op_m2__1"}) << "a plugin's requests are Alma's own";
    EXPECT_EQ(updates[0].responses[0].first.model, "gpt-6.3-astra");
    ASSERT_EQ(source.agents().size(), 1u);
    EXPECT_EQ(source.agents()[0].id, db.path() + "#own");
}

// MARK: - Live reading

// Alma keeps its rows in the `-wal` while it runs: the reader sees them without a checkpoint and never writes.
TEST(AlmaLive, NewRowsAreReadThroughTheWal) {
    TempDir temp;
    ChatDatabase db(temp.file("alma/chat_threads.db"));
    db.thread("th");
    db.op("m1", "th", kT);
    db.step("m1", 1, kT + 2000);
    Deduper deduper;
    alma::Source source({temp.file("alma")}, deduper);
    const auto seeded = source.seed(kDay);
    ASSERT_TRUE(fs::exists(db.path() + "-wal"));
    ASSERT_EQ(seeded.size(), 1u);
    EXPECT_TRUE(seeded[0].seeded);
    ASSERT_EQ(keysOf(seeded[0]), std::vector<std::string>{"alma:op_m1__1"});
    const auto& first = seeded[0].responses[0].first;
    EXPECT_EQ(first.startMs, kT);
    EXPECT_EQ(first.endMs, kT + 2000);
    EXPECT_EQ(first.model, "claude-opus-5-6");
    EXPECT_EQ(first.provider, "anthropic");
    const auto id = db.path() + "#th";
    EXPECT_EQ(agentsOf(source).at(id).phase, Phase::Idle);
    EXPECT_EQ(agentsOf(source).at(id).project, "atlas");
    EXPECT_TRUE(source.refresh().empty()) << "nothing changed: nothing is read";

    db.op("m2", "th", kT + 10'000);
    db.step("m2", 1, kT + 13'000, "call_tool", 1000, 100, 3000);
    const auto live = source.refresh();
    ASSERT_EQ(live.size(), 1u);
    EXPECT_FALSE(live[0].seeded);
    ASSERT_EQ(keysOf(live[0]), std::vector<std::string>{"alma:op_m2__1"});
    EXPECT_TRUE(live[0].responses[0].second);
    EXPECT_EQ(live[0].responses[0].first.startMs, std::nullopt) << "the tools ran inside the step: tokens, no speed";
    EXPECT_EQ(agentsOf(source).at(id).phase, Phase::Generating);
    EXPECT_EQ(agentsOf(source).at(id).inFlightStartMs, kT + 13'000);
}

// A turn stopped before its first request ends writes no step: its op is read again while the agent is not idle.
TEST(AlmaLive, ATurnThatEndsWithoutAStepIsReadAgain) {
    TempDir temp;
    ChatDatabase db(temp.file("alma/chat_threads.db"));
    db.op("m1", "th", kT);
    Deduper deduper;
    alma::Source source({temp.file("alma")}, deduper);
    source.seed(kDay);
    const auto id = db.path() + "#th";
    EXPECT_EQ(agentsOf(source).at(id).phase, Phase::Generating);
    EXPECT_EQ(agentsOf(source).at(id).project, "Alma") << "a deleted thread has no project";
    db.end("m1", "aborted", kT + 4000);
    const auto updates = source.refresh();
    ASSERT_EQ(updates.size(), 1u);
    EXPECT_TRUE(updates[0].responses.empty());
    EXPECT_EQ(agentsOf(source).at(id).phase, Phase::Idle);
    EXPECT_EQ(agentsOf(source).at(id).inFlightStartMs, std::nullopt);
    EXPECT_EQ(agentsOf(source).at(id).lastLineMs, kT + 4000);
}

// METRICS 4.25 Reading: the newest row was deleted, so a `rowid` may be used again. The window is read again as at startup
// and counts nothing twice.
TEST(AlmaLive, RowsThatMovedAreReadAgain) {
    TempDir temp;
    ChatDatabase db(temp.file("alma/chat_threads.db"));
    db.op("m1", "th", kT);
    db.step("m1", 1, kT + 1000);
    db.aux("aux_old", kT + 2000, 60, 6);
    Deduper deduper;
    alma::Source source({temp.file("alma")}, deduper);
    source.seed(kDay);
    db.execute("DELETE FROM aux_usage_records");
    db.aux("aux_new", kT + 3000, 70, 7);
    const auto updates = source.refresh();
    ASSERT_EQ(updates.size(), 1u);
    EXPECT_TRUE(updates[0].seeded);
    EXPECT_TRUE(updates[0].removed.empty());
    std::map<std::string, bool> completions;
    for (const auto& [response, completion] : updates[0].responses) completions[response.key] = completion;
    EXPECT_EQ(completions, (std::map<std::string, bool>{{"alma:op_m1__1", false}, {"alma:aux_new", true}}));
}

TEST(AlmaLive, ADamagedDatabaseIsTriedAgain) {
    TempDir temp;
    const auto path = temp.write("alma/chat_threads.db", std::string(8192, 'x'));
    Deduper deduper;
    alma::Source source({temp.file("alma")}, deduper);
    for (const auto& update : source.seed(kDay)) EXPECT_FALSE(update.changed());
    EXPECT_EQ(source.unreadableCount(), 1);
    EXPECT_FALSE(source.unsupported());
    EXPECT_TRUE(source.available());
    EXPECT_FALSE(source.refresh().empty()) << "tried at every check";
    {
        ChatDatabase db(temp.file("next/chat_threads.db"), false);
        db.op("m1", "th", kT);
        db.step("m1", 1, kT + 2000);
    }
    fs::rename(temp.file("next/chat_threads.db"), path);
    const auto updates = source.refresh();
    ASSERT_EQ(updates.size(), 1u);
    EXPECT_EQ(keysOf(updates[0]), std::vector<std::string>{"alma:op_m1__1"});
    EXPECT_EQ(source.unreadableCount(), 0);
}

// A database replaced by another file is read again like at startup; its keys update their responses.
TEST(AlmaLive, AReplacedDatabaseIsReadAgain) {
    TempDir temp;
    const auto path = temp.file("alma/chat_threads.db");
    {
        ChatDatabase db(path, false);
        db.op("m1", "old", kT);
        db.step("m1", 1, kT + 2000);
    }
    Deduper deduper;
    alma::Source source({temp.file("alma")}, deduper);
    source.seed(kDay);
    {
        ChatDatabase db(temp.file("next/chat_threads.db"), false);
        db.op("m1", "new", kT);
        db.step("m1", 1, kT + 2000);
        db.step("m1", 2, kT + 5000);
    }
    fs::rename(temp.file("next/chat_threads.db"), path);
    const auto updates = source.refresh();
    ASSERT_EQ(updates.size(), 1u);
    EXPECT_TRUE(updates[0].seeded);
    EXPECT_EQ(updates[0].removed, std::vector<std::string>{path + "#old"});
    ASSERT_EQ(keysOf(updates[0]), (std::vector<std::string>{"alma:op_m1__1", "alma:op_m1__2"}));
    EXPECT_FALSE(updates[0].responses[0].second) << "a call counted before is only updated";
    EXPECT_TRUE(updates[0].responses[1].second);
    ASSERT_EQ(agentsOf(source).size(), 1u);

    fs::remove(path);
    const auto gone = source.rediscover(kDay);
    ASSERT_EQ(gone.size(), 1u);
    EXPECT_EQ(gone[0].removed, std::vector<std::string>{path + "#new"});
    EXPECT_FALSE(source.available());
}

// A database that appears before one already read, as the desktop app's first start does, takes its threads first.
TEST(AlmaLive, ADatabaseThatAppearsJoinsTheList) {
    TempDir temp;
    {
        ChatDatabase db(temp.file("server/chat_threads.db"), false);
        db.op("m1", "shared", kT);
        db.step("m1", 1, kT + 1000);
        db.op("m2", "own", kT);
        db.step("m2", 1, kT + 1000);
    }
    Deduper deduper;
    alma::Source source({temp.file("desktop"), temp.file("server")}, deduper);
    source.seed(kDay);
    EXPECT_EQ(source.readers().size(), 1u);
    EXPECT_EQ(source.activeSessionCount(kDay), 2);
    {
        ChatDatabase db(temp.file("desktop/chat_threads.db"), false);
        db.op("m3", "shared", kT + 5000);
        db.step("m3", 1, kT + 6000);
    }
    source.rediscover(kDay);
    ASSERT_EQ(source.readers().size(), 2u);
    std::set<std::string> ids;
    for (const auto& [id, agent] : agentsOf(source)) ids.insert(id);
    EXPECT_EQ(ids, (std::set<std::string>{temp.file("desktop/chat_threads.db#shared"), temp.file("server/chat_threads.db#own")}));
}

// MARK: - Monitor

// Through the monitor: every request once, today's sessions, parents, folders, and no live event for calls seeded.
TEST(AlmaMonitor, CountsEveryRequestOnce) {
    TempDir temp;
    ChatDatabase db(temp.file("alma/chat_threads.db"));
    const auto now = kT;
    db.thread("th");
    db.thread("side", R"({"side":{"parent":"th","base":2}})");
    db.op("m1", "th", now - 30'000);
    db.step("m1", 1, now - 26'000, "call_tool", 1000, 40, 4000);
    db.op("sub_1", "th", now - 29'000, "subagent", "claude-haiku-5-5", "anthropic");
    db.step("sub_1", 1, now - 28'000, "call_llm", 500, 10, 1000);
    db.aux("aux_run", now - 28'000, 500, 10, "subagent", "th");
    db.aux("aux_title", now - 25'000, 60, 6);
    db.op("m2", "side", now - 20'000);
    db.step("m2", 1, now - 18'000, "call_llm", 300, 30);
    db.op("m3", "handed", now - 15'000, "chat", "p2:default", "p2");
    db.step("m3", 1, now - 12'000, "call_llm", 90'000, 900);

    RootSettings settings;
    settings.alma = temp.file("alma");
    MonitorConfig config;
    config.locations = SourceLocations::resolve(settings, processEnvironment(), "/nonexistent-home");
    config.enabled = {SourceKind::Alma};
    Monitor monitor(config);
    monitor.start(now, kDay);
    const auto snap = monitor.snapshot(now, kDay);
    EXPECT_EQ(snap.todayRequests, 4) << "not the run's total, not the other agent's turn";
    EXPECT_EQ(snap.todayOutput, 86);
    EXPECT_EQ(snap.todayInput, 1860);
    EXPECT_TRUE(monitor.takeCompletions().empty());
    const auto row = std::find_if(snap.sources.begin(), snap.sources.end(), [](const SourceRow& r) { return r.source == SourceKind::Alma; });
    ASSERT_NE(row, snap.sources.end());
    EXPECT_TRUE(row->available);
    EXPECT_EQ(row->path, temp.file("alma"));
    EXPECT_EQ(row->sessions, 2) << "a side chat counts, a sub-agent does not";
    EXPECT_EQ(monitor.agents().size(), 3u) << "a call without a thread is no agent";
    EXPECT_EQ(monitor.parentOf(db.path() + "#op_sub_1"), db.path() + "#th");
    EXPECT_EQ(monitor.parentOf(db.path() + "#side"), db.path() + "#th");
    EXPECT_EQ(monitor.cwdOf(db.path() + "#op_sub_1"), "/w/atlas");
    EXPECT_TRUE(monitor.agents().at(db.path() + "#op_sub_1").isSubagent);

    db.step("m1", 2, now - 1000, "call_llm", 1100, 20);
    db.usage("m1", "th", now - 900, 2100, 60);
    EXPECT_TRUE(monitor.poll(now, kDay));
    const auto next = monitor.snapshot(now, kDay);
    EXPECT_EQ(next.todayRequests, 5) << "a reply's row repeats its steps";
    EXPECT_EQ(next.todayOutput, 106);
    const auto completions = monitor.takeCompletions();
    ASSERT_EQ(completions.size(), 1u);
    EXPECT_EQ(completions[0].source, SourceKind::Alma);
    EXPECT_EQ(completions[0].output, 20);
}

TEST(AlmaMonitor, ADatabaseWithoutTheTraceTablesIsUnsupported) {
    TempDir temp;
    fs::create_directories(temp.path / "alma");
    sqlite::Connection::open(temp.file("alma/chat_threads.db"), sqlite::OpenMode::ReadWrite)
        .execute("CREATE TABLE usage_records (id TEXT PRIMARY KEY, message_id TEXT NOT NULL)");
    RootSettings settings;
    settings.alma = temp.file("alma");
    MonitorConfig config;
    config.locations = SourceLocations::resolve(settings, processEnvironment(), "/nonexistent-home");
    config.enabled = {SourceKind::Alma};
    Monitor monitor(config);
    monitor.start(kT, kDay);
    const auto snap = monitor.snapshot(kT, kDay);
    EXPECT_EQ(snap.warnings.unsupported, std::vector<SourceKind>{SourceKind::Alma});
    EXPECT_EQ(snap.warnings.unreadableFiles, 0);
    EXPECT_EQ(snap.todayRequests, 0);
}

// The character and the price are the model's: the source has no vendor of its own.
TEST(AlmaMonitor, TheModelGivesTheVendor) {
    EXPECT_EQ(character::vendors::fallback(SourceKind::Alma), std::nullopt);
    pricing::PriceBook prices;
    ParsedResponse r;
    r.model = "claude-opus-5-6";
    r.provider = "anthropic";
    r.tokens.input = 1000;
    r.tokens.output = 100;
    EXPECT_GT(prices.cost(r, "2026-12-29").value_or(0), 0);
}

// MARK: - Traffic

TEST(AlmaTraffic, TheServerIsTheAgent) {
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
    EXPECT_EQ(matchSource(env, process("/opt/alma-server/alma-server", {"alma-server", "--port", "3000"}), {}), SourceKind::Alma);
    EXPECT_EQ(matchSource(env, process("/usr/bin/alma", {"alma"}), {}), std::nullopt) << "the window's own process";
}
