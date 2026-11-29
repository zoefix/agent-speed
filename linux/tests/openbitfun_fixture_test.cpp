#include <gtest/gtest.h>

#include <algorithm>
#include <fstream>
#include <map>
#include <set>
#include <vector>

#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/openbitfun_history.hpp"
#include "agentspeed/openbitfun_reader.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/tz.hpp"
#include "fixture_support.hpp"
#include "openbitfun_test_support.hpp"

// The shared OpenBitFun fixtures (spec/fixtures/openbitfun, openbitfun-expected.json, METRICS 4.21) replayed completely,
// as openbitfun_reference.py replays them: the automatic roots, the locations, the scenarios and the live sequence.
using namespace agentspeed;
using namespace openbitfun_test;

namespace {

constexpr std::int64_t kWindowMs = 15 * 60'000;

class OpenBitFunFixture : public ::testing::Test {
protected:
    void SetUp() override { ASSERT_TRUE(expected_.ok); }

    json::Value root() const { return expected_.root(); }
    std::string relative(const std::string& path) const { return fs::path(path).lexically_relative(temp_.path).string(); }
    // `<ledger>#<session id>` keeps its session id.
    std::string agentRelative(const std::string& id) const {
        const auto hash = id.rfind('#');
        return hash == std::string::npos ? relative(id) : relative(id.substr(0, hash)) + id.substr(hash);
    }

    TempDir temp_;
    fixtures::JsonFile expected_{fixtures::fixtureDir() / "openbitfun-expected.json"};
};

class OpenBitFunScenario : public OpenBitFunFixture {
protected:
    void SetUp() override {
        OpenBitFunFixture::SetUp();
        copyFixtures(temp_, root());
    }

    // `@auto` is the automatic entry of the scenario's home as a macOS home: on Linux, XDG_CONFIG_HOME is its
    // `Library/Application Support`; no OPENBITFUN_* variable.
    SourceLocations locationsOf(const json::Value& s) const {
        LocationList list;
        for (const auto& l : s["locations"].elements()) {
            list.push_back(l.equals("@auto") ? DataLocation::automaticEntry() : DataLocation::at(temp_.file(*l.string())));
        }
        LocationLists lists;
        lists.set(RootFamily::OpenBitFun, list);
        const auto home = temp_.file(*s["home"].string());
        return SourceLocations::resolve(lists, environmentOf({{"XDG_CONFIG_HOME", home + "/Library/Application Support"}}), home);
    }

    std::vector<std::string> relativeAll(const std::vector<std::string>& paths) const {
        std::vector<std::string> out;
        for (const auto& p : paths) out.push_back(relative(p));
        return out;
    }

    static std::vector<std::string> strings(const json::Value& list) {
        std::vector<std::string> out;
        for (const auto& v : list.elements()) out.push_back(*v.string());
        return out;
    }

    void expectRoots(const openbitfun::Reader& reader, const json::Value& s) const {
        EXPECT_EQ(relativeAll(reader.ledgers()), strings(s["ledgers"]));
        EXPECT_EQ(relativeAll(reader.homes()), strings(s["homes"]));
        std::vector<std::pair<std::string, int>> malformed, wantMalformed;
        for (const auto& [ledger, count] : reader.malformed()) malformed.emplace_back(relative(ledger), count);
        for (const auto& [ledger, count] : s["malformed"].members()) wantMalformed.emplace_back(ledger, static_cast<int>(*count.truncated()));
        EXPECT_EQ(malformed, wantMalformed);
        EXPECT_EQ(relativeAll(reader.unreadable()), strings(s["unreadable"]));
    }

    // Every agent with its fields and its responses in first-emission order (a key emitted again replaces its response).
    void expectAgents(const openbitfun::Reader& reader, const std::vector<ParsedResponse>& emitted, const json::Value& agents) const {
        std::map<std::string, std::vector<std::string>> order;
        std::map<std::string, ParsedResponse> latest;
        for (const auto& r : emitted) {
            if (!latest.contains(r.key)) order[agentRelative(r.agentId)].push_back(r.key);
            latest[r.key] = r;
        }
        std::set<std::string> got, want;
        for (const auto& id : reader.agentIds()) got.insert(agentRelative(id));
        for (const auto& [id, fields] : agents.members()) want.insert(id);
        EXPECT_EQ(got, want);
        for (const auto& id : reader.agentIds()) {
            const auto name = agentRelative(id);
            const auto fields = agents[name];
            if (!fields.valid()) continue;
            SCOPED_TRACE(name);
            expectAgent(*reader.agent(id), fields);
            const auto responses = fields["responses"].elements();
            const auto& keys = order[name];
            ASSERT_EQ(keys.size(), responses.size());
            for (std::size_t i = 0; i < keys.size(); ++i) expectResponse(latest[keys[i]], responses[i]);
        }
    }

