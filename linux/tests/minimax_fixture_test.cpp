#include <gtest/gtest.h>

#include <fcntl.h>
#include <sys/stat.h>

#include <ctime>
#include <fstream>
#include <map>
#include <set>

#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/minimax_history.hpp"
#include "agentspeed/minimax_source.hpp"
#include "agentspeed/parents.hpp"
#include "agentspeed/perf_history.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/text.hpp"
#include "agentspeed/tz.hpp"
#include "fixture_support.hpp"
#include "minimax_test_support.hpp"

// The shared MiniMax Code fixtures (spec/fixtures/minimax, minimax-expected.json, METRICS 4.24) through the live source,
// the history and the roots, like minimax_reference.py.
using namespace agentspeed;
namespace fs = std::filesystem;

namespace {

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

// What the reads emitted, as minimax_reference.py's agents keep it: each key's latest response in first-seen order, and
// every tool call in the order it was read.
struct Collected {
    std::vector<std::string> order;
    std::map<std::string, ParsedResponse> latest;
    std::map<std::string, std::vector<work::Action>> actions;

    void take(const std::vector<minimax::Emitted>& emitted) {
        for (const auto& e : emitted) {
            if (e.response) {
                if (!latest.contains(e.response->key)) order.push_back(e.response->key);
                latest[e.response->key] = *e.response;
            } else {
                actions[e.tool->agentId].push_back(e.tool->action);
            }
        }
    }
    std::vector<ParsedResponse> responsesOf(const std::string& agentId) const {
        std::vector<ParsedResponse> out;
        for (const auto& key : order) {
            if (latest.at(key).agentId == agentId) out.push_back(latest.at(key));
        }
        return out;
    }
};

void expectResponse(const ParsedResponse& r, const json::Value& want) {
    SCOPED_TRACE(r.key);
    EXPECT_EQ(r.key, *want["key"].string());
    EXPECT_EQ(r.startMs, fixtures::optInt(want["startMs"]));
    EXPECT_EQ(r.endMs, *want["endMs"].truncated());
    EXPECT_EQ(r.firstMs, fixtures::optInt(want["firstMs"]));
    EXPECT_EQ(r.tokens.input, *want["input"].truncated());
    EXPECT_EQ(r.tokens.cachedInput, *want["cachedInput"].truncated());
    EXPECT_EQ(r.tokens.cacheWriteInput, *want["cacheWriteInput"].truncated());
    EXPECT_EQ(r.tokens.cacheWrite1hInput, *want["cacheWrite1hInput"].truncated());
    EXPECT_EQ(r.tokens.output, *want["output"].truncated());
    EXPECT_EQ(r.tokens.reasoning, *want["reasoning"].truncated());
    EXPECT_EQ(r.model, fixtures::optString(want["model"]));
    EXPECT_EQ(r.provider, fixtures::optString(want["provider"]));
    EXPECT_EQ(r.final, want["final"].isTrue());
    EXPECT_EQ(r.fast, want["fast"].isTrue());
    EXPECT_EQ(r.requestCount, 1);
    EXPECT_EQ(r.source, SourceKind::MiniMaxCode);
}

void expectAction(const work::Action& a, const json::Value& want) {
    EXPECT_EQ(a.tool, *want["tool"].string());
    EXPECT_EQ(a.digest, *want["digest"].string());
    EXPECT_EQ(a.callMs, *want["callMs"].truncated());
    EXPECT_EQ(a.resultMs, fixtures::optInt(want["resultMs"]));
    EXPECT_EQ(a.failed, want["failed"].isNull() ? std::nullopt : std::optional<bool>(want["failed"].isTrue()));
    EXPECT_EQ(a.model, fixtures::optString(want["model"]));
}

class MiniMaxFixture : public ::testing::Test {
protected:
    void SetUp() override {
        fs::copy(fixtures::fixtureDir() / "minimax", temp_.path / "minimax", fs::copy_options::recursive);
        fs::create_directories(temp_.path / "history");
        ASSERT_TRUE(expected_.ok);
    }

