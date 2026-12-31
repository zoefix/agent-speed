#include <gtest/gtest.h>

#include <fcntl.h>
#include <sys/stat.h>

#include <algorithm>
#include <ctime>
#include <fstream>
#include <map>
#include <set>
#include <tuple>

#include "agentspeed/alma_history.hpp"
#include "agentspeed/alma_source.hpp"
#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/parents.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/tz.hpp"
#include "alma_test_support.hpp"
#include "fixture_support.hpp"

// The shared Alma fixtures (spec/fixtures/alma, alma-expected.json, METRICS 4.25) through the roots, the live source and
// the history, like alma_reference.py.
using namespace agentspeed;
namespace fs = std::filesystem;

namespace {

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

void setMtime(const std::string& path, std::int64_t seconds) {
    struct timespec times[2];
    times[0].tv_sec = times[1].tv_sec = static_cast<time_t>(seconds);
    times[0].tv_nsec = times[1].tv_nsec = 0;
    ::utimensat(AT_FDCWD, path.c_str(), times, 0);
}

// `spec/tools/alma_reference.py` lists responses by end, then key.
std::vector<ParsedResponse> ordered(std::vector<ParsedResponse> responses) {
    std::sort(responses.begin(), responses.end(),
              [](const ParsedResponse& a, const ParsedResponse& b) { return std::tie(a.endMs, a.key) < std::tie(b.endMs, b.key); });
    return responses;
}

class AlmaFixture : public ::testing::Test {
protected:
    void SetUp() override {
        fs::copy(fixtures::fixtureDir() / "alma", temp_.path / "alma", fs::copy_options::recursive);
        fs::create_directories(temp_.path / "store");
        ASSERT_TRUE(expected_.ok);
    }