    void expectAgent(const openbitfun::Agent& agent, const json::Value& want) const {
        if (want["project"].valid()) {
            EXPECT_EQ(agent.project(), *want["project"].string());
        }
        if (want["cwdPath"].valid()) {
            EXPECT_EQ(agent.cwdPath(), fixtures::optString(want["cwdPath"]));
        }
        if (want["model"].valid()) {
            EXPECT_EQ(agent.model, fixtures::optString(want["model"]));
        }
        if (want["isSubagent"].valid()) {
            EXPECT_EQ(agent.isSubagent(), want["isSubagent"].isTrue());
        }
        if (want["parentId"].valid()) {
            EXPECT_EQ(agent.parentId ? std::optional<std::string>(agentRelative(*agent.parentId)) : std::nullopt, fixtures::optString(want["parentId"]));
        }
        if (want["phase"].valid()) {
            EXPECT_EQ(phaseId(agent.phase), *want["phase"].string());
        }
        if (want["phaseSinceMs"].valid()) {
            EXPECT_EQ(agent.phaseSinceMs, fixtures::optInt(want["phaseSinceMs"]));
        }
        if (want["inFlightStartMs"].valid()) {
            EXPECT_EQ(agent.inFlightStartMs(), fixtures::optInt(want["inFlightStartMs"]));
        }
        if (want["lastLineMs"].valid()) {
            EXPECT_EQ(agent.lastLineMs, fixtures::optInt(want["lastLineMs"]));
        }
    }

    void expectResponse(const ParsedResponse& r, const json::Value& want) const {
        SCOPED_TRACE(r.key);
        EXPECT_EQ(r.key, *want["key"].string());
        EXPECT_EQ(agentRelative(r.agentId), *want["agentId"].string());
        EXPECT_EQ(r.source, SourceKind::OpenBitFun);
        EXPECT_EQ(r.startMs, fixtures::optInt(want["startMs"]));
        EXPECT_EQ(r.endMs, *want["endMs"].truncated());
        EXPECT_EQ(r.firstMs, fixtures::optInt(want["firstMs"]));
        EXPECT_EQ(r.model, fixtures::optString(want["model"]));
        EXPECT_EQ(r.provider, fixtures::optString(want["provider"]));
        EXPECT_EQ(r.final, want["final"].isTrue());
        EXPECT_EQ(r.fast, want["fast"].isTrue());
        EXPECT_EQ(r.requestCount, 1);
        EXPECT_EQ(r.tokens.input, *want["input"].truncated());
        EXPECT_EQ(r.tokens.cachedInput, *want["cachedInput"].truncated());
        EXPECT_EQ(r.tokens.cacheWriteInput, *want["cacheWriteInput"].truncated());
        EXPECT_EQ(r.tokens.cacheWrite1hInput, *want["cacheWrite1hInput"].truncated());
        EXPECT_EQ(r.tokens.output, *want["output"].truncated());
        EXPECT_EQ(r.tokens.reasoning, *want["reasoning"].truncated());
    }

    static std::vector<ParsedResponse> responses(const openbitfun::Reader& reader) {
        std::vector<ParsedResponse> out;
        for (const auto& e : reader.emitted()) out.push_back(e.response);
        return out;
    }
};

}  // namespace

// The automatic entry on Linux: `$XDG_CONFIG_HOME` only when absolute, blank variables ignored, a relative
// OPENBITFUN_USER_ROOT used as it is.
TEST_F(OpenBitFunFixture, TheAutomaticRootsFollowTheEnvironment) {
    int checked = 0;
    for (const auto& c : root()["automatic"].elements()) {
        if (!c["platform"].equals("linux")) continue;
        std::map<std::string, std::string> env;
        for (const auto& [name, value] : c["env"].members()) env[name] = *value.string();
        const auto got = openbitfun::automatic(environmentOf(env), *c["home"].string());
        EXPECT_EQ(got.ledger, *c["ledger"].string()) << fixtures::compactJson(c);
        EXPECT_EQ(got.home, *c["openbitfunHome"].string()) << fixtures::compactJson(c);
        ++checked;
    }
    EXPECT_EQ(checked, 6);
}

TEST_F(OpenBitFunScenario, UserLocationsNameALedgerAHomeOrBoth) {
    for (const auto& [location, want] : root()["resolve"].members()) {
        SCOPED_TRACE(location);
        const auto r = openbitfun::resolveLocation(temp_.file(location));
        EXPECT_EQ(r.ledger ? std::optional<std::string>(relative(*r.ledger)) : std::nullopt, fixtures::optString(want["ledger"]));
        EXPECT_EQ(r.home ? std::optional<std::string>(relative(*r.home)) : std::nullopt, fixtures::optString(want["home"]));
    }
}

