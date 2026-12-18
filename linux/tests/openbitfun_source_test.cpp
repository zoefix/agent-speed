#include <gtest/gtest.h>

#include <algorithm>
#include <iterator>
#include <set>

#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/openbitfun_ledger.hpp"
#include "agentspeed/openbitfun_source.hpp"
#include "agentspeed/perf.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/tz.hpp"
#include "openbitfun_test_support.hpp"

// OpenBitFun's rules on small folders (METRICS 2.1, 4.21): roots and editing, file names, documents, the live source and
// the monitor, and the history east of UTC.
using namespace agentspeed;
using namespace openbitfun_test;

namespace {

constexpr std::int64_t kDay = 1795132800000;  // 2026-11-20T00:00:00Z

std::optional<openbitfun::LedgerDocument> parse(const std::string& text) { return openbitfun::parseLedger(text); }

}  // namespace

// MARK: - Roots and editing

TEST(OpenBitFunRoots, TheSourceAndItsListComeAfterCodeBuddyCode) {
    const auto& order = locationListOrder();
    EXPECT_EQ(order.size(), 23u);
    EXPECT_EQ(*std::next(order.rbegin(), 2), RootFamily::OpenBitFun);
    EXPECT_EQ(listName(RootFamily::OpenBitFun), "openbitfun");
    EXPECT_EQ(listNamed("openbitfun"), RootFamily::OpenBitFun);
    EXPECT_EQ(familyOf(SourceKind::OpenBitFun), RootFamily::OpenBitFun);
    EXPECT_EQ(sourceId(SourceKind::OpenBitFun), "openbitfun");
    EXPECT_EQ(sourceFromId("openbitfun"), SourceKind::OpenBitFun);
    EXPECT_EQ(*std::next(MonitorConfig::allSources().rbegin(), 2), SourceKind::OpenBitFun) << "before Command Code in the source order";
    EXPECT_EQ(MonitorConfig::allSources().size(), 24u);
    EXPECT_TRUE(perf::recordsLatency(SourceKind::OpenBitFun)) << "exact timing gives firstMs (METRICS 6.9)";
    EXPECT_FALSE(automaticIsWiderThanDefault(RootFamily::OpenBitFun));
    EXPECT_FALSE(acceptsDatabaseFile(RootFamily::OpenBitFun));

    LocationLists lists;
    lists.set(RootFamily::OpenBitFun, {DataLocation::automaticEntry(), DataLocation::at("/srv/obf")});
    const auto document = lists.document();
    EXPECT_NE(document.find(R"("openbitfun":[{"automatic":true},{"path":"/srv/obf"}])"), std::string::npos) << document;
    EXPECT_EQ(LocationLists::fromDocument(document), lists);
}

TEST(OpenBitFunRoots, TheAutomaticEntryIsTheLedgerAndTheHome) {
    const auto environment = environmentOf({{"XDG_CONFIG_HOME", "/cfg"}, {"OPENBITFUN_HOME", "/obf"}});
    EXPECT_EQ(SourceLocations::defaultRoot(SourceKind::OpenBitFun, environment, "/h"), "/cfg/openbitfun/data/token_usage/records");
    EXPECT_EQ(defaultLocations(RootFamily::OpenBitFun, environment, "/h"),
              (std::vector<std::string>{"/cfg/openbitfun/data/token_usage/records", "/obf"}));
    EXPECT_EQ(automaticShown(RootFamily::OpenBitFun, environment, "/h"), defaultLocations(RootFamily::OpenBitFun, environment, "/h"));
    const auto l = SourceLocations::resolve(LocationLists(), environment, "/h");
    EXPECT_EQ(l.openBitFunRoots, (std::vector<openbitfun::Root>{openbitfun::Root::ledger("/cfg/openbitfun/data/token_usage/records"),
                                                                 openbitfun::Root::home("/obf")}));
    LocationLists user;
    user.set(RootFamily::OpenBitFun, {DataLocation::at("/srv/obf")});
    EXPECT_FALSE(l.readsSame(SourceLocations::resolve(user, environment, "/h")));
    EXPECT_EQ(SourceLocations::resolve(user, environment, "/h").openBitFunRoots, std::vector<openbitfun::Root>{openbitfun::Root::location("/srv/obf")});
}