    std::string pathOf(const std::string& relative) const { return temp_.file(relative); }
    std::string relative(const std::string& path) const { return fs::path(path).lexically_relative(temp_.path).string(); }
    std::string agentRelative(const std::string& agentId) const {
        const auto hash = agentId.rfind('#');
        return relative(agentId.substr(0, hash)) + agentId.substr(hash);
    }
    SourceLocations locationsOf(const std::vector<std::string>& folders) const {
        LocationList list;
        for (const auto& folder : folders) list.push_back(DataLocation::at(pathOf(folder)));
        LocationLists lists;
        lists.set(RootFamily::Alma, list);
        return SourceLocations::resolve(lists, environmentOf({}), "/nonexistent-home");
    }
    static std::vector<std::string> strings(const json::Value& list) {
        std::vector<std::string> out;
        for (const auto& item : list.elements()) out.push_back(*item.string());
        return out;
    }
    // One state of a database written over it in place, so it stays the same file.
    void write(const std::string& state, const std::string& database, std::int64_t second) const {
        const auto bytes = fixtures::readText(pathOf(state));
        std::ofstream(pathOf(database), std::ios::binary | std::ios::trunc) << bytes;
        setMtime(pathOf(database), 1'800'000'000 + second);
    }

    void expectResponses(const std::vector<ParsedResponse>& got, const json::Value& want) const {
        const auto wanted = want.elements();
        ASSERT_EQ(got.size(), wanted.size());
        for (std::size_t i = 0; i < got.size(); ++i) {
            const auto& r = got[i];
            const auto& w = wanted[i];
            SCOPED_TRACE(r.key);
            EXPECT_EQ(r.key, *w["key"].string());
            EXPECT_EQ(r.source, SourceKind::Alma);
            EXPECT_EQ(agentRelative(r.agentId), *w["agentId"].string());
            EXPECT_EQ(r.startMs, fixtures::optInt(w["startMs"]));
            EXPECT_EQ(r.endMs, *w["endMs"].truncated());
            EXPECT_EQ(r.firstMs, fixtures::optInt(w["firstMs"]));
            EXPECT_EQ(r.tokens.input, *w["input"].truncated());
            EXPECT_EQ(r.tokens.cachedInput, *w["cachedInput"].truncated());
            EXPECT_EQ(r.tokens.cacheWriteInput, *w["cacheWriteInput"].truncated());
            EXPECT_EQ(r.tokens.cacheWrite1hInput, *w["cacheWrite1hInput"].truncated());
            EXPECT_EQ(r.tokens.output, *w["output"].truncated());
            EXPECT_EQ(r.tokens.reasoning, *w["reasoning"].truncated());
            EXPECT_EQ(r.model, fixtures::optString(w["model"]));
            EXPECT_EQ(r.provider, fixtures::optString(w["provider"]));
            EXPECT_EQ(r.final, w["final"].isTrue());
            EXPECT_EQ(r.fast, w["fast"].isTrue());
            EXPECT_EQ(r.requestCount, *w["requestCount"].truncated());
            EXPECT_EQ(r.modes, ExecutionModes{});
        }
    }

    // Every agent's view, and the calls of no tracked agent.
    void expectSource(const alma::Source& source, const std::map<std::string, ParsedResponse>& latest, const json::Value& want) const {
        std::vector<AgentLink> links;
        std::map<std::string, alma::Agent> states;
        std::map<std::string, std::vector<ParsedResponse>> calls;
        for (const auto& agent : source.agents()) {
            states[agentRelative(agent.id)] = agent;
            links.push_back({agent.id, LinkKind::AlmaAgent, agent.id, agent.parentAgentId, std::nullopt, 0});
        }
        std::vector<ParsedResponse> others;
        for (const auto& [key, response] : latest) {
            const auto agent = agentRelative(response.agentId);
            (states.contains(agent) ? calls[agent] : others).push_back(response);
        }
        const auto parents = parent_links::resolve(links);
        std::set<std::string> wantAgents, gotAgents;
        for (const auto& [name, agent] : want["agents"].members()) wantAgents.insert(name);
        for (const auto& [name, state] : states) gotAgents.insert(name);
        EXPECT_EQ(gotAgents, wantAgents);
        for (const auto& [name, w] : want["agents"].members()) {
            SCOPED_TRACE(name);
            ASSERT_TRUE(states.contains(name));
            const auto& state = states[name];
            EXPECT_EQ(state.project, *w["project"].string());
            EXPECT_EQ(state.cwdPath, fixtures::optString(w["cwdPath"]));
            EXPECT_EQ(source.cwdOf(state.id), state.cwdPath);
            EXPECT_EQ(state.model, fixtures::optString(w["model"]));
            EXPECT_EQ(state.isSubagent, w["isSubagent"].isTrue());
            const auto parent = parents.find(state.id);
            EXPECT_EQ(parent == parents.end() ? std::nullopt : std::optional<std::string>(agentRelative(parent->second)),
                      fixtures::optString(w["parentId"]));
            EXPECT_EQ(phaseId(state.phase), *w["phase"].string());
            EXPECT_EQ(state.inFlightStartMs, fixtures::optInt(w["inFlightStartMs"]));
            EXPECT_EQ(state.lastLineMs, fixtures::optInt(w["lastLineMs"]));
            EXPECT_EQ(state.malformedRows, *w["malformedLines"].truncated());
            expectResponses(ordered(calls[name]), w["responses"]);
        }
        SCOPED_TRACE("others");
        expectResponses(ordered(others), want["others"]);
    }

    devin_test::TempDir temp_;
    fixtures::JsonFile expected_{fixtures::fixtureDir() / "alma-expected.json"};
};

}  // namespace

TEST_F(AlmaFixture, TheAutomaticFoldersAndTheModels) {
    int cases = 0;
    for (const auto& c : expected_.root()["automatic"].elements()) {
        if (!c["platform"].equals("linux")) continue;
        ++cases;
        std::map<std::string, std::string> env;
        for (const auto& [name, value] : c["env"].members()) env[name] = *value.string();
        EXPECT_EQ(alma::automaticFolders(environmentOf(env), *c["home"].string()), strings(c["folders"]));
    }
    EXPECT_GE(cases, 4);
    for (const auto& [raw, want] : expected_.root()["models"].members()) {
        SCOPED_TRACE(raw);
        const auto [model, provider] = alma::splitModel(raw);
        EXPECT_EQ(model, fixtures::optString(want.at(0)));
        EXPECT_EQ(provider, fixtures::optString(want.at(1)));
    }
    EXPECT_EQ(alma::splitModel(std::nullopt).first, std::nullopt);
}

TEST_F(AlmaFixture, TheLiveSourceReadsEveryScenario) {
    for (const auto& [name, s] : expected_.root()["scenarios"].members()) {
        SCOPED_TRACE(name);
        const auto locations = locationsOf(strings(s["locations"]));
        std::vector<std::string> databases;
        for (const auto& path : alma::databases(locations.almaRoots)) databases.push_back(relative(path));
        EXPECT_EQ(databases, strings(s["databases"]));

        Deduper deduper;
        alma::Source source(locations.almaRoots, deduper);
        std::map<std::string, ParsedResponse> latest;
        for (const auto& update : source.seed(*s["sinceMs"].truncated() + alma::Reader::kStartupWindowMs)) {
            // An unsupported database's read changes nothing.
            EXPECT_TRUE(update.seeded || !update.changed());
            for (const auto& [response, completion] : update.responses) {
                EXPECT_TRUE(completion);
                EXPECT_TRUE(latest.emplace(response.key, response).second);
            }
        }
        std::vector<std::string> unsupported;
        for (const auto& reader : source.readers()) {
            if (reader->status() == alma::Status::Unsupported) unsupported.push_back(relative(reader->path()));
        }
        EXPECT_EQ(unsupported, strings(s["unsupported"]));
        EXPECT_EQ(source.unsupported(), !unsupported.empty());
        EXPECT_TRUE(source.available());
        expectSource(source, latest, s);
        EXPECT_TRUE(source.refresh().empty()) << "nothing changed";
    }
    EXPECT_EQ(fixtures::listFiles(temp_.path / "alma"), fixtures::listFiles(fixtures::fixtureDir() / "alma")) << "reading creates nothing";
}

// METRICS 4.25 Reading: each state of one database written over it in turn and read by the same reader. The last two moved
// their rows, as a `VACUUM` does, and are read from the startup window again.
TEST_F(AlmaFixture, TheLiveReaderFollowsEachState) {
    const auto live = expected_.root()["live"];
    const auto states = strings(live["states"]);
    const auto steps = live["steps"].elements();
    ASSERT_EQ(steps.size(), states.size());
    const auto database = *live["database"].string();
    Deduper deduper;
    alma::Source source(locationsOf({fs::path(database).parent_path().string()}).almaRoots, deduper);
    std::map<std::string, ParsedResponse> latest;
    std::vector<bool> seeded;
    for (std::size_t i = 0; i < states.size(); ++i) {
        SCOPED_TRACE(states[i]);
        write("alma/live-states/" + states[i], database, static_cast<std::int64_t>(i) * 60);
        const auto updates = i == 0 ? source.seed(*live["sinceMs"].truncated() + alma::Reader::kStartupWindowMs) : source.refresh();
        ASSERT_EQ(updates.size(), 1u);
        EXPECT_TRUE(updates[0].removed.empty());
        seeded.push_back(updates[0].seeded);
        for (const auto& [response, completion] : updates[0].responses) {
            EXPECT_EQ(completion, !latest.contains(response.key)) << response.key << ": one completion per call";
            latest[response.key] = response;
        }
        expectSource(source, latest, steps[i]);
    }
    EXPECT_EQ(seeded, (std::vector<bool>{true, false, false, false, true, true}));
}

// METRICS 4.25 History: what each UTC date holds, read from one state of the database.
TEST_F(AlmaFixture, TheHistoryReadsEveryDate) {
    const auto history = expected_.root()["history"];
    const auto states = strings(history["states"]);
    const auto database = *history["database"].string();
    const auto roots = locationsOf({fs::path(database).parent_path().string()}).almaRoots;
    history::AlmaPlanner planner;
    const std::vector<json::Value> wanted = {history["steps"].at(0), history["fresh"]};
    ASSERT_EQ(states.size(), wanted.size());
    for (std::size_t i = 0; i < states.size(); ++i) {
        SCOPED_TRACE(states[i]);
        write("alma/history-states/" + states[i], database, static_cast<std::int64_t>(i) * 60);
        const auto stats = alma::Database::open(pathOf(database)).dateStats();
        std::map<std::string, history::AlmaDate> dates;
        for (auto& date : planner.plan(roots, [](const auto&, auto, auto) { return false; })) {
            dates[date.key.substr(date.key.size() - 10)] = std::move(date);
        }
        EXPECT_EQ(planner.discovered(), 1);
        EXPECT_EQ(planner.unreadable(), 0);
        ASSERT_EQ(dates.size(), wanted[i].size());
        ASSERT_EQ(stats.size(), wanted[i].size());
        for (const auto& [name, want] : wanted[i].members()) {
            SCOPED_TRACE(name);
            ASSERT_TRUE(dates.contains(name));
            const alma::DateStats counts{*want["ops"].truncated(), *want["stepCount"].truncated(), *want["steps"].truncated(),
                                         *want["aux"].truncated(), *want["usage"].truncated()};
            EXPECT_EQ(stats.at(name), counts);
            EXPECT_EQ(std::make_pair(dates[name].size, dates[name].modified), history::AlmaPlanner::identity(counts));
            EXPECT_EQ(dates[name].size, counts.rows());
            expectResponses(ordered(dates[name].responses), want["responses"]);
        }
    }
    int asked = 0;
    EXPECT_TRUE(planner.plan(roots, [&](const auto&, auto, auto) { return ++asked > 0; }).empty()) << "an unchanged date is not read again";
    EXPECT_EQ(asked, 3);
}

// The analysis over the two states: a date that lost its deleted steps keeps what was read from them.
TEST_F(AlmaFixture, TheHistoryKeepsWhatAlmaDeletes) {
    const auto database = *expected_.root()["history"]["database"].string();
    const auto locations = locationsOf({fs::path(database).parent_path().string()});
    const std::set<SourceKind> only{SourceKind::Alma};
    const auto store = history::Store::open(temp_.file("store/history.sqlite"));
    const auto prices = std::make_shared<pricing::PriceBook>();
    history::Analyzer analyzer(*store, prices);
    const auto taipei = TimeZone::load("Asia/Taipei");
    ASSERT_TRUE(taipei);
    struct Day {
        std::string day;
        std::int64_t requests, output;
        int agents;
        bool operator==(const Day&) const = default;
    };
    const auto daysOf = [&](const history::Analyzer& from) {
        std::vector<Day> out;
        for (const auto& d : from.days(&only)) out.push_back({d.key.day, d.totals.requests, d.totals.output, d.totals.agents});
        return out;
    };

    // Five calls on 2026-11-20, one of them without an agent, and a turn over midnight.
    write("alma/history-states/state-1.db", database, 0);
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").filesAnalyzed, 3);
    EXPECT_EQ(daysOf(analyzer), (std::vector<Day>{{"2026-11-20", 5, 174, 2}, {"2026-12-28", 1, 40, 1}, {"2026-12-29", 1, 41, 1}}));
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").filesAnalyzed, 0) << "nothing changed";

    write("alma/history-states/state-2.db", database, 60);
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").filesAnalyzed, 1) << "only 2026-12-29 has new rows";
    EXPECT_EQ(daysOf(analyzer), (std::vector<Day>{{"2026-11-20", 5, 174, 2}, {"2026-12-28", 1, 40, 1}, {"2026-12-29", 2, 101, 2}}));

    EXPECT_EQ(analyzer.run(locations, only, taipei, "Asia/Taipei").filesAnalyzed, 2) << "another zone reads every date again but the one that lost rows";
    EXPECT_EQ(daysOf(analyzer), (std::vector<Day>{{"2026-11-20", 5, 174, 2}, {"2026-12-29", 3, 141, 2}}));

    // The store keeps it for the next start; a deleted database changes nothing.
    history::Analyzer next(*store, prices);
    fs::remove(pathOf(database));
    EXPECT_EQ(next.run(locations, only, taipei, "Asia/Taipei").filesAnalyzed, 0);
    EXPECT_EQ(daysOf(next), daysOf(analyzer));

    // An analysis that starts later has the op's totals for the deleted steps.
    write("alma/history-states/state-2.db", database, 120);
    const auto late = history::Store::open(temp_.file("store/late.sqlite"));
    history::Analyzer fresh(*late, prices);
    fresh.run(locations, only, TimeZone::utc(), "UTC");
    const auto days = daysOf(fresh);
    ASSERT_FALSE(days.empty());
    EXPECT_EQ(days.front(), (Day{"2026-11-20", 3, 120, 1}));
}