// The scenarios read completely, as the analysis reads them: agents, contributions and the UTC days.
TEST_F(OpenBitFunScenario, TheCompleteScenariosMatch) {
    for (const auto* name : {"history", "locations"}) {
        SCOPED_TRACE(name);
        const auto s = root()["scenarios"][name];
        const auto locations = locationsOf(s);
        openbitfun::Reader reader(locations.openBitFunRoots);
        reader.complete();
        expectRoots(reader, s);
        expectAgents(reader, responses(reader), s["agents"]);

        // Contributions per ledger date: the identity of its files and of the sessions its records name, and the keys it
        // owns (the first ledger in list order that has a key owns it).
        history::OpenBitFunPlanner planner;
        const auto dates = planner.plan(locations.openBitFunRoots, [](const auto&, auto, auto) { return false; });
        std::set<std::string> owned;
        std::set<std::string> gotKeys, wantKeys;
        for (const auto& date : dates) {
            const auto key = relative(date.ledger) + "#" + date.date;
            gotKeys.insert(key);
            const auto want = s["contributions"][key];
            SCOPED_TRACE(key);
            ASSERT_TRUE(want.valid());
            std::map<std::string, std::vector<std::int64_t>> files, sessions, wantFiles, wantSessions;
            for (const auto& part : date.files) files[relative(part.path)] = {part.size, part.modifiedMs};
            for (const auto& part : date.sessions) sessions[relative(part.path)] = {part.size, part.modifiedMs};
            for (const auto& [path, identity] : want["files"].members()) wantFiles[path] = {*identity.at(0).truncated(), *identity.at(1).truncated()};
            for (const auto& [path, identity] : want["sessions"].members()) wantSessions[path] = {*identity.at(0).truncated(), *identity.at(1).truncated()};
            EXPECT_EQ(files, wantFiles);
            EXPECT_EQ(sessions, wantSessions);
            std::vector<std::string> keys;
            for (const auto& r : date.responses) {
                if (owned.insert(r.key).second) keys.push_back(r.key);
            }
            EXPECT_EQ(keys, strings(want["keys"]));
        }
        for (const auto& [key, contribution] : s["contributions"].members()) wantKeys.insert(key);
        EXPECT_EQ(gotKeys, wantKeys);

        // The daily history (METRICS 8) in UTC.
        const auto folder = temp_.file(std::string("history-") + name);
        fs::create_directories(folder);
        auto store = history::Store::open(folder + "/history.sqlite");
        history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
        const auto first = analyzer.run(locations, {SourceKind::OpenBitFun}, TimeZone::utc(), "UTC");
        EXPECT_EQ(first.filesAnalyzed, static_cast<int>(dates.size()));
        const std::set<SourceKind> only{SourceKind::OpenBitFun};
        const auto days = analyzer.days(&only);
        std::map<std::string, json::Value> wanted;
        for (const auto& [day, want] : s["history"].members()) wanted[day] = want;
        ASSERT_EQ(days.size(), wanted.size());
        auto next = wanted.begin();
        for (std::size_t i = 0; i < days.size(); ++i, ++next) {
            const auto& [day, want] = *next;
            SCOPED_TRACE(day);
            const auto& t = days[i].totals;
            EXPECT_EQ(days[i].key.day, day);
            EXPECT_EQ(t.requests, *want["requests"].truncated());
            EXPECT_EQ(t.input, *want["input"].truncated());
            EXPECT_EQ(t.cachedInput, *want["cachedInput"].truncated());
            EXPECT_EQ(t.cacheWriteInput, *want["cacheWriteInput"].truncated());
            EXPECT_EQ(t.output, *want["output"].truncated());
            EXPECT_EQ(t.reasoning, *want["reasoning"].truncated());
            EXPECT_EQ(t.measuredOutput, *want["measuredOutput"].truncated());
            EXPECT_EQ(t.measuredMs, *want["measuredMs"].truncated());
            EXPECT_EQ(t.agents, *want["agents"].truncated());
            std::map<std::string, std::vector<std::int64_t>> gotModels, wantModels;
            for (const auto& [model, m] : want["models"].members()) {
                wantModels[model] = {*m["requests"].truncated(), *m["output"].truncated(), *m["measuredOutput"].truncated(), *m["measuredMs"].truncated()};
            }
            for (const auto& [model, m] : t.models) gotModels[model] = {m.requests, m.output, m.measuredOutput, m.measuredMs};
            EXPECT_EQ(gotModels, wantModels);
        }
        const auto second = analyzer.run(locations, {SourceKind::OpenBitFun}, TimeZone::utc(), "UTC");
        EXPECT_EQ(second.filesAnalyzed, 0) << "an unchanged ledger date is not read again";
        EXPECT_EQ(analyzer.days(&only).size(), days.size());
    }
}