// METRICS 2.1 Editing: the user data folder and its `data/token_usage` folder name the automatic ledger; the home is the
// automatic entry's second root, not the default location.
TEST(OpenBitFunRoots, SameLocationsAndTheAutomaticEntry) {
    TempDir temp;
    fs::create_directories(temp.file("cfg/openbitfun/data/token_usage/records"));
    fs::create_directories(temp.file("home/.openbitfun/projects"));
    const auto environment = environmentOf({{"XDG_CONFIG_HOME", temp.file("cfg")}});
    const auto home = temp.file("home");
    const auto automatic = automaticKeys(RootFamily::OpenBitFun, LocationLists(), environment, home);
    EXPECT_EQ(automatic.keys, (std::vector<std::string>{temp.file("cfg/openbitfun/data/token_usage/records"), temp.file("home/.openbitfun")}));
    LocationLists lists;
    EXPECT_EQ(lists.add(temp.file("cfg/openbitfun"), RootFamily::OpenBitFun, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(temp.file("cfg/openbitfun/data/token_usage"), RootFamily::OpenBitFun, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(temp.file("home/.openbitfun"), RootFamily::OpenBitFun, automatic), AddOutcome::AlreadyAutomatic);

    fs::create_directories(temp.file("elsewhere/projects"));
    lists.set(RootFamily::OpenBitFun, {DataLocation::at(temp.file("elsewhere"))});
    EXPECT_EQ(lists.add(temp.file("home/.openbitfun"), RootFamily::OpenBitFun, automatic), AddOutcome::Added) << "the home is not the default";
    EXPECT_EQ(lists.add(temp.file("cfg/openbitfun/data/token_usage"), RootFamily::OpenBitFun, automatic), AddOutcome::RestoredAutomatic);
    EXPECT_EQ(lists[RootFamily::OpenBitFun], (LocationList{DataLocation::automaticEntry(), DataLocation::at(temp.file("elsewhere")),
                                                           DataLocation::at(temp.file("home/.openbitfun"))}));

    // A folder that is also a home keeps its own key: its `data/token_usage` folder names only the ledger.
    fs::create_directories(temp.file("both/data/token_usage/records"));
    fs::create_directories(temp.file("both/projects"));
    LocationLists other;
    const AutomaticKeys none;
    EXPECT_EQ(other.add(temp.file("both"), RootFamily::OpenBitFun, none), AddOutcome::Added);
    EXPECT_EQ(other.add(temp.file("both/data/token_usage"), RootFamily::OpenBitFun, none), AddOutcome::Added);
    EXPECT_EQ(other.add(temp.file("both/data/token_usage/records"), RootFamily::OpenBitFun, none), AddOutcome::AlreadyListed)
        << "the ledger the token_usage folder names";
    // Without a ledger yet, a user data folder is itself.
    EXPECT_EQ(locationKey(temp.file("new/openbitfun"), RootFamily::OpenBitFun), temp.file("new/openbitfun"));

    // Settings: the automatic entry names both folders; a user location is there when it names a ledger or a home.
    const auto entry = locationEntry(RootFamily::OpenBitFun, DataLocation::automaticEntry(), environment, home);
    ASSERT_EQ(entry.shown.size(), 2u);
    EXPECT_TRUE(entry.shown[0].second && entry.shown[1].second && entry.exists);
    EXPECT_TRUE(isReadableLocation(RootFamily::OpenBitFun, temp.file("cfg/openbitfun")));
    EXPECT_TRUE(isReadableLocation(RootFamily::OpenBitFun, temp.file("both")));
    EXPECT_FALSE(isReadableLocation(RootFamily::OpenBitFun, temp.file("cfg"))) << "a folder that is neither reads nothing";
    EXPECT_FALSE(locationEntry(RootFamily::OpenBitFun, DataLocation::at(temp.file("cfg")), environment, home).exists);
}

// MARK: - Files and documents

TEST(OpenBitFunFiles, OnlyDateNamedLedgerFilesAreRead) {
    TempDir temp;
    for (const char* name : {"records/2026-11-21.json", "records/model-attempts/2026-11-21.json", "records/model-attempts/2026-11-20.json",
                             "records/.2026-11-21.json.42.1.0.tmp", "records/2026-11-21.json.lock", "records/model_stats.json",
                             "records/2026-11-2.json", "records/2026-1x-21.json", "records/2026-11-21.JSON"}) {
        temp.write(name, R"({"records":[]})");
    }
    fs::create_directory_symlink(temp.file("records"), temp.file("records/2026-11-22.json"));
    const auto dates = openbitfun::ledgerDates(temp.file("records"));
    ASSERT_EQ(dates.size(), 2u);
    EXPECT_EQ(dates[0].date, "2026-11-20");
    EXPECT_EQ(dates[1].paths, (std::vector<std::string>{temp.file("records/model-attempts/2026-11-21.json"), temp.file("records/2026-11-21.json")}))
        << "the record file before the projection";
    EXPECT_FALSE(openbitfun::readWhole(temp.file("records/2026-11-21.json.lock"), 100)) << "lock files are never opened";
    EXPECT_FALSE(openbitfun::readWhole(temp.file("records/2026-11-21.json"), 4)) << "a file over the limit is not read";
    EXPECT_EQ(openbitfun::readWhole(temp.file("records/2026-11-21.json"), 15), std::optional<std::string>(R"({"records":[]})"));
}

TEST(OpenBitFunFiles, TurnFilesAreSearchedFromTheHighestNumberDown) {
    EXPECT_EQ(openbitfun::turnFilesDescending({"turn-0000.json", "turn-12.json", "turn-10000.json", "turn-9999.json", "turn-0001.json",
                                               "turn-00012.json", "turn-0012.json", "notes.json"}),
              (std::vector<std::string>{"turn-10000.json", "turn-9999.json", "turn-0012.json", "turn-00012.json", "turn-0001.json", "turn-0000.json"}));
}

TEST(OpenBitFunFiles, LedgerDocumentsKeepOnlyTheListedFields) {
    const auto withContext = record("s1", "t1", "r1", 1, "2026-11-21T10:00:00.000Z", 100, 20);
    const auto legacy = [](const std::string& session, int input, int output) {
        return R"({"session_id":")" + session + R"(","input_tokens":)" + std::to_string(input) + R"(,"output_tokens":)" + std::to_string(output) +
               R"(,"timestamp":"2026-11-21T10:00:00.000Z","effective_model_name":"  glm-4.5  "})";
    };
    const auto document = parse(R"({"version":1,"records":[)" + withContext + R"(,5,{"session_id":" "},)" + legacy("s2", 0, 0) + "," +
                                legacy("s3", 10, 1) + "]}");
    ASSERT_TRUE(document);
    EXPECT_EQ(document->malformed, 2);
    EXPECT_EQ(document->sessionIds, (std::vector<std::string>{"s1", "s2", "s3"}));
    ASSERT_EQ(document->records.size(), 3u);
    EXPECT_EQ(document->records[0].key, "openbitfun:r1:attempt:1");
    EXPECT_EQ(document->records[1].key, "openbitfun:s2@2026-11-21T10:00:00.000Z");
    const auto& first = document->records[0];
    EXPECT_TRUE(first.hasContext && first.completed);
    EXPECT_EQ(first.attemptIndex, 1);
    EXPECT_EQ(first.model, "glm-4.6");
    EXPECT_EQ(first.rawInput, 100);
    EXPECT_FALSE(first.empty);
    EXPECT_TRUE(document->records[1].empty) << "input and output both 0";
    EXPECT_FALSE(document->records[2].hasContext);
    EXPECT_EQ(document->records[2].model, "glm-4.5");

    EXPECT_FALSE(parse(R"({"records":[)" + withContext + R"(],"records":{}})")) << "the last `records` wins";
    EXPECT_FALSE(parse(R"({"records":[)" + withContext)) << "a write in progress";
    EXPECT_FALSE(parse("[]"));
}

TEST(OpenBitFunFiles, TokensFollowTheLedgerRules) {
    const auto document = parse(
        R"({"records":[{"session_id":"s1","input_tokens":100,"output_tokens":20,"cached_tokens":90,"cache_write_tokens":50,)"
        R"("timestamp":"2026-11-21T10:00:00Z","token_details":{"reasoningTokenCount":99,"openbitfunModelRequest":{"version":1.0,)"
        R"("attemptId":"a","startedAt":"2026-11-21T10:00:00Z","usageKnown":false}}},)"
        R"({"session_id":"s2","input_tokens":5,"output_tokens":1,"timestamp":"2026-11-21T10:00:00Z","token_details":)"
        R"({"openbitfunModelRequest":{"version":2,"attemptId":"b","startedAt":"2026-11-21T10:00:00Z"}}}]})");
    ASSERT_TRUE(document);
    ASSERT_EQ(document->records.size(), 2u);
    const auto& r = document->records[0];
    EXPECT_EQ(r.tokens, (TokenCounts{100, 90, 10, 20, 20, 0}));
    EXPECT_EQ(r.key, "openbitfun:a");
    EXPECT_TRUE(r.empty) << "usageKnown false emits nothing";
    EXPECT_FALSE(document->records[1].hasContext) << "another version is no context";
    EXPECT_EQ(document->records[1].key, "openbitfun:s2@2026-11-21T10:00:00Z");
}

TEST(OpenBitFunFiles, MetadataKeepsOnlyTheListedFields) {
    const auto m = openbitfun::parseMetadata(
        R"({"sessionId":"s1","sessionName":"secret","sessionKind":"standard","relationship":{"kind":"subagent","parentSessionId":"p1"},)"
        R"("workspacePath":"/w/app","lastActiveAt":12.9,"lastTurn":{"turnId":"t1","status":"inprogress"},)"
        R"("currentContextUsage":{"turnId":"t1","inputTokens":5,"outputTokens":2.0,"timestamp":30,"source":"model_request"}})");
    ASSERT_TRUE(m);
    EXPECT_EQ(m->sessionId, "s1");
    EXPECT_TRUE(m->subagent);
    EXPECT_EQ(m->parentSessionId, "p1");
    EXPECT_EQ(m->workspacePath, "/w/app");
    EXPECT_EQ(m->lastActiveAt, 12);
    EXPECT_TRUE(m->lastTurn.inProgress && m->lastTurn.turnId.is("t1"));
    ASSERT_TRUE(m->usage);
    EXPECT_EQ(m->usage->inputTokens, 5);
    EXPECT_FALSE(m->usage->outputTokens) << "a float is no integer";
    EXPECT_EQ(m->usage->timestamp, 30);
    EXPECT_FALSE(openbitfun::parseMetadata(R"({"sessionId":)"));
}

// MARK: - The live source

// The 1-second check reads a ledger file written again and a tracked session whose metadata changed; exact timing
// replaces the usage time.
TEST(OpenBitFunSource, TheOneSecondCheckReadsNewRecordsAndBetterTimes) {
    TempDir temp;
    const auto start = kDay + 10 * 3'600'000;
    const auto session = "home/projects/k/sessions/s1";
    writeFile(temp, std::string(session) + "/metadata.json", metadata("s1", "t1", "inprogress", start), start + 10);
    writeFile(temp, std::string(session) + "/turns/turn-0000.json", R"({"turnId":"t1","startTime":)" + std::to_string(start) + "}", start + 10);
    const auto ledgerFile = "user/data/token_usage/records/model-attempts/2026-11-20.json";
    writeFile(temp, ledgerFile, ledger({record("s1", "t1", "r1", 1, "2026-11-20T10:00:01.000Z", 1000, 300)}), start + 20);
    openbitfun::Source source({openbitfun::Root::location(temp.file("user")), openbitfun::Root::location(temp.file("home"))});
    EXPECT_TRUE(source.available());
    const auto seeded = source.seed(start + 2000, kDay);
    EXPECT_TRUE(seeded.responses.empty()) << "the record waits: its turn runs";
    ASSERT_TRUE(seeded.agents.contains(temp.file(session)));
    EXPECT_EQ(seeded.agents.at(temp.file(session)).phase, Phase::Generating);
    EXPECT_EQ(seeded.agents.at(temp.file(session)).cwdPath, "/w/live");

    // The turn ends with its round's timing; the metadata says so.
    const auto now = start + 60'000;
    writeFile(temp, std::string(session) + "/turns/turn-0000.json", turnWithRound("t1", "r1", start + 1000, 600, 600, 4000), now - 100);
    writeFile(temp, std::string(session) + "/metadata.json", metadata("s1", "t1", "completed", now - 90), now - 90);
    auto update = source.refresh(now);
    ASSERT_EQ(update.responses.size(), 1u);
    EXPECT_TRUE(update.responses[0].completion);
    EXPECT_FALSE(update.responses[0].seeded);
    EXPECT_EQ(update.responses[0].response.startMs, start + 1000);
    EXPECT_EQ(update.responses[0].response.firstMs, start + 1600);
    EXPECT_EQ(update.responses[0].response.endMs, start + 5000);
    EXPECT_EQ(update.agents.at(temp.file(session)).phase, Phase::Idle);

    // A new record in the same file: read again whole, only the new key is emitted (untimed: its round is unknown).
    writeFile(temp, ledgerFile,
              ledger({record("s1", "t1", "r1", 1, "2026-11-20T10:00:01.000Z", 1000, 300), record("s1", "t2", "r2", 1, "2026-11-20T10:00:50.000Z", 50, 5)}),
              now + 500);
    update = source.refresh(now + 1000);
    ASSERT_EQ(update.responses.size(), 1u);
    EXPECT_EQ(update.responses[0].response.key, "openbitfun:r2:attempt:1");
    EXPECT_FALSE(update.responses[0].response.startMs);
    EXPECT_TRUE(source.refresh(now + 2000).responses.empty());
    EXPECT_EQ(source.reader().pendingCount(), 0u) << "both records are settled: only their keys are kept";
    EXPECT_EQ(source.reader().settledCount(), 2u);
    EXPECT_EQ(source.activeSessionCount(kDay), 1);
    EXPECT_EQ(source.cwdOf(temp.file(session)), "/w/live");
}

// A record that names a session whose folder appeared since the last rediscovery is looked up at once.
TEST(OpenBitFunSource, ANewSessionFolderIsFoundBeforeTheNextRediscovery) {
    TempDir temp;
    const auto now = kDay + 12 * 3'600'000;
    fs::create_directories(temp.file("home/projects"));
    fs::create_directories(temp.file("user/data/token_usage/records"));
    openbitfun::Source source({openbitfun::Root::location(temp.file("user")), openbitfun::Root::location(temp.file("home"))});
    source.seed(now, kDay);
    writeFile(temp, "home/projects/k/sessions/s9/metadata.json", metadata("s9", "t9", "completed", now), now);
    writeFile(temp, "user/data/token_usage/records/2026-11-20.json", ledger({record("s9", "t9", "r9", 1, "2026-11-20T11:59:00.000Z", 10, 2)}), now);
    const auto update = source.refresh(now + 1000);
    ASSERT_EQ(update.responses.size(), 1u);
    EXPECT_EQ(update.responses[0].response.agentId, temp.file("home/projects/k/sessions/s9"));
    EXPECT_EQ(source.reader().agentIds(), std::vector<std::string>{temp.file("home/projects/k/sessions/s9")});
}

// METRICS 4.21 Folders: below a ledger or a home, linked folders are never followed (the roots themselves may be links).
TEST(OpenBitFunSource, LinkedFoldersBelowTheRootsAreNotFollowed) {
    TempDir temp;
    const auto now = kDay + 12 * 3'600'000;
    writeFile(temp, "real/model-attempts/2026-11-20.json", ledger({record("s1", "t1", "r1", 1, "2026-11-20T11:00:00.000Z", 10, 2)}), now);
    writeFile(temp, "real/sessions/s1/metadata.json", metadata("s1", "t1", "completed", now), now);
    writeFile(temp, "real/sessions/s1/turns/turn-0000.json", turnWithRound("t1", "r1", now, 500, 500, 2000), now);
    writeFile(temp, "real/2026-11-21.json", ledger({record("s2", "t2", "r2", 1, "2026-11-20T11:30:00.000Z", 20, 3)}), now);
    fs::create_directories(temp.file("user/data/token_usage/records"));
    fs::create_directory_symlink(temp.file("real/model-attempts"), temp.file("user/data/token_usage/records/model-attempts"));
    fs::create_directories(temp.file("home/projects/k"));
    fs::create_directory_symlink(temp.file("real/sessions"), temp.file("home/projects/k/sessions"));
    fs::create_directories(temp.file("home2/projects/k/sessions/s1"));
    fs::copy_file(temp.file("real/sessions/s1/metadata.json"), temp.file("home2/projects/k/sessions/s1/metadata.json"));
    fs::create_directory_symlink(temp.file("real/sessions/s1/turns"), temp.file("home2/projects/k/sessions/s1/turns"));
    // The ledger root itself is a link: it is read.
    fs::create_directory_symlink(temp.file("real"), temp.file("linked"));

    openbitfun::Reader reader({openbitfun::Root::location(temp.file("user")), openbitfun::Root::location(temp.file("home")),
                               openbitfun::Root::ledger(temp.file("linked"))});
    reader.complete();
    std::vector<std::string> keys;
    for (const auto& e : reader.emitted()) keys.push_back(e.response.key);
    EXPECT_EQ(keys, (std::vector<std::string>{"openbitfun:r1:attempt:1", "openbitfun:r2:attempt:1"}))
        << "the linked model-attempts folder is read only through the linked root";
    EXPECT_EQ(reader.emitted()[0].response.agentId, temp.file("linked") + "#s1") << "a linked sessions folder holds no session";

    openbitfun::Reader second({openbitfun::Root::ledger(temp.file("linked")), openbitfun::Root::location(temp.file("home2"))});
    second.complete();
    ASSERT_FALSE(second.emitted().empty());
    EXPECT_EQ(second.emitted()[0].response.agentId, temp.file("home2/projects/k/sessions/s1"));
    EXPECT_FALSE(second.emitted()[0].response.startMs) << "a linked turns folder has no turns";
}

// MARK: - The monitor

// The startup scenario through the monitor: the source row, today's sessions, the warnings, parents and working folders.
TEST(OpenBitFunMonitor, TheStartupScenarioReachesTheEngine) {
    TempDir temp;
    fixtures::JsonFile expected(fixtures::fixtureDir() / "openbitfun-expected.json");
    ASSERT_TRUE(expected.ok);
    copyFixtures(temp, expected.root());
    const auto s = expected.root()["scenarios"]["startup"];
    const auto home = temp.file("openbitfun/home");
    MonitorConfig config;
    config.locations = SourceLocations::resolve(LocationLists(), environmentOf({{"XDG_CONFIG_HOME", home + "/Library/Application Support"}}), home);
    config.enabled = {SourceKind::OpenBitFun};
    Monitor monitor(config);
    const auto todayStart = *s["todayStartMs"].truncated(), now = *s["nowMs"].truncated();
    monitor.start(now, todayStart);
    EXPECT_EQ(monitor.sessionCount(SourceKind::OpenBitFun, todayStart), *s["sessionCount"].truncated());
    const auto states = monitor.sourceStates(todayStart);
    ASSERT_EQ(states.size(), 1u);
    EXPECT_TRUE(states[0].available);
    const auto warnings = monitor.warnings();
    EXPECT_EQ(warnings.malformedLines, 4);
    EXPECT_EQ(warnings.unreadableFiles, 1);
    const auto snap = monitor.snapshot(now, todayStart);
    const auto row = std::find_if(snap.sources.begin(), snap.sources.end(), [](const SourceRow& r) { return r.source == SourceKind::OpenBitFun; });
    ASSERT_NE(row, snap.sources.end());
    EXPECT_EQ(row->path, home + "/Library/Application Support/openbitfun/data/token_usage/records");
    EXPECT_EQ(row->sessions, *s["sessionCount"].truncated());

    std::set<std::string> keys, wantKeys;
    for (const auto& r : monitor.responses()) keys.insert(r.key);
    for (const auto& [id, agent] : s["agents"].members()) {
        for (const auto& r : agent["responses"].elements()) wantKeys.insert(*r["key"].string());
    }
    EXPECT_EQ(keys, wantKeys);
    const auto obf = temp.file("openbitfun/home/.openbitfun/projects/");
    const auto subagent = obf + "1fdd885ea3c45ab7bf35e7d7/sessions/3b1f0001-0007-4007-8001-538454127b07";
    EXPECT_EQ(monitor.parentOf(subagent), obf + "1fdd885ea3c45ab7bf35e7d7/sessions/3b1f0001-0001-4001-8001-9e3779b97f4b");
    ASSERT_TRUE(monitor.agents().contains(subagent));
    EXPECT_TRUE(monitor.agents().at(subagent).isSubagent);
    EXPECT_EQ(monitor.cwdOf(obf + "d5ceb884dea1fbd03a3edba7/sessions/3b1f0001-0003-4003-8001-daa66d2c7ddf"), "C:\\Users\\dev\\work\\ledger");
    EXPECT_EQ(monitor.agents().at(obf + "d5ceb884dea1fbd03a3edba7/sessions/3b1f0001-0003-4003-8001-daa66d2c7ddf").project, "ledger");
    EXPECT_FALSE(monitor.poll(now + 1000, todayStart)) << "nothing changed";
}

// MARK: - History

// METRICS 4.21 History: east of UTC a local day spans two ledger dates; the session counts once that day, also when one
// of the dates is read again.
TEST(OpenBitFunHistory, ASessionCountsOnceADayAcrossLedgerDates) {
    TempDir temp;
    const auto zone = TimeZone::load("Asia/Taipei");
    ASSERT_TRUE(zone) << "tzdata is needed";
    const auto records = std::string("user/data/token_usage/records/model-attempts/");
    // 2026-11-20 23:30 and 2026-11-21 01:00 UTC are both 2026-11-21 in Taipei (UTC+8).
    writeFile(temp, records + "2026-11-20.json", ledger({record("s1", "t1", "r1", 1, "2026-11-20T23:30:00.000Z", 1000, 100)}), kDay);
    writeFile(temp, records + "2026-11-21.json", ledger({record("s1", "t2", "r2", 1, "2026-11-21T01:00:00.000Z", 2000, 200)}), kDay);
    writeFile(temp, "home/projects/k/sessions/s1/metadata.json", metadata("s1", "t2", "completed", kDay), kDay);
    writeFile(temp, "home/projects/k/sessions/s2/metadata.json", metadata("s2", "t3", "completed", kDay), kDay);
    LocationLists lists;
    lists.set(RootFamily::OpenBitFun, {DataLocation::at(temp.file("user")), DataLocation::at(temp.file("home"))});
    const auto locations = SourceLocations::resolve(lists, environmentOf({}), "/nonexistent-home");
    fs::create_directories(temp.file("store"));
    auto store = history::Store::open(temp.file("store/history.sqlite"));
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    const std::set<SourceKind> only{SourceKind::OpenBitFun};
    const auto dayOf = [&](const std::string& label) {
        const auto days = analyzer.days(&only);
        const auto it = std::find_if(days.begin(), days.end(), [&](const auto& d) { return d.key.day == label; });
        return it == days.end() ? history::DayAggregate{} : it->totals;
    };
    EXPECT_EQ(analyzer.run(locations, only, zone, "Asia/Taipei").filesAnalyzed, 2);
    EXPECT_EQ(dayOf("2026-11-21").requests, 2);
    EXPECT_EQ(dayOf("2026-11-21").agents, 1) << "one session across two ledger dates";
    EXPECT_EQ(analyzer.days(&only).size(), 1u);

    // A second session's record in one date: that date is read again, the other is kept.
    writeFile(temp, records + "2026-11-21.json",
              ledger({record("s1", "t2", "r2", 1, "2026-11-21T01:00:00.000Z", 2000, 200), record("s2", "t3", "r3", 1, "2026-11-21T02:00:00.000Z", 10, 1)}),
              kDay + 1000);
    EXPECT_EQ(analyzer.run(locations, only, zone, "Asia/Taipei").filesAnalyzed, 1);
    EXPECT_EQ(dayOf("2026-11-21").requests, 3);
    EXPECT_EQ(dayOf("2026-11-21").agents, 2);

    // Read back from the store, as at the next launch.
    history::Analyzer again(*store, std::make_shared<pricing::PriceBook>());
    const auto days = again.days(&only);
    ASSERT_EQ(days.size(), 1u);
    EXPECT_EQ(days[0].totals.agents, 2);
    EXPECT_EQ(again.run(locations, only, zone, "Asia/Taipei").filesAnalyzed, 0);
}