    json::Value scenario(const std::string& name) const { return expected_.root()["scenarios"][name]; }
    std::string pathOf(const std::string& relative) const { return temp_.file(relative); }
    std::string home() const { return pathOf("minimax/home"); }
    std::string relative(const std::string& path) const { return fs::path(path).lexically_relative(temp_.path).string(); }
    std::string agentRelative(const std::string& agentId) const {
        const auto hash = agentId.rfind('#');
        return relative(agentId.substr(0, hash)) + agentId.substr(hash);
    }
    SourceLocations sourceLocations(const json::Value& s) const {
        LocationList list;
        for (const auto& l : s["locations"].elements()) {
            list.push_back(*l.string() == "@auto" ? DataLocation::automaticEntry() : DataLocation::at(pathOf(*l.string())));
        }
        LocationLists lists;
        lists.set(RootFamily::MiniMaxCode, list);
        return SourceLocations::resolve(lists, environmentOf({{"MINIMAX_DATA_DIR", ""}, {"MAVIS_DATA_DIR", ""}}), home());
    }
    std::vector<std::string> labels(const std::vector<std::string>& paths) const {
        std::vector<std::string> out;
        for (const auto& p : paths) out.push_back(relative(p));
        return out;
    }

    // Every expected agent's view against the source's agents and what the reads emitted.
    void expectAgents(const minimax::Source& source, const Collected& collected, const json::Value& want) const {
        std::vector<AgentLink> links;
        std::map<std::string, minimax::Agent> states;
        for (const auto& agent : source.agents()) {
            states[agentRelative(agent.id)] = agent;
            links.push_back({agent.id, LinkKind::MiniMaxSession, agent.id, agent.parentAgentId, std::nullopt, 0});
        }
        const auto parents = parent_links::resolve(links);
        std::set<std::string> wantAgents, gotAgents;
        for (const auto& [name, agent] : want.members()) wantAgents.insert(name);
        for (const auto& [name, state] : states) gotAgents.insert(name);
        EXPECT_EQ(gotAgents, wantAgents);
        for (const auto& [name, w] : want.members()) {
            SCOPED_TRACE(name);
            ASSERT_TRUE(states.contains(name));
            const auto& state = states[name];
            EXPECT_EQ(state.project, *w["project"].string());
            EXPECT_EQ(state.cwdPath, fixtures::optString(w["cwdPath"]));
            EXPECT_EQ(state.model, fixtures::optString(w["model"]));
            EXPECT_EQ(state.isSubagent, w["isSubagent"].isTrue());
            const auto parent = parents.find(state.id);
            EXPECT_EQ(parent == parents.end() ? std::nullopt : std::optional<std::string>(agentRelative(parent->second)),
                      fixtures::optString(w["parentId"]));
            EXPECT_EQ(phaseId(state.phase), *w["phase"].string());
            EXPECT_EQ(state.inFlightStartMs, fixtures::optInt(w["inFlightStartMs"]));
            EXPECT_EQ(state.lastLineMs, fixtures::optInt(w["lastLineMs"]));
            EXPECT_EQ(state.malformedRows, *w["malformedLines"].truncated());
            const auto responses = collected.responsesOf(state.id);
            const auto wanted = w["responses"].elements();
            ASSERT_EQ(responses.size(), wanted.size());
            for (std::size_t i = 0; i < responses.size(); ++i) {
                expectResponse(responses[i], wanted[i]);
                EXPECT_EQ(agentRelative(responses[i].agentId), *wanted[i]["agentId"].string());
            }
            const auto found = collected.actions.find(state.id);
            const auto actions = found == collected.actions.end() ? std::vector<work::Action>{} : found->second;
            const auto wantedActions = w["actions"].elements();
            ASSERT_EQ(actions.size(), wantedActions.size());
            for (std::size_t i = 0; i < actions.size(); ++i) expectAction(actions[i], wantedActions[i]);
        }
    }

    devin_test::TempDir temp_;
    fixtures::JsonFile expected_{fixtures::fixtureDir() / "minimax-expected.json"};
};

void setMtime(const std::string& path, std::int64_t seconds) {
    struct timespec times[2];
    times[0].tv_sec = times[1].tv_sec = static_cast<time_t>(seconds);
    times[0].tv_nsec = times[1].tv_nsec = 0;
    ::utimensat(AT_FDCWD, path.c_str(), times, 0);
}

}  // namespace

