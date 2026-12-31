#include <gtest/gtest.h>

#include <algorithm>
#include <chrono>
#include <ctime>
#include <fstream>
#include <map>
#include <memory>
#include <set>
#include <tuple>

#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/modes.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/tz.hpp"
#include "fake_home.hpp"
#include "fixture_support.hpp"
#include "history_sync.hpp"
#include "protocol.hpp"
#include "relay_process.hpp"
#include "zone_file.hpp"

// REMOTE 10: `agent-speed-relay serve` over spec/fixtures as a fake home, checked against parser-expected.json and
// history-expected.json, then the digest sync, live lines and the end of input.
using namespace agentspeed;
using namespace relay_test;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kDayStart = 1792454400000;  // 2026-10-20T00:00:00Z
constexpr auto kLong = std::chrono::seconds(120);

// A received line kept with its parsed document.
struct Line {
    std::string text;
    json::Document doc;
    explicit Line(std::string t) : text(std::move(t)) { ok = doc.parse(text); }
    json::Value root() const { return doc.root(); }
    std::string type() const { return root()["t"].string().value_or(""); }
    bool ok = false;
};
using LinePtr = std::shared_ptr<Line>;

LinePtr next(RelayProcess& relay, std::chrono::milliseconds timeout) {
    const auto text = relay.readLine(timeout);
    if (!text) return nullptr;
    auto line = std::make_shared<Line>(*text);
    EXPECT_TRUE(line->ok) << *text;
    EXPECT_LE(text->size(), relay::kMaxOutputLine);
    return line;
}