// The startup read of a day: the window, the tracked sessions, the waiting record and the session count.
TEST_F(OpenBitFunScenario, TheStartupScenarioMatches) {
    const auto s = root()["scenarios"]["startup"];
    const auto todayStart = *s["todayStartMs"].truncated();
    openbitfun::Reader reader(locationsOf(s).openBitFunRoots);
    reader.startup(todayStart - kWindowMs, *s["nowMs"].truncated());
    expectRoots(reader, s);
    expectAgents(reader, responses(reader), s["agents"]);
    EXPECT_EQ(reader.detected(), s["detected"].isTrue());
    EXPECT_EQ(reader.sessionCount(todayStart), *s["sessionCount"].truncated());
    EXPECT_EQ(reader.waitingKeys(), strings(s["waiting"]));
}

// METRICS 4.21 Updates: the live sequence, one read cycle (a rediscovery) at a time.
TEST_F(OpenBitFunScenario, TheLiveSequenceMatches) {
    const auto live = root()["live"];
    TempDir scratch;
    fs::create_directories(scratch.path / "live");
    const auto base = (scratch.path / "live").string();
    std::vector<openbitfun::Root> roots;
    for (const auto& l : live["locations"].elements()) roots.push_back(openbitfun::Root::location(base + "/" + *l.string()));
    const auto since = *live["todayStartMs"].truncated() - kWindowMs;
    const auto rel = [&](const std::string& id) {
        const auto hash = id.rfind('#');
        const auto path = hash == std::string::npos ? id : id.substr(0, hash);
        return fs::path(path).lexically_relative(base).string() + (hash == std::string::npos ? std::string() : id.substr(hash));
    };
    openbitfun::Reader reader(roots);
    int n = 0;
    for (const auto& step : live["steps"].elements()) {
        ++n;
        SCOPED_TRACE("step " + std::to_string(n));
        if (step["write"].valid()) {
            const auto path = base + "/" + *step["write"].string();
            fs::create_directories(fs::path(path).parent_path());
            {
                std::ofstream out(path, std::ios::binary | std::ios::trunc);
                out << (step["text"].valid() ? *step["text"].string() : fixtures::compactJson(step["doc"]));
            }
            setMtime(path, *step["mtime"].truncated());
            continue;
        }
        const auto now = *step["nowMs"].truncated();
        if (step["read"].equals("startup")) {
            reader.startup(since, now);
        } else {
            reader.cycle(now, since, true);
        }
        const auto emitted = step["emitted"].elements();
        ASSERT_EQ(reader.emitted().size(), emitted.size());
        for (std::size_t i = 0; i < emitted.size(); ++i) {
            const auto& r = reader.emitted()[i].response;
            const auto& want = emitted[i];
            SCOPED_TRACE(r.key);
            EXPECT_EQ(r.key, *want["key"].string());
            EXPECT_EQ(rel(r.agentId), *want["agentId"].string());
            EXPECT_EQ(r.startMs, fixtures::optInt(want["startMs"]));
            EXPECT_EQ(r.endMs, *want["endMs"].truncated());
            EXPECT_EQ(r.firstMs, fixtures::optInt(want["firstMs"]));
            EXPECT_EQ(r.model, fixtures::optString(want["model"]));
            EXPECT_EQ(r.tokens.input, *want["input"].truncated());
            EXPECT_EQ(r.tokens.cachedInput, *want["cachedInput"].truncated());
            EXPECT_EQ(r.tokens.output, *want["output"].truncated());
            EXPECT_EQ(r.tokens.reasoning, *want["reasoning"].truncated());
        }
        if (step["malformed"].valid()) {
            std::map<std::string, int> got, want;
            for (const auto& [ledger, count] : reader.malformed()) got[rel(ledger)] = count;
            for (const auto& [ledger, count] : step["malformed"].members()) want[ledger] = static_cast<int>(*count.truncated());
            EXPECT_EQ(got, want);
        }
        std::set<std::string> got, want;
        for (const auto& id : reader.agentIds()) got.insert(rel(id));
        for (const auto& [id, fields] : step["agents"].members()) {
            want.insert(id);
            const auto found = std::find_if(reader.agentIds().begin(), reader.agentIds().end(), [&](const auto& a) { return rel(a) == id; });
            ASSERT_NE(found, reader.agentIds().end()) << id;
            SCOPED_TRACE(id);
            expectAgent(*reader.agent(*found), fields);
        }
        EXPECT_EQ(got, want) << "every agent, and only those";
    }
}