TEST_F(MiniMaxFixture, LocationsResolveToTheRuntimeDatabaseOnly) {
    for (const auto& [location, want] : expected_.root()["resolve"].members()) {
        SCOPED_TRACE(location);
        const auto database = minimax::resolveLocation(pathOf(location));
        EXPECT_EQ(database ? std::optional<std::string>(relative(*database)) : std::nullopt, fixtures::optString(want));
        EXPECT_EQ(labels(minimax::Root::location(pathOf(location)).databasesNow()),
                  database ? std::vector<std::string>{relative(*database)} : std::vector<std::string>{});
    }
}

// The data folder from the environment, then the profile folders with valid names; `~/.mavis`, the installer's folder
// and invalid profile names are never read.
TEST_F(MiniMaxFixture, TheAutomaticEntryFollowsTheEnvironment) {
    for (const auto& [name, c] : expected_.root()["automatic"].members()) {
        SCOPED_TRACE(name);
        std::map<std::string, std::string> env;
        for (const auto& [variable, value] : c["env"].members()) {
            const auto text = *value.string();
            env[variable] = text::hasVisibleText(text) ? pathOf(text) : text;
        }
        LocationLists lists;
        const auto locations = SourceLocations::resolve(lists, environmentOf(env), home());
        std::vector<std::string> want;
        for (const auto& d : c["databases"].elements()) want.push_back(*d.string());
        EXPECT_EQ(labels(minimax::databases(locations.miniMaxRoots)), want);
    }
}

TEST_F(MiniMaxFixture, TheLiveSourceReadsEveryScenario) {
    for (const auto* name : {"history", "startup", "unsupported", "advisor"}) {
        SCOPED_TRACE(name);
        const auto s = scenario(name);
        const auto locations = sourceLocations(s);
        std::vector<std::string> wantDatabases;
        for (const auto& d : s["databases"].elements()) wantDatabases.push_back(*d.string());
        EXPECT_EQ(labels(minimax::databases(locations.miniMaxRoots)), wantDatabases);

        Deduper deduper;
        minimax::Source source(locations.miniMaxRoots, deduper);
        // Without `sinceMs` every session is read, as the history reads them.
        const auto since = fixtures::optInt(s["sinceMs"]);
        Collected collected;
        for (const auto& update : source.seed(since ? *since + minimax::Reader::kStartupWindowMs : 0)) {
            // An unsupported database's read changes nothing.
            EXPECT_TRUE(update.seeded || !update.changed());
            collected.take(update.emitted);
        }
        EXPECT_TRUE(source.available());
        EXPECT_EQ(source.unsupported(), std::string(name) == "unsupported");
        expectAgents(source, collected, s["agents"]);
    }
    EXPECT_EQ(minimax_test::sideFiles(temp_.path / "minimax"), std::vector<std::string>{});
}