std::string base64(const std::string& bytes) {
    static constexpr char kAlphabet[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    std::size_t i = 0;
    for (; i + 2 < bytes.size(); i += 3) {
        const auto v = (static_cast<unsigned char>(bytes[i]) << 16) | (static_cast<unsigned char>(bytes[i + 1]) << 8) |
                       static_cast<unsigned char>(bytes[i + 2]);
        out += kAlphabet[(v >> 18) & 63];
        out += kAlphabet[(v >> 12) & 63];
        out += kAlphabet[(v >> 6) & 63];
        out += kAlphabet[v & 63];
    }
    if (i + 1 == bytes.size()) {
        const auto v = static_cast<unsigned char>(bytes[i]) << 16;
        out += kAlphabet[(v >> 18) & 63];
        out += kAlphabet[(v >> 12) & 63];
        out += "==";
    } else if (i + 2 == bytes.size()) {
        const auto v = (static_cast<unsigned char>(bytes[i]) << 16) | (static_cast<unsigned char>(bytes[i + 1]) << 8);
        out += kAlphabet[(v >> 18) & 63];
        out += kAlphabet[(v >> 12) & 63];
        out += kAlphabet[(v >> 6) & 63];
        out += '=';
    }
    return out;
}

std::optional<std::int64_t> inRange(const json::Value& v) {
    const auto ms = fixtures::optInt(v);
    return ms && relay::validTime(*ms) ? ms : std::nullopt;
}

template <typename E>
E enumOf(std::string_view name, std::initializer_list<E> all, std::string_view (*nameOf)(E)) {
    for (const auto e : all) {
        if (nameOf(e) == name) return e;
    }
    ADD_FAILURE() << "unknown name " << name;
    return *all.begin();
}

ExecutionModes modesOf(const json::Value& facts) {
    std::vector<ModeFact> out;
    for (const auto& f : facts.elements()) {
        ModeFact fact;
        fact.kind = enumOf(*f["kind"].string(), {ModeKind::ServiceTier, ModeKind::Accelerator, ModeKind::ModelVariant, ModeKind::Routing,
                                                   ModeKind::Workflow, ModeKind::Effort},
                           modeKindName);
        fact.value = *f["value"].string();
        fact.raw = *f["rawValue"].string();
        fact.evidence = enumOf(*f["evidence"].string(),
                               {ModeEvidence::Configured, ModeEvidence::Selected, ModeEvidence::Recorded, ModeEvidence::Served},
                               modeEvidenceName);
        fact.provider = fixtures::optString(f["provider"]);
        fact.scope = enumOf(*f["scope"].string(),
                            {ModeScope::Configuration, ModeScope::Session, ModeScope::Turn, ModeScope::Request, ModeScope::Response},
                            modeScopeName);
        out.push_back(fact);
    }
    return ExecutionModes(out);
}

// What the app has received: the latest state of every agent and response, the latest parent map.
struct Received {
    LinePtr hello;
    std::map<std::string, LinePtr> agents;
    std::map<std::string, LinePtr> responses;
    std::map<std::string, bool> firstCompletion;
    std::map<std::string, std::string> parents;
    std::vector<LinePtr> statuses, tools;
    int progress = 0;
    std::set<std::string> removed;

    void take(const LinePtr& line) {
        const auto t = line->type();
        const auto root = line->root();
        if (t == "hello") {
            hello = line;
        } else if (t == "progress") {
            ++progress;
        } else if (t == "agent") {
            const auto id = *root["a"]["id"].string();
            agents[id] = line;
            removed.erase(id);
        } else if (t == "agentRemoved") {
            agents.erase(*root["id"].string());
            removed.insert(*root["id"].string());
        } else if (t == "parents") {
            parents.clear();
            for (const auto& [child, parent] : root["links"].members()) parents[child] = *parent.string();
        } else if (t == "response") {
            const auto key = *root["r"]["key"].string();
            if (!responses.contains(key)) firstCompletion[key] = root["completion"].isTrue();
            responses[key] = line;
        } else if (t == "status") {
            statuses.push_back(line);
        } else if (t == "tool") {
            tools.push_back(line);
        }
    }
};

struct Expected {
    std::string id;
    json::Value want;
};

// Every agent parser-expected.json describes, by the id the relay gives it in the fake home.
std::vector<Expected> expectedAgents(const json::Value& root, const FakeHome& home, std::set<std::string>& absent) {
    std::vector<Expected> out;
    for (const auto& [relative, want] : root["files"].members()) {
        // A file that contributes nothing (a Command Code file of another format) is no agent.
        if (want["lastLineMs"].isNull()) {
            absent.insert(*home.toHome(relative));
        } else {
            out.push_back({*home.toHome(relative), want});
        }
    }
    for (const auto& [id, want] : root["opencode"]["agents"].members()) out.push_back({id, want});
    for (const auto& [relative, want] : root["antigravity"]["databases"].members()) {
        if (want["unsupported"].isTrue()) {
            absent.insert(*home.toHome(relative));
        } else {
            out.push_back({*home.toHome(relative), want});
        }
    }
    for (const auto& [database, agents] : root["openclaw"]["databases"].members()) {
        if (agents["unsupported"].isTrue()) continue;
        for (const auto& [relative, want] : agents.members()) out.push_back({*home.toHome(relative), want});
    }
    for (const auto& [folder, set] : root["hermes"]["sets"].members()) {
        for (const auto& [session, want] : set["agents"].members()) out.push_back({*home.toHome(folder) + "#" + session, want});
    }
    return out;
}

void expectResponse(const json::Value& got, const json::Value& want) {
    EXPECT_EQ(fixtures::optInt(got["startMs"]), inRange(want["startMs"]));
    EXPECT_EQ(fixtures::optInt(got["endMs"]), fixtures::optInt(want["endMs"]));
    EXPECT_EQ(fixtures::optInt(got["firstMs"]), inRange(want["firstMs"]));
    for (const char* field : {"input", "cachedInput", "cacheWriteInput", "cacheWrite1hInput", "output", "reasoning"}) {
        EXPECT_EQ(fixtures::optInt(got[field]), fixtures::optInt(want[field])) << field;
    }
    EXPECT_EQ(fixtures::optString(got["model"]), fixtures::optString(want["model"]));
    EXPECT_EQ(fixtures::optString(got["provider"]), fixtures::optString(want["provider"]));
    EXPECT_EQ(got["fast"].isTrue(), want["fast"].isTrue());
    EXPECT_EQ(got["final"].isTrue(), want["final"].isTrue());
    if (want["requestCount"].valid()) {
        EXPECT_EQ(fixtures::optInt(got["requestCount"]), fixtures::optInt(want["requestCount"]));
    }
}

void expectAgent(const Expected& e, const Received& received, const FakeHome& home) {
    SCOPED_TRACE(home.toFixture(e.id));
    const auto& want = e.want;
    const auto agent = received.agents.find(e.id);
    ASSERT_NE(agent, received.agents.end());
    const auto a = agent->second->root()["a"];
    EXPECT_EQ(*a["source"].string(), *want["source"].string());
    EXPECT_EQ(fixtures::optString(a["project"]), fixtures::optString(want["project"]));
    EXPECT_EQ(fixtures::optString(a["model"]), fixtures::optString(want["model"]));
    EXPECT_EQ(a["subagent"].isTrue(), want["isSubagent"].isTrue());
    EXPECT_EQ(*a["phase"].string(), *want["phase"].string());
    EXPECT_EQ(fixtures::optInt(a["inFlightStartMs"]), inRange(want["inFlightStartMs"]));
    EXPECT_EQ(fixtures::optInt(a["lastLineMs"]), inRange(want["lastLineMs"]));
    const auto parentWant = want["parentFile"].valid() ? want["parentFile"] : want["parentId"];
    if (parentWant.valid()) {
        const auto parent = received.parents.find(e.id);
        const auto got = parent == received.parents.end() ? std::nullopt : std::optional<std::string>(home.toFixture(parent->second));
        EXPECT_EQ(got, fixtures::optString(parentWant)) << "parent";
    }
    fixtures::expectCurrent(modesOf(a["modes"]), modesOf(a["sessionModes"]), modesOf(a["configuredModes"]), want);
    if (want["actions"].valid()) {
        const auto got = a["actions"].elements();
        const auto expected = want["actions"].elements();
        ASSERT_EQ(got.size(), std::min<std::size_t>(expected.size(), 64));
        const auto offset = expected.size() - got.size();
        for (std::size_t k = 0; k < got.size(); ++k) {
            const auto& g = got[k];
            const auto& w = expected[offset + k];
            EXPECT_EQ(*g["tool"].string(), *w["tool"].string());
            EXPECT_EQ(*g["digest"].string(), *w["digest"].string());
            EXPECT_EQ(fixtures::optInt(g["callMs"]), fixtures::optInt(w["callMs"]));
            EXPECT_EQ(fixtures::optInt(g["resultMs"]), fixtures::optInt(w["resultMs"]));
            EXPECT_EQ(g["failed"].isNull() ? std::nullopt : std::optional<bool>(g["failed"].isTrue()),
                      w["failed"].isNull() ? std::nullopt : std::optional<bool>(w["failed"].isTrue()));
            EXPECT_EQ(fixtures::optString(g["model"]), fixtures::optString(w["model"]));
            EXPECT_TRUE(g["seeded"].isTrue());
        }
    }
    // The agent's responses: exactly the expected ones the app accepts (5.6: times 2000–2100).
    std::map<std::string, json::Value> wanted;
    for (const auto& r : want["responses"].elements()) {
        if (inRange(r["endMs"])) wanted[*r["key"].string()] = r;
    }
    std::set<std::string> got;
    for (const auto& [key, line] : received.responses) {
        if (line->root()["r"]["agent"].equals(e.id)) got.insert(key);
    }
    std::set<std::string> wantKeys;
    for (const auto& [key, r] : wanted) wantKeys.insert(key);
    EXPECT_EQ(got, wantKeys);
    for (const auto& [key, r] : wanted) {
        const auto line = received.responses.find(key);
        if (line == received.responses.end()) continue;
        SCOPED_TRACE(key);
        const auto root = line->second->root();
        expectResponse(root["r"], r);
        EXPECT_TRUE(received.firstCompletion.at(key));
        EXPECT_EQ(*root["project"].string(), fixtures::optString(want["project"]).value_or(""));
        if (want["responseModes"][key].valid()) fixtures::expectModes(modesOf(root["r"]["modes"]), want["responseModes"][key]);
    }
}

void expectDay(const json::Value& got, const json::Value& want) {
    for (const char* field : {"requests", "input", "cachedInput", "cacheWriteInput", "output", "reasoning", "measuredOutput", "measuredMs",
                              "unfinalized", "agents", "costMicroUsd", "unpricedRequests"}) {
        EXPECT_EQ(fixtures::optInt(got[field]), fixtures::optInt(want[field])) << field;
    }
    std::map<std::string, json::Value> models;
    for (const auto& [name, m] : got["models"].members()) models[name] = m;
    ASSERT_EQ(models.size(), want["models"].members().size());
    for (const auto& [name, w] : want["models"].members()) {
        SCOPED_TRACE("model " + name);
        ASSERT_TRUE(models.contains(name));
        const auto& m = models[name];
        EXPECT_EQ(fixtures::optInt(m.at(0)), fixtures::optInt(w["requests"]));
        EXPECT_EQ(fixtures::optInt(m.at(1)), fixtures::optInt(w["output"]));
        EXPECT_EQ(fixtures::optInt(m.at(2)), fixtures::optInt(w["measuredOutput"]));
        EXPECT_EQ(fixtures::optInt(m.at(3)), fixtures::optInt(w["measuredMs"]));
        EXPECT_EQ(fixtures::optInt(m.at(4)), fixtures::optInt(w["costMicroUsd"]));
        EXPECT_EQ(fixtures::optInt(m.at(5)), fixtures::optInt(w["unpricedRequests"]));
    }
    const auto unpriced = got["unpriced"].elements();
    const auto expected = want["unpriced"].elements();
    ASSERT_EQ(unpriced.size(), expected.size());
    for (std::size_t k = 0; k < unpriced.size(); ++k) {
        EXPECT_EQ(fixtures::optString(unpriced[k].at(0)), fixtures::optString(expected[k]["model"]));
        EXPECT_EQ(fixtures::optString(unpriced[k].at(1)), fixtures::optString(expected[k]["provider"]));
        EXPECT_EQ(unpriced[k].at(2).isTrue(), expected[k]["fast"].isTrue());
        EXPECT_EQ(fixtures::optInt(unpriced[k].at(4)), fixtures::optInt(expected[k]["requests"]));
    }
}

void expectRecord(const json::Value& got, const json::Value& want) {
    for (const char* field : {"n", "outputSum", "durationMsSum", "reasonN", "reasonOutput", "reasonDurationMsSum", "cacheN", "cacheInput",
                              "cacheCached", "toolN", "toolFailed", "activeMs"}) {
        EXPECT_EQ(fixtures::optInt(got[field]), fixtures::optInt(want[field])) << field;
    }
    ASSERT_EQ(got["latencyBins"].size(), 64u);
    for (std::uint32_t k = 0; k < 64; ++k) EXPECT_EQ(fixtures::optInt(got["latencyBins"].at(k)), fixtures::optInt(want["latencyBins"].at(k))) << k;
    EXPECT_NEAR(*got["toolLnSum"].number(), *want["toolLnSum"].number(), 1e-9);
}

// One history answer: the days and records sent, until `historyDone`.
struct HistoryAnswer {
    std::vector<LinePtr> days;
    std::map<std::string, std::vector<LinePtr>> perf;  // "<day>/<source>" → records in order
    LinePtr done;
};

HistoryAnswer readHistory(RelayProcess& relay) {
    HistoryAnswer answer;
    std::string current;
    while (auto line = next(relay, kLong)) {
        const auto t = line->type();
        if (t == "historyDay") {
            current = *line->root()["day"].string() + "/" + *line->root()["source"].string();
            answer.days.push_back(line);
        } else if (t == "historyPerf") {
            const auto key = *line->root()["day"].string() + "/" + *line->root()["source"].string();
            EXPECT_EQ(key, current) << "a record follows its day";
            answer.perf[key].push_back(line);
        } else if (t == "historyDone") {
            answer.done = line;
            break;
        } else if (t == "error") {
            ADD_FAILURE() << line->text;
            break;
        }
    }
    return answer;
}

std::string isoOf(std::int64_t ms) {
    const std::time_t seconds = static_cast<std::time_t>(ms / 1000);
    std::tm tm{};
    gmtime_r(&seconds, &tm);
    char buffer[40];
    std::strftime(buffer, sizeof buffer, "%Y-%m-%dT%H:%M:%S", &tm);
    char out[48];
    std::snprintf(out, sizeof out, "%s.%03dZ", buffer, static_cast<int>(ms % 1000));
    return out;
}

std::string allSourcesJson() {
    std::string out = "[";
    for (const auto kind : MonitorConfig::allSources()) {
        if (out.size() > 1) out += ",";
        out += "\"" + std::string(sourceId(kind)) + "\"";
    }
    return out + ",\"someFutureSource\"]";
}

}  // namespace

