#include <gtest/gtest.h>

#include "agentspeed/alma.hpp"
#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/tz.hpp"
#include "devin_test_support.hpp"
#include "fixture_support.hpp"

using namespace agentspeed;

namespace {

constexpr std::int64_t kDay = 1'798'675'200'000;
const auto folder = fixtures::fixtureDir() / "alma";

void expectCalls(const std::vector<alma::Row>& rows, const json::Value& expected) {
    const auto calls = expected.elements();
    std::size_t i = 0;
    for (const auto& row : rows) {
        if (!row.response) continue;
        ASSERT_LT(i, calls.size());
        const auto& r = *row.response;
        const auto& want = calls[i++];
        SCOPED_TRACE(r.key);
        EXPECT_EQ(r.source, SourceKind::Alma);
        EXPECT_EQ(r.key, *want["key"].string());
        EXPECT_EQ(r.model, fixtures::optString(want["model"]));
        EXPECT_EQ(r.startMs, fixtures::optInt(want["startMs"]));
        EXPECT_EQ(r.endMs, *want["endMs"].truncated());
        EXPECT_FALSE(r.firstMs);
        EXPECT_EQ(r.tokens.input, *want["input"].truncated());
        EXPECT_EQ(r.tokens.cachedInput, *want["cachedInput"].truncated());
        EXPECT_EQ(r.tokens.cacheWriteInput, *want["cacheWriteInput"].truncated());
        EXPECT_EQ(r.tokens.output, *want["output"].truncated());
        EXPECT_EQ(r.tokens.reasoning, *want["reasoning"].truncated());
    }
    EXPECT_EQ(i, calls.size());
}

TEST(Alma, IndependentAppendCursorsAndRestart) {
    fixtures::JsonFile fixture(fixtures::fixtureDir() / "alma-expected.json");
    ASSERT_TRUE(fixture.ok);
    const auto expected = fixture.root();
    const auto since = *expected["sinceMs"].truncated();
    alma::Cursor cursor;
    int index = 0;
    for (const auto& calls : expected["live"].elements()) {
        const auto rows = alma::read((folder / ("state-" + std::to_string(index) + ".db")).string(), since, &cursor);
        expectCalls(rows, calls);
        ASSERT_FALSE(rows.empty());
        EXPECT_EQ(rows.back().running, index < 2);
        ++index;
    }
    const auto path = alma::databasePath(folder.string());
    expectCalls(alma::read(path), expected["history"]);
    expectCalls(alma::read(path, since), expected["restart"]);
}

TEST(Alma, ReadsTheLiveWalAndOnlyEmitsNewCalls) {
    devin_test::TempDir temp;
    const auto path = temp.file("chat_threads.db");
    std::filesystem::copy_file(folder / "state-0.db", path);
    Deduper deduper;
    alma::Source source(path, deduper);
    const auto seed = source.seed(kDay);
    EXPECT_EQ(seed.responses.size(), 7u);
    EXPECT_EQ(source.activeSessionCount(kDay), 1);
    EXPECT_FALSE(std::filesystem::exists(path + "-shm"));
    const auto main = std::find_if(seed.agents.begin(), seed.agents.end(), [](const auto& a) { return a.sessionId == "main"; });
    ASSERT_NE(main, seed.agents.end());
    EXPECT_EQ(main->project, "Atlas");
    EXPECT_EQ(main->phase, Phase::Generating);

    auto writer = sqlite::Connection::open(path, sqlite::OpenMode::ReadWrite);
    writer.execute("PRAGMA wal_autocheckpoint=0");
    writer.execute("INSERT INTO agent_op_trace_steps VALUES ('answer','multi','call_llm',0,2900,'2026-12-31T00:00:04.900Z',100,40,50,10,2)");
    writer.execute("UPDATE agent_op_traces SET status='completed', ended_at='2026-12-31T00:00:04.901Z' WHERE id='multi'");
    const auto update = source.refresh(true);
    ASSERT_EQ(update.responses.size(), 1u);
    EXPECT_EQ(update.responses.front().first.key, "alma:step:answer");
    ASSERT_EQ(update.agents.size(), 1u);
    EXPECT_EQ(update.agents.front().phase, Phase::Idle);
    EXPECT_TRUE(source.refresh(true).responses.empty());
}

TEST(Alma, MonitorResolvesWorkspaceAndParent) {
    MonitorConfig config;
    config.locations.almaRoots = {folder.string()};
    config.enabled = {SourceKind::Alma};
    Monitor monitor(config);
    monitor.start(kDay + 6000, kDay);
    const auto snap = monitor.snapshot(kDay + 6000, kDay);
    const auto row = std::find_if(snap.sources.begin(), snap.sources.end(), [](const SourceRow& r) { return r.source == SourceKind::Alma; });
    ASSERT_NE(row, snap.sources.end());
    EXPECT_TRUE(row->available);
    EXPECT_EQ(monitor.sessionCount(SourceKind::Alma, kDay), 1);
    const auto path = alma::databasePath(folder.string());
    EXPECT_EQ(monitor.parentOf(path + "#child"), path + "#main");
    EXPECT_EQ(monitor.cwdOf(path + "#main"), "/home/test/Atlas");
    EXPECT_EQ(monitor.agents().at(path + "#main").model, "gpt-6.3-astra");
    EXPECT_EQ(monitor.responses().size(), 10u);
}

TEST(Alma, RootsAndHistory) {
    devin_test::TempDir temp;
    EXPECT_EQ(locationListOrder().back(), RootFamily::Alma);
    EXPECT_EQ(*MonitorConfig::allSources().rbegin(), SourceKind::Alma);
    EXPECT_EQ(sourceFromId("alma"), SourceKind::Alma);
    const Environment env = [](const std::string&) -> std::optional<std::string> { return std::nullopt; };
    EXPECT_EQ(SourceLocations::defaultRoot(SourceKind::Alma, env, temp.path.string()), temp.file(".local/share/alma"));
    temp.write(".config/alma/chat_threads.db", "");
    EXPECT_EQ(SourceLocations::defaultRoot(SourceKind::Alma, env, temp.path.string()), temp.file(".config/alma"));

    SourceLocations locations;
    locations.almaRoots = {folder.string()};
    auto store = history::Store::open(temp.file("history/history.sqlite"));
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    const std::set<SourceKind> only{SourceKind::Alma};
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").sessionsAnalyzed, 3);
    const auto days = analyzer.days(&only);
    ASSERT_EQ(days.size(), 2u);
    EXPECT_EQ(days.front().totals.requests, 2);
    EXPECT_EQ(days.back().totals.requests, 10);
    EXPECT_EQ(days.back().totals.output, 260);
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").sessionsAnalyzed, 0);
}

}  // namespace