// METRICS 4.24 Reading: each state of one database copied over it in turn and read again by the same reader.
TEST_F(MiniMaxFixture, TheLiveReaderFollowsEachState) {
    const auto live = expected_.root()["live"];
    const auto path = pathOf("minimax/live/v2/sqlite/runtime-state.sqlite");
    LocationLists lists;
    lists.set(RootFamily::MiniMaxCode, {DataLocation::at(pathOf("minimax/live"))});
    const auto locations = SourceLocations::resolve(lists, environmentOf({}), home());
    Deduper deduper;
    minimax::Source source(locations.miniMaxRoots, deduper);
    Collected collected;
    const auto steps = live["steps"].elements();
    const auto states = live["states"].elements();
    ASSERT_EQ(steps.size(), states.size());
    for (std::size_t i = 0; i < states.size(); ++i) {
        SCOPED_TRACE(*states[i].string());
        {
            // Written in place, as the copy keeps the file: the same database read incrementally.
            const auto bytes = fixtures::readText(pathOf("minimax/live-states/" + *states[i].string()));
            std::ofstream(path, std::ios::binary | std::ios::trunc) << bytes;
        }
        setMtime(path, 1'800'000'000 + static_cast<std::int64_t>(i) * 60);
        const auto updates = i == 0 ? source.seed(*live["sinceMs"].truncated() + minimax::Reader::kStartupWindowMs) : source.refresh();
        for (const auto& update : updates) {
            EXPECT_EQ(update.seeded, i == 0);
            EXPECT_TRUE(update.removed.empty());
            collected.take(update.emitted);
        }
        expectAgents(source, collected, steps[i]);
    }
    EXPECT_EQ(minimax_test::sideFiles(temp_.path / "minimax"), std::vector<std::string>{});
}

// METRICS 4.24 History: every row of every database, sessions read again only when their identity changed.
TEST_F(MiniMaxFixture, TheHistoryReadsEverySession) {
    const auto s = scenario("history");
    const auto locations = sourceLocations(s);
    history::MiniMaxPlanner planner;
    const auto sessions = planner.plan(locations.miniMaxRoots, [](const auto&, auto, auto) { return false; });
    EXPECT_EQ(planner.discovered(), 2);
    std::map<std::string, const history::MiniMaxSession*> byAgent;
    for (const auto& session : sessions) byAgent[agentRelative(session.key)] = &session;
    std::int64_t requests = 0, output = 0, measured = 0, tools = 0, failedTools = 0;
    std::map<std::string, std::pair<std::int64_t, std::int64_t>> wantDays;
    for (const auto& [name, want] : s["agents"].members()) {
        SCOPED_TRACE(name);
        ASSERT_TRUE(byAgent.contains(name));
        const auto& session = *byAgent[name];
        const auto wanted = want["responses"].elements();
        ASSERT_EQ(session.responses.size(), wanted.size());
        for (std::size_t i = 0; i < wanted.size(); ++i) {
            expectResponse(session.responses[i], wanted[i]);
            ++requests;
            output += *wanted[i]["output"].truncated();
            measured += wanted[i]["startMs"].isNull() ? 0 : 1;
            const auto day = history::DayLabeler(TimeZone::utc()).label(*wanted[i]["endMs"].truncated());
            auto& d = wantDays[*day];
            ++d.first;
            d.second += *wanted[i]["output"].truncated();
        }
        std::vector<work::Action> actions;
        for (const auto& c : session.completions) {
            if (c.action) actions.push_back(*c.action);
        }
        const auto wantedActions = want["actions"].elements();
        ASSERT_EQ(actions.size(), wantedActions.size());
        for (std::size_t i = 0; i < actions.size(); ++i) {
            expectAction(actions[i], wantedActions[i]);
            ++tools;
            failedTools += wantedActions[i]["failed"].isTrue() ? 1 : 0;
        }
    }

    auto store = history::Store::open(temp_.file("history/history.sqlite"));
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    const auto first = analyzer.run(locations, {SourceKind::MiniMaxCode}, TimeZone::utc(), "UTC");
    EXPECT_EQ(first.sessionsAnalyzed, static_cast<int>(sessions.size()));
    const std::set<SourceKind> only{SourceKind::MiniMaxCode};
    std::map<std::string, std::pair<std::int64_t, std::int64_t>> gotDays;
    for (const auto& day : analyzer.days(&only)) gotDays[day.key.day] = {day.totals.requests, day.totals.output};
    EXPECT_EQ(gotDays, wantDays);
    std::int64_t gotMeasured = 0, gotTools = 0, gotFailed = 0;
    for (const auto& record : analyzer.perfRecords(&only)) {
        gotMeasured += record.record.n;
        gotTools += record.record.toolN;
        gotFailed += record.record.toolFailed;
    }
    EXPECT_EQ(gotMeasured, measured);
    EXPECT_EQ(gotTools, tools);
    EXPECT_EQ(gotFailed, failedTools);
    EXPECT_GT(requests, 0);
    EXPECT_GT(output, 0);

    const auto second = analyzer.run(locations, {SourceKind::MiniMaxCode}, TimeZone::utc(), "UTC");
    EXPECT_EQ(second.sessionsAnalyzed, 0) << "an unchanged session is not read again";
    EXPECT_EQ(minimax_test::sideFiles(temp_.path / "minimax"), std::vector<std::string>{});
}