TEST(RelayEndToEnd, ServesTheFixturesAsTheDesktopReadsThem) {
    const auto temp = makeTempDir("agentspeed-relay");
    const FakeHome home(temp / "home");
    const auto folder = temp / "relay";
    fs::create_directories(folder);

    fixtures::JsonFile parsers(fixtures::fixtureDir() / "parser-expected.json");
    fixtures::JsonFile history(fixtures::fixtureDir() / "history-expected.json");
    ASSERT_TRUE(parsers.ok && history.ok);
    // history-expected.json's prices: the newest table is the app's, the older one is bound to its day in the store.
    const auto tables = history.root()["prices"]["tables"].elements();
    ASSERT_EQ(tables.size(), 2u);
    const auto older = fixtures::readText(fixtures::fixtureDir() / *tables[0].string());
    // One line on the wire: the table's JSON without its formatting.
    const fixtures::JsonFile currentTable(fixtures::fixtureDir() / *tables[1].string());
    ASSERT_TRUE(currentTable.ok);
    const auto current = fixtures::compactJson(currentTable.root());
    {
        auto store = history::Store::open((folder / "history.sqlite").string());
        std::map<std::string, int> bindings;
        for (const auto& [day, version] : history.root()["prices"]["bindings"].members()) bindings[day] = static_cast<int>(*fixtures::optInt(version));
        store->savePriceBindings(bindings, [&](int version) { return version == 1 ? older : std::string(); });
    }
    const auto utc = fixtures::readText("/usr/share/zoneinfo/UTC");
    ASSERT_FALSE(utc.empty()) << "tzdata is needed for the zone of the start line";

    RelayProcess relay(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", folder.string()},
                       {"HOME=" + home.path(), "TZ=" + *parsers.root()["hermes"]["timeZone"].string(), "LC_ALL=C"});
    const auto start = std::string(R"({"t":"start","protocol":1,"todayStartMs":)") + std::to_string(kDayStart) + R"(,"sources":)" +
                       allSourcesJson() + R"(,"zone":{"id":"UTC","tzif":")" + base64(utc) + R"("},"prices":)" + current + R"(,"later":1})";
    ASSERT_TRUE(relay.send(start));

    // Seeding: hello first, then the backlog, then ready and the first status.
    Received received;
    const auto hello = next(relay, kLong);
    ASSERT_TRUE(hello);
    ASSERT_EQ(hello->type(), "hello");
    EXPECT_EQ(fixtures::optInt(hello->root()["protocol"]), 1);
    EXPECT_TRUE(hello->root()["version"].isString());
    EXPECT_TRUE(hello->root()["arch"].equals("x86_64") || hello->root()["arch"].equals("aarch64"));
    bool ready = false;
    while (auto line = next(relay, kLong)) {
        if (line->type() == "ready") {
            ready = true;
            break;
        }
        EXPECT_NE(line->type(), "status") << "status comes after ready";
        received.take(line);
    }
    ASSERT_TRUE(ready);
    const auto status = next(relay, std::chrono::seconds(10));
    ASSERT_TRUE(status);
    ASSERT_EQ(status->type(), "status");
    const auto sources = status->root()["sources"].elements();
    EXPECT_EQ(sources.size(), MonitorConfig::allSources().size());
    for (const auto& s : sources) {
        const auto id = *s["source"].string();
        // The harness, Devin, Qoder IDE, OpenBitFun, MiniMax Code and Alma fixtures are not laid out in this fake home.
        const bool fixtureSource = id != "zcode" && id != "kimi" && id != "grokBuild" && id != "devin" && id != "qoder" && id != "openbitfun" &&
                                   id != "minimaxCode" && id != "alma";
        EXPECT_EQ(s["available"].isTrue(), fixtureSource) << id;
        if (id == "antigravity") {
            EXPECT_TRUE(s["unsupported"].isTrue());
        }
    }
    EXPECT_GT(*fixtures::optInt(status->root()["malformed"]), 0);

    std::set<std::string> absent;
    const auto expected = expectedAgents(parsers.root(), home, absent);
    EXPECT_GT(expected.size(), 70u);
    std::set<std::string> expectedKeys;
    for (const auto& e : expected) {
        expectAgent(e, received, home);
        for (const auto& r : e.want["responses"].elements()) {
            if (inRange(r["endMs"])) expectedKeys.insert(*r["key"].string());
        }
    }
    for (const auto& id : absent) EXPECT_FALSE(received.agents.contains(id)) << home.toFixture(id);
    std::set<std::string> sentKeys;
    for (const auto& [key, line] : received.responses) sentKeys.insert(key);
    EXPECT_EQ(sentKeys, expectedKeys);
    EXPECT_GT(received.progress, 0);

    // A ping is answered with the host's clock.
    ASSERT_TRUE(relay.send(R"({"t":"ping","id":42})"));
    LinePtr clock;
    while (auto line = next(relay, std::chrono::seconds(10))) {
        if (line->type() == "clock") {
            clock = line;
            break;
        }
        received.take(line);
    }
    ASSERT_TRUE(clock);
    EXPECT_EQ(fixtures::optInt(clock->root()["id"]), 42);
    EXPECT_TRUE(relay::validTime(*fixtures::optInt(clock->root()["now"])));

    // History (8.2): every day goes out for an empty request, exactly as history-expected.json says.
    ASSERT_TRUE(relay.send(R"({"t":"history","digests":{}})"));
    const auto answer = readHistory(relay);
    ASSERT_TRUE(answer.done);
    EXPECT_EQ(fixtures::optInt(answer.done->root()["days"]), static_cast<std::int64_t>(answer.days.size()));
    EXPECT_GT(*fixtures::optInt(answer.done->root()["analyzed"]), 0);
    std::map<std::string, LinePtr> days;
    for (const auto& d : answer.days) days[*d->root()["day"].string() + "/" + *d->root()["source"].string()] = d;
    const auto rows = history.root()["days"].elements();
    EXPECT_EQ(days.size(), rows.size());
    for (const auto& row : rows) {
        const auto key = *row["date"].string() + "/" + *row["source"].string();
        SCOPED_TRACE(key);
        ASSERT_TRUE(days.contains(key));
        expectDay(days[key]->root()["aggregate"], row);
    }
    std::map<std::string, json::Value> records;
    for (const auto& [key, lines] : answer.perf) {
        for (const auto& line : lines) records[key + "/" + *line->root()["model"].string()] = line->root()["record"];
    }
    const auto perfRows = history.root()["perf"].elements();
    EXPECT_EQ(records.size(), perfRows.size());
    for (const auto& row : perfRows) {
        const auto key = *row["day"].string() + "/" + *row["source"].string() + "/" + *row["model"].string();
        SCOPED_TRACE(key);
        ASSERT_TRUE(records.contains(key));
        expectRecord(records[key], row);
    }
    // The digest covers the aggregate's exact text and its records' texts.
    std::string digests = "{";
    for (const auto& [key, line] : days) {
        std::vector<std::pair<std::string, std::string>> perf;
        if (const auto it = answer.perf.find(key); it != answer.perf.end()) {
            for (const auto& p : it->second) perf.emplace_back(*p->root()["model"].string(), std::string(p->root()["record"].raw()));
        }
        EXPECT_TRUE(std::is_sorted(perf.begin(), perf.end(), [](const auto& a, const auto& b) { return a.first < b.first; })) << key;
        const auto digest = *line->root()["digest"].string();
        EXPECT_EQ(digest, relay::digestOf(line->root()["aggregate"].raw(), perf)) << key;
        if (digests.size() > 1) digests += ",";
        digests += "\"" + key + "\":\"" + digest + "\"";
    }
    digests += "}";

    // The digests it returned: nothing to send.
    ASSERT_TRUE(relay.send(R"({"t":"history","digests":)" + digests + "}"));
    const auto again = readHistory(relay);
    ASSERT_TRUE(again.done);
    EXPECT_TRUE(again.days.empty());
    EXPECT_EQ(fixtures::optInt(again.done->root()["days"]), 0);

    // Live (5.5): a session written now is a live response with its completion, its agent and, with the watch on,
    // its tool call.
    ASSERT_TRUE(relay.send(R"({"t":"watch","on":true})"));
    const auto now = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
    const auto live = home.path() + "/.codex/sessions/2026/10/20/rollout-2026-10-20T23-00-00-live.jsonl";
    {
        std::ofstream out(live);
        out << R"({"timestamp":")" << isoOf(now - 5000)
            << R"(","type":"session_meta","payload":{"id":"thread-live","timestamp":")" << isoOf(now - 5000)
            << R"(","cwd":"/srv/work/live-project","originator":"codex_cli_rs","cli_version":"0.170.0","source":"cli","model_provider":"openai"}})" << "\n";
        out << R"({"timestamp":")" << isoOf(now - 4900) << R"(","type":"turn_context","payload":{"cwd":"/srv/work/live-project","model":"gpt-6.1-sol"}})" << "\n";
        out << R"({"timestamp":")" << isoOf(now - 4000)
            << R"(","type":"response_item","payload":{"type":"function_call","name":"exec_command","arguments":"{\"cmd\":\"make\"}","call_id":"call-live"}})" << "\n";
        out << R"({"timestamp":")" << isoOf(now - 3990)
            << R"(","type":"token_usage_record","payload":{"thread_id":"thread-live","response_id":"resp-live-1","usage":{"input_tokens":900,"cached_input_tokens":100,"output_tokens":120,"reasoning_output_tokens":10,"total_tokens":1020}}})" << "\n";
        out << R"({"timestamp":")" << isoOf(now - 2000)
            << R"(","type":"response_item","payload":{"type":"function_call_output","call_id":"call-live","output":"{\"exit_code\":0}"}})" << "\n";
    }
    LinePtr liveResponse, liveTool;
    bool liveAgent = false;
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(30);
    while ((!liveResponse || !liveTool || !liveAgent) && std::chrono::steady_clock::now() < deadline) {
        auto line = next(relay, std::chrono::seconds(30));
        if (!line) break;
        received.take(line);
        if (line->type() == "response" && line->root()["r"]["key"].equals("resp-live-1")) liveResponse = line;
        if (line->type() == "tool" && line->root()["agent"].equals(live)) liveTool = line;
        if (line->type() == "agent" && line->root()["a"]["id"].equals(live)) liveAgent = true;
    }
    ASSERT_TRUE(liveResponse);
    EXPECT_TRUE(liveResponse->root()["completion"].isTrue());
    EXPECT_TRUE(liveResponse->root()["project"].equals("live-project"));
    EXPECT_EQ(fixtures::optInt(liveResponse->root()["r"]["output"]), 120);
    ASSERT_TRUE(liveTool);
    EXPECT_FALSE(liveTool->root()["seeded"].isTrue());
    EXPECT_TRUE(liveTool->root()["failed"].isBool() && !liveTool->root()["failed"].isTrue());
    ASSERT_TRUE(liveAgent);
    EXPECT_TRUE(received.agents.at(live)->root()["a"]["cwd"].equals("/srv/work/live-project"));

    // Only the relay's own files were written in its folder (REMOTE 9).
    for (const auto& name : fixtures::listFiles(folder)) {
        EXPECT_TRUE(name == "zone.tzif" || name.rfind("history.sqlite", 0) == 0) << name;
    }
    EXPECT_EQ(fixtures::readText(folder / "zone.tzif"), utc);

    // The end of input ends the relay with status 0.
    relay.closeInput();
    EXPECT_EQ(relay.wait(std::chrono::seconds(15)), 0);
    fs::remove_all(temp);
}

// METRICS 4.21 on a remote host: the relay reads OpenBitFun's automatic ledger (`~/.config/openbitfun`) and home
// (`~/.openbitfun`), laid out from spec/fixtures/openbitfun, as openbitfun-expected.json's `history` scenario reads them.
TEST(RelayEndToEnd, ReadsOpenBitFunFromItsAutomaticFolders) {
    const auto temp = makeTempDir("agentspeed-relay-obf");
    const FakeHome home(temp / "home",
                        {{"openbitfun/home/Library/Application Support/openbitfun", ".config/openbitfun"},
                         {"openbitfun/home/.openbitfun", ".openbitfun"}},
                        "openbitfun-expected.json");
    const auto folder = temp / "relay";
    fs::create_directories(folder);
    fixtures::JsonFile expected(fixtures::fixtureDir() / "openbitfun-expected.json");
    ASSERT_TRUE(expected.ok);
    const auto scenario = expected.root()["scenarios"]["history"];
    const auto utc = fixtures::readText("/usr/share/zoneinfo/UTC");
    ASSERT_FALSE(utc.empty()) << "tzdata is needed for the zone of the start line";
    fixtures::JsonFile history(fixtures::fixtureDir() / "history-expected.json");
    ASSERT_TRUE(history.ok);
    const fixtures::JsonFile table(fixtures::fixtureDir() / *history.root()["prices"]["tables"].elements().back().string());
    ASSERT_TRUE(table.ok);

    // 2026-11-20 UTC: the startup window leaves out the ledger files written before it and the records ending before it.
    constexpr std::int64_t kObfDayStart = 1795132800000;
    constexpr std::int64_t kSince = kObfDayStart - 15 * 60'000;
    RelayProcess relay(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", folder.string()},
                       {"HOME=" + home.path(), "TZ=UTC", "LC_ALL=C"});
    ASSERT_TRUE(relay.send(std::string(R"({"t":"start","protocol":1,"todayStartMs":)") + std::to_string(kObfDayStart) +
                           R"(,"sources":["openbitfun"],"zone":{"id":"UTC","tzif":")" + base64(utc) + R"("},"prices":)" +
                           fixtures::compactJson(table.root()) + R"(,"later":1})"));
    Received received;
    bool ready = false;
    while (auto line = next(relay, kLong)) {
        if (line->type() == "ready") {
            ready = true;
            break;
        }
        received.take(line);
    }
    ASSERT_TRUE(ready);
    const auto status = next(relay, std::chrono::seconds(10));
    ASSERT_TRUE(status);
    ASSERT_EQ(status->type(), "status");
    const auto sources = status->root()["sources"].elements();
    ASSERT_EQ(sources.size(), 1u);
    EXPECT_TRUE(sources[0]["source"].equals("openbitfun"));
    EXPECT_TRUE(sources[0]["available"].isTrue());
    EXPECT_EQ(fixtures::optInt(status->root()["malformed"]), 4) << "the files of 2026-11-20 and 2026-11-21";

    // Every agent with a response in the window, with its fields; no response outside it is sent.
    std::set<std::string> wantKeys;
    for (const auto& [id, want] : scenario["agents"].members()) {
        std::vector<json::Value> responses;
        for (const auto& r : want["responses"].elements()) {
            if (*r["endMs"].truncated() >= kSince) responses.push_back(r);
        }
        if (responses.empty()) continue;
        SCOPED_TRACE(id);
        const auto agentId = *home.toHome(id);
        const auto agent = received.agents.find(agentId);
        ASSERT_NE(agent, received.agents.end());
        const auto a = agent->second->root()["a"];
        EXPECT_TRUE(a["source"].equals("openbitfun"));
        EXPECT_EQ(fixtures::optString(a["project"]), fixtures::optString(want["project"]));
        EXPECT_EQ(fixtures::optString(a["model"]), fixtures::optString(want["model"]));
        EXPECT_EQ(fixtures::optString(a["cwd"]), fixtures::optString(want["cwdPath"]));
        EXPECT_EQ(a["subagent"].isTrue(), want["isSubagent"].isTrue());
        EXPECT_EQ(*a["phase"].string(), *want["phase"].string());
        EXPECT_EQ(fixtures::optInt(a["inFlightStartMs"]), fixtures::optInt(want["inFlightStartMs"]));
        EXPECT_EQ(fixtures::optInt(a["lastLineMs"]), fixtures::optInt(want["lastLineMs"]));
        const auto parent = received.parents.find(agentId);
        EXPECT_EQ(parent == received.parents.end() ? std::nullopt : std::optional<std::string>(home.toFixture(parent->second)),
                  fixtures::optString(want["parentId"]));
        for (const auto& r : responses) {
            const auto key = *r["key"].string();
            wantKeys.insert(key);
            const auto line = received.responses.find(key);
            ASSERT_NE(line, received.responses.end()) << key;
            EXPECT_TRUE(line->second->root()["r"]["agent"].equals(agentId)) << key;
            expectResponse(line->second->root()["r"], r);
        }
    }
    std::set<std::string> sentKeys;
    for (const auto& [key, line] : received.responses) sentKeys.insert(key);
    EXPECT_EQ(sentKeys, wantKeys);

    // History (8.2): every ledger date, as the scenario's UTC days.
    ASSERT_TRUE(relay.send(R"({"t":"history","digests":{}})"));
    const auto answer = readHistory(relay);
    ASSERT_TRUE(answer.done);
    std::map<std::string, LinePtr> days;
    for (const auto& d : answer.days) {
        EXPECT_TRUE(d->root()["source"].equals("openbitfun"));
        days[*d->root()["day"].string()] = d;
    }
    const auto wantDays = scenario["history"].members();
    EXPECT_EQ(days.size(), wantDays.size());
    for (const auto& [day, want] : wantDays) {
        SCOPED_TRACE(day);
        ASSERT_TRUE(days.contains(day));
        const auto got = days[day]->root()["aggregate"];
        for (const char* field : {"requests", "input", "cachedInput", "cacheWriteInput", "output", "reasoning", "measuredOutput", "measuredMs",
                                  "agents"}) {
            EXPECT_EQ(fixtures::optInt(got[field]), fixtures::optInt(want[field])) << field;
        }
        std::map<std::string, std::vector<std::int64_t>> gotModels, wantModels;
        for (const auto& [name, m] : got["models"].members()) {
            gotModels[name] = {*m.at(0).truncated(), *m.at(1).truncated(), *m.at(2).truncated(), *m.at(3).truncated()};
        }
        for (const auto& [name, m] : want["models"].members()) {
            wantModels[name] = {*m["requests"].truncated(), *m["output"].truncated(), *m["measuredOutput"].truncated(), *m["measuredMs"].truncated()};
        }
        EXPECT_EQ(gotModels, wantModels);
    }

    relay.closeInput();
    EXPECT_EQ(relay.wait(std::chrono::seconds(15)), 0);
    // Reading changed nothing in OpenBitFun's folders.
    for (const auto& name : fixtures::listFiles(fs::path(home.path()) / ".openbitfun")) EXPECT_EQ(name.find(".tmp"), std::string::npos) << name;
    fs::remove_all(temp);
}

// METRICS 4.24 on a remote host: the relay reads MiniMax Code's data folder (`~/.minimax`) and its profile folder
// (`~/.minimax-work`), laid out from spec/fixtures/minimax, as minimax-expected.json's `startup` and `history` scenarios
// read them.
TEST(RelayEndToEnd, ReadsMiniMaxCodeFromItsDataAndProfileFolders) {
    const auto temp = makeTempDir("agentspeed-relay-minimax");
    const FakeHome home(temp / "home", {{"minimax/home/.minimax", ".minimax"}, {"minimax/home/.minimax-work", ".minimax-work"}},
                        "minimax-expected.json");
    const auto folder = temp / "relay";
    fs::create_directories(folder);
    fixtures::JsonFile expected(fixtures::fixtureDir() / "minimax-expected.json");
    ASSERT_TRUE(expected.ok);
    const auto startup = expected.root()["scenarios"]["startup"];
    const auto utc = fixtures::readText("/usr/share/zoneinfo/UTC");
    ASSERT_FALSE(utc.empty()) << "tzdata is needed for the zone of the start line";
    fixtures::JsonFile history(fixtures::fixtureDir() / "history-expected.json");
    ASSERT_TRUE(history.ok);
    const fixtures::JsonFile table(fixtures::fixtureDir() / *history.root()["prices"]["tables"].elements().back().string());
    ASSERT_TRUE(table.ok);

    const auto dayStart = *startup["sinceMs"].truncated() + 15 * 60'000;
    RelayProcess relay(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", folder.string()}, {"HOME=" + home.path(), "TZ=UTC", "LC_ALL=C"});
    ASSERT_TRUE(relay.send(std::string(R"({"t":"start","protocol":1,"todayStartMs":)") + std::to_string(dayStart) +
                           R"(,"sources":["minimaxCode"],"zone":{"id":"UTC","tzif":")" + base64(utc) + R"("},"prices":)" +
                           fixtures::compactJson(table.root()) + R"(,"later":1})"));
    Received received;
    bool ready = false;
    while (auto line = next(relay, kLong)) {
        if (line->type() == "ready") {
            ready = true;
            break;
        }
        received.take(line);
    }
    ASSERT_TRUE(ready);
    const auto status = next(relay, std::chrono::seconds(10));
    ASSERT_TRUE(status);
    ASSERT_EQ(status->type(), "status");
    const auto sources = status->root()["sources"].elements();
    ASSERT_EQ(sources.size(), 1u);
    EXPECT_TRUE(sources[0]["source"].equals("minimaxCode"));
    EXPECT_TRUE(sources[0]["available"].isTrue());
    EXPECT_EQ(fixtures::optInt(status->root()["malformed"]), 3) << "the failed turn's broken rows";

    // Every agent of the startup read with its fields and tool calls, and every response.
    std::set<std::string> wantKeys;
    for (const auto& [id, want] : startup["agents"].members()) {
        SCOPED_TRACE(id);
        const auto agentId = *home.toHome(id);
        const auto agent = received.agents.find(agentId);
        ASSERT_NE(agent, received.agents.end());
        const auto a = agent->second->root()["a"];
        EXPECT_TRUE(a["source"].equals("minimaxCode"));
        EXPECT_EQ(fixtures::optString(a["project"]), fixtures::optString(want["project"]));
        EXPECT_EQ(fixtures::optString(a["model"]), fixtures::optString(want["model"]));
        EXPECT_EQ(fixtures::optString(a["cwd"]), fixtures::optString(want["cwdPath"]));
        EXPECT_EQ(a["subagent"].isTrue(), want["isSubagent"].isTrue());
        EXPECT_EQ(*a["phase"].string(), *want["phase"].string());
        EXPECT_EQ(fixtures::optInt(a["inFlightStartMs"]), fixtures::optInt(want["inFlightStartMs"]));
        EXPECT_EQ(fixtures::optInt(a["lastLineMs"]), fixtures::optInt(want["lastLineMs"]));
        const auto parent = received.parents.find(agentId);
        EXPECT_EQ(parent == received.parents.end() ? std::nullopt : std::optional<std::string>(home.toFixture(parent->second)),
                  fixtures::optString(want["parentId"]));
        for (const auto& r : want["responses"].elements()) {
            const auto key = *r["key"].string();
            wantKeys.insert(key);
            const auto line = received.responses.find(key);
            ASSERT_NE(line, received.responses.end()) << key;
            EXPECT_TRUE(line->second->root()["r"]["agent"].equals(agentId)) << key;
            expectResponse(line->second->root()["r"], r);
        }
        const auto actions = a["actions"].elements();
        const auto wantActions = want["actions"].elements();
        ASSERT_EQ(actions.size(), wantActions.size());
        for (std::size_t i = 0; i < actions.size(); ++i) {
            EXPECT_TRUE(actions[i]["tool"].equals(*wantActions[i]["tool"].string()));
            EXPECT_TRUE(actions[i]["digest"].equals(*wantActions[i]["digest"].string()));
            EXPECT_EQ(fixtures::optInt(actions[i]["callMs"]), fixtures::optInt(wantActions[i]["callMs"]));
            EXPECT_EQ(fixtures::optInt(actions[i]["resultMs"]), fixtures::optInt(wantActions[i]["resultMs"]));
            EXPECT_EQ(actions[i]["failed"].isTrue(), wantActions[i]["failed"].isTrue());
            EXPECT_TRUE(actions[i]["seeded"].isTrue());
        }
    }
    std::set<std::string> sentKeys;
    for (const auto& [key, line] : received.responses) sentKeys.insert(key);
    EXPECT_EQ(sentKeys, wantKeys);

    // History (8.2): every session of both databases, by UTC day.
    std::map<std::string, std::pair<std::int64_t, std::int64_t>> wantDays;
    for (const auto& [id, want] : expected.root()["scenarios"]["history"]["agents"].members()) {
        for (const auto& r : want["responses"].elements()) {
            auto& day = wantDays[isoOf(*r["endMs"].truncated()).substr(0, 10)];
            ++day.first;
            day.second += *r["output"].truncated();
        }
    }
    ASSERT_TRUE(relay.send(R"({"t":"history","digests":{}})"));
    const auto answer = readHistory(relay);
    ASSERT_TRUE(answer.done);
    std::map<std::string, std::pair<std::int64_t, std::int64_t>> gotDays;
    for (const auto& d : answer.days) {
        EXPECT_TRUE(d->root()["source"].equals("minimaxCode"));
        const auto aggregate = d->root()["aggregate"];
        gotDays[*d->root()["day"].string()] = {*fixtures::optInt(aggregate["requests"]), *fixtures::optInt(aggregate["output"])};
    }
    EXPECT_EQ(gotDays, wantDays);

    relay.closeInput();
    EXPECT_EQ(relay.wait(std::chrono::seconds(15)), 0);
    // Reading created nothing next to the databases.
    for (const auto& name : fixtures::listFiles(fs::path(home.path()))) {
        EXPECT_FALSE(name.ends_with("-wal") || name.ends_with("-shm") || name.ends_with("-journal")) << name;
    }
    fs::remove_all(temp);
}

// METRICS 4.25 on a remote host: the relay reads the data folder of Alma's desktop app (`~/.config/alma`), then the one of
// its headless server (`~/.local/share/alma`), as alma-expected.json's `startup` scenario reads a database and its copy.
TEST(RelayEndToEnd, ReadsAlmaFromItsDesktopAndServerFolders) {
    const auto temp = makeTempDir("agentspeed-relay-alma");
    const FakeHome home(temp / "home", {{"alma/data", ".config/alma"}, {"alma/copy", ".local/share/alma"}}, "alma-expected.json");
    const auto folder = temp / "relay";
    fs::create_directories(folder);
    fixtures::JsonFile expected(fixtures::fixtureDir() / "alma-expected.json");
    ASSERT_TRUE(expected.ok);
    const auto startup = expected.root()["scenarios"]["startup"];
    const auto utc = fixtures::readText("/usr/share/zoneinfo/UTC");
    ASSERT_FALSE(utc.empty()) << "tzdata is needed for the zone of the start line";
    fixtures::JsonFile history(fixtures::fixtureDir() / "history-expected.json");
    ASSERT_TRUE(history.ok);
    const fixtures::JsonFile table(fixtures::fixtureDir() / *history.root()["prices"]["tables"].elements().back().string());
    ASSERT_TRUE(table.ok);

    const auto dayStart = *startup["sinceMs"].truncated() + 15 * 60'000;
    RelayProcess relay(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", folder.string()}, {"HOME=" + home.path(), "TZ=UTC", "LC_ALL=C"});
    ASSERT_TRUE(relay.send(std::string(R"({"t":"start","protocol":1,"todayStartMs":)") + std::to_string(dayStart) +
                           R"(,"sources":["alma"],"zone":{"id":"UTC","tzif":")" + base64(utc) + R"("},"prices":)" +
                           fixtures::compactJson(table.root()) + R"(,"later":1})"));
    Received received;
    bool ready = false;
    while (auto line = next(relay, kLong)) {
        if (line->type() == "ready") {
            ready = true;
            break;
        }
        received.take(line);
    }
    ASSERT_TRUE(ready);
    const auto status = next(relay, std::chrono::seconds(10));
    ASSERT_TRUE(status);
    ASSERT_EQ(status->type(), "status");
    const auto sources = status->root()["sources"].elements();
    ASSERT_EQ(sources.size(), 1u);
    EXPECT_TRUE(sources[0]["source"].equals("alma"));
    EXPECT_TRUE(sources[0]["available"].isTrue());

    std::set<std::string> wantKeys, wantAgents, sentAgents;
    std::int64_t malformed = 0;
    const auto expectResponses = [&](const json::Value& list) {
        for (const auto& r : list.elements()) {
            const auto key = *r["key"].string();
            SCOPED_TRACE(key);
            wantKeys.insert(key);
            const auto line = received.responses.find(key);
            ASSERT_NE(line, received.responses.end());
            EXPECT_TRUE(line->second->root()["r"]["agent"].equals(*home.toHome(*r["agentId"].string())));
            expectResponse(line->second->root()["r"], r);
        }
    };
    for (const auto& [id, want] : startup["agents"].members()) {
        SCOPED_TRACE(id);
        const auto agentId = *home.toHome(id);
        wantAgents.insert(agentId);
        malformed += *want["malformedLines"].truncated();
        const auto agent = received.agents.find(agentId);
        ASSERT_NE(agent, received.agents.end());
        const auto a = agent->second->root()["a"];
        EXPECT_TRUE(a["source"].equals("alma"));
        EXPECT_EQ(fixtures::optString(a["project"]), fixtures::optString(want["project"]));
        EXPECT_EQ(fixtures::optString(a["model"]), fixtures::optString(want["model"]));
        EXPECT_EQ(fixtures::optString(a["cwd"]), fixtures::optString(want["cwdPath"]));
        EXPECT_EQ(a["subagent"].isTrue(), want["isSubagent"].isTrue());
        EXPECT_EQ(*a["phase"].string(), *want["phase"].string());
        EXPECT_EQ(fixtures::optInt(a["inFlightStartMs"]), fixtures::optInt(want["inFlightStartMs"]));
        EXPECT_EQ(fixtures::optInt(a["lastLineMs"]), fixtures::optInt(want["lastLineMs"]));
        const auto parent = received.parents.find(agentId);
        EXPECT_EQ(parent == received.parents.end() ? std::nullopt : std::optional<std::string>(home.toFixture(parent->second)),
                  fixtures::optString(want["parentId"]));
        expectResponses(want["responses"]);
    }
    // Calls of no tracked agent count too; those without a thread name no agent the relay sends.
    expectResponses(startup["others"]);
    for (const auto& [id, line] : received.agents) sentAgents.insert(id);
    EXPECT_EQ(sentAgents, wantAgents);
    std::set<std::string> sentKeys;
    for (const auto& [key, line] : received.responses) sentKeys.insert(key);
    EXPECT_EQ(sentKeys, wantKeys);
    EXPECT_EQ(fixtures::optInt(status->root()["malformed"]), malformed);

    // History (8.2): the days this computer's analysis makes of the same databases.
    using Totals = std::tuple<std::int64_t, std::int64_t, std::int64_t>;
    std::map<std::string, Totals> wantDays, gotDays;
    {
        const std::set<SourceKind> only{SourceKind::Alma};
        const auto store = history::Store::open((temp / "local.sqlite").string());
        history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
        const auto none = [](const std::string&) -> std::optional<std::string> { return std::nullopt; };
        analyzer.run(SourceLocations::resolve(LocationLists(), none, home.path()), only, TimeZone::utc(), "UTC");
        for (const auto& day : analyzer.days(&only)) wantDays[day.key.day] = {day.totals.requests, day.totals.output, day.totals.agents};
    }
    ASSERT_FALSE(wantDays.empty());
    ASSERT_TRUE(relay.send(R"({"t":"history","digests":{}})"));
    const auto answer = readHistory(relay);
    ASSERT_TRUE(answer.done);
    for (const auto& d : answer.days) {
        EXPECT_TRUE(d->root()["source"].equals("alma"));
        const auto aggregate = d->root()["aggregate"];
        gotDays[*d->root()["day"].string()] = {*fixtures::optInt(aggregate["requests"]), *fixtures::optInt(aggregate["output"]),
                                               *fixtures::optInt(aggregate["agents"])};
    }
    EXPECT_EQ(gotDays, wantDays);

    relay.closeInput();
    EXPECT_EQ(relay.wait(std::chrono::seconds(15)), 0);
    // Reading created nothing next to the databases.
    for (const auto& name : fixtures::listFiles(fs::path(home.path()))) {
        EXPECT_FALSE(name.ends_with("-wal") || name.ends_with("-shm") || name.ends_with("-journal")) << name;
    }
    fs::remove_all(temp);
}

// METRICS 4.13 on a remote host: the relay reads the sessions of PI-Desktop's headless runtime (`~/.pi-desktop`), with their
// projects and effort from `pi.sqlite`, as pi-desktop-expected.json does.
TEST(RelayEndToEnd, ReadsPiDesktopsSessions) {
    const auto temp = makeTempDir("agentspeed-relay-pidesktop");
    const FakeHome home(temp / "home", {{"pi-desktop/data", ".pi-desktop"}}, "pi-desktop-expected.json");
    const auto folder = temp / "relay";
    fs::create_directories(folder);
    fixtures::JsonFile expected(fixtures::fixtureDir() / "pi-desktop-expected.json");
    ASSERT_TRUE(expected.ok);
    constexpr std::int64_t kSessionDay = 1796169600000;  // 2026-12-02T00:00:00Z
    std::int64_t second = 0;
    for (const auto& name : expected.root()["order"].elements()) setMtime(*home.toHome(*name.string()), kSessionDay + ++second * 1000);
    const auto utc = fixtures::readText("/usr/share/zoneinfo/UTC");
    ASSERT_FALSE(utc.empty()) << "tzdata is needed for the zone of the start line";
    fixtures::JsonFile history(fixtures::fixtureDir() / "history-expected.json");
    ASSERT_TRUE(history.ok);
    const fixtures::JsonFile table(fixtures::fixtureDir() / *history.root()["prices"]["tables"].elements().back().string());
    ASSERT_TRUE(table.ok);

    RelayProcess relay(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", folder.string()}, {"HOME=" + home.path(), "TZ=UTC", "LC_ALL=C"});
    ASSERT_TRUE(relay.send(std::string(R"({"t":"start","protocol":1,"todayStartMs":)") + std::to_string(kSessionDay) +
                           R"(,"sources":["pi"],"zone":{"id":"UTC","tzif":")" + base64(utc) + R"("},"prices":)" +
                           fixtures::compactJson(table.root()) + R"(,"later":1})"));
    Received received;
    bool ready = false;
    while (auto line = next(relay, kLong)) {
        if (line->type() == "ready") {
            ready = true;
            break;
        }
        received.take(line);
    }
    ASSERT_TRUE(ready);
    std::set<std::string> wantKeys, sentKeys;
    for (const auto& [name, want] : expected.root()["files"].members()) {
        SCOPED_TRACE(name);
        const auto id = *home.toHome(name);
        const auto agent = received.agents.find(id);
        ASSERT_NE(agent, received.agents.end());
        const auto a = agent->second->root()["a"];
        EXPECT_TRUE(a["source"].equals("pi"));
        EXPECT_EQ(fixtures::optString(a["project"]), fixtures::optString(want["project"]));
        EXPECT_EQ(fixtures::optString(a["model"]), fixtures::optString(want["model"]));
        EXPECT_FALSE(a["subagent"].isTrue());
        EXPECT_EQ(*a["phase"].string(), *want["phase"].string());
        EXPECT_EQ(fixtures::optInt(a["inFlightStartMs"]), fixtures::optInt(want["inFlightStartMs"]));
        EXPECT_EQ(fixtures::optInt(a["lastLineMs"]), fixtures::optInt(want["lastLineMs"]));
        fixtures::expectCurrent(modesOf(a["modes"]), modesOf(a["sessionModes"]), modesOf(a["configuredModes"]), want);
        EXPECT_EQ(a["actions"].size(), want["actions"].size());
        for (const auto& r : want["responses"].elements()) {
            // The relay sends what ended today; the reporter's session is of January.
            if (*r["endMs"].truncated() < kSessionDay) continue;
            const auto key = *r["key"].string();
            wantKeys.insert(key);
            const auto line = received.responses.find(key);
            ASSERT_NE(line, received.responses.end()) << key;
            EXPECT_TRUE(line->second->root()["r"]["agent"].equals(id)) << key;
            expectResponse(line->second->root()["r"], r);
        }
    }
    for (const auto& [key, line] : received.responses) sentKeys.insert(key);
    EXPECT_EQ(sentKeys, wantKeys);
    relay.closeInput();
    EXPECT_EQ(relay.wait(std::chrono::seconds(15)), 0);
    fs::remove_all(temp);
}

// METRICS 4.8 on a remote host: the automatic Antigravity entry reads T3 Code's stores below `~/.t3`, here one instance
// holding the CLI store's fixtures (and their config file), and skips an instance without `conversations` and a linked
// instance folder.
TEST(RelayEndToEnd, ReadsT3CodesAntigravityStores) {
    const auto temp = makeTempDir("agentspeed-relay-t3");
    const std::string providers = ".t3/userdata/providers/antigravity/";
    const auto instance = providers + std::string(64, 'f');
    const FakeHome home(temp / "home",
                        {{"antigravity/antigravity-cli", instance + "/antigravity-acp"}, {"antigravity/config", instance + "/config"}},
                        "parser-expected.json");
    fs::create_directories(fs::path(home.path()) / providers / "0-without-conversations" / "antigravity-acp");
    fs::create_directory_symlink(fs::path(home.path()) / instance, fs::path(home.path()) / providers / "1-link");
    const auto folder = temp / "relay";
    fs::create_directories(folder);
    fixtures::JsonFile parsers(fixtures::fixtureDir() / "parser-expected.json");
    fixtures::JsonFile history(fixtures::fixtureDir() / "history-expected.json");
    ASSERT_TRUE(parsers.ok && history.ok);
    const fixtures::JsonFile table(fixtures::fixtureDir() / *history.root()["prices"]["tables"].elements().back().string());
    ASSERT_TRUE(table.ok);
    const auto utc = fixtures::readText("/usr/share/zoneinfo/UTC");
    ASSERT_FALSE(utc.empty()) << "tzdata is needed for the zone of the start line";

    RelayProcess relay(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", folder.string()}, {"HOME=" + home.path(), "TZ=UTC", "LC_ALL=C"});
    ASSERT_TRUE(relay.send(std::string(R"({"t":"start","protocol":1,"todayStartMs":)") + std::to_string(kDayStart) +
                           R"(,"sources":["antigravity"],"zone":{"id":"UTC","tzif":")" + base64(utc) + R"("},"prices":)" +
                           fixtures::compactJson(table.root()) + R"(,"later":1})"));
    Received received;
    bool ready = false;
    while (auto line = next(relay, kLong)) {
        if (line->type() == "ready") {
            ready = true;
            break;
        }
        received.take(line);
    }
    ASSERT_TRUE(ready);
    const auto status = next(relay, std::chrono::seconds(10));
    ASSERT_TRUE(status);
    ASSERT_EQ(status->type(), "status");
    const auto sources = status->root()["sources"].elements();
    ASSERT_EQ(sources.size(), 1u);
    EXPECT_TRUE(sources[0]["source"].equals("antigravity"));
    EXPECT_TRUE(sources[0]["available"].isTrue());

    std::size_t agents = 0;
    std::set<std::string> expectedKeys;
    for (const auto& [relative, want] : parsers.root()["antigravity"]["databases"].members()) {
        if (relative.rfind("antigravity/antigravity-cli/", 0) != 0) continue;
        const auto id = *home.toHome(relative);
        EXPECT_NE(id.find("/antigravity-acp/conversations/"), std::string::npos) << id;
        if (want["unsupported"].isTrue()) {
            EXPECT_FALSE(received.agents.contains(id)) << relative;
            continue;
        }
        ++agents;
        expectAgent({id, want}, received, home);
        for (const auto& r : want["responses"].elements()) {
            if (inRange(r["endMs"])) expectedKeys.insert(*r["key"].string());
        }
    }
    EXPECT_GT(agents, 2u);
    EXPECT_EQ(received.agents.size(), agents) << "neither the linked instance nor the one without conversations";
    std::set<std::string> sentKeys;
    for (const auto& [key, line] : received.responses) sentKeys.insert(key);
    EXPECT_EQ(sentKeys, expectedKeys);

    relay.closeInput();
    EXPECT_EQ(relay.wait(std::chrono::seconds(15)), 0);
    fs::remove_all(temp);
}

TEST(RelayEndToEnd, PrintsItsVersionAndRefusesAnythingElse) {
    const auto [code, out] = runToEnd(AGENTSPEED_RELAY_BINARY, {"--version"});
    EXPECT_EQ(code, 0);
    EXPECT_EQ(out.rfind("agent-speed-relay ", 0), 0u) << out;
    EXPECT_NE(out.find(" protocol 1\n"), std::string::npos) << out;
    EXPECT_EQ(runToEnd(AGENTSPEED_RELAY_BINARY, {}).first, 2);
    EXPECT_EQ(runToEnd(AGENTSPEED_RELAY_BINARY, {"serve"}).first, 2);
    EXPECT_EQ(runToEnd(AGENTSPEED_RELAY_BINARY, {"serve", "--folder", ""}).first, 2);
    EXPECT_EQ(runToEnd(AGENTSPEED_RELAY_BINARY, {"--help"}).first, 2);
}
