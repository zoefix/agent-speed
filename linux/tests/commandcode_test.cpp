#include <gtest/gtest.h>
#include <fcntl.h>
#include <sys/stat.h>

#include <algorithm>
#include <chrono>
#include <fstream>
#include <map>
#include <tuple>

#include "agentspeed/actions.hpp"
#include "agentspeed/commandcode.hpp"
#include "agentspeed/commandcode_parser.hpp"
#include "agentspeed/discovery.hpp"
#include "agentspeed/fs_util.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/perf.hpp"
#include "agentspeed/report_body.hpp"
#include "agentspeed/tailer.hpp"
#include "agentspeed/traffic.hpp"
#include "devin_test_support.hpp"
#include "fixture_support.hpp"

// Command Code (METRICS 4.22): its root and location list, discovery, the parser's rules the shared fixtures leave
// out, a read that starts past the header, the monitor and traffic. parser_fixture_test and history_test replay the
// fixtures themselves.
using namespace agentspeed;
using devin_test::TempDir;
namespace fs = std::filesystem;

namespace {

const std::int64_t kNowMs =
    std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
const std::int64_t kTodayStartMs = kNowMs - 2 * 3'600'000;

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

class Collector : public ResponseSink {
public:
    void onResponse(const ParsedResponse& response, bool) override {
        if (!byKey.contains(response.key)) order.push_back(response.key);
        byKey[response.key] = response;
    }
    std::vector<std::string> order;
    std::map<std::string, ParsedResponse> byKey;
};

std::string iso(std::int64_t ms) { return report::formatInstant(ms); }

std::string header(std::int64_t ms, int version = 3, const std::string& cwd = "/w/nova") {
    return R"({"type":"session","version":)" + std::to_string(version) + R"(,"id":"s1","timestamp":")" + iso(ms) +
           R"(","cwd":")" + cwd + R"("})";
}

std::string prompt(const std::string& id, std::int64_t ms) {
    return R"({"type":"message","id":")" + id + R"(","timestamp":")" + iso(ms) +
           R"(","message":{"role":"user","content":[{"type":"text","text":"go"}],"meta":{"source":"user","createdAt":)" +
           std::to_string(ms) + "}}}";
}

// An assistant entry written at `ms` whose stream ended 100 ms earlier; `extra` adds members such as `"model":"…"`.
std::string response(const std::string& id, std::int64_t ms, const std::string& usage, const std::string& extra = "") {
    return R"({"type":"message","id":")" + id + R"(","timestamp":")" + iso(ms) +
           R"(","message":{"role":"assistant","content":[{"type":"text","text":"ok"}],"meta":{"source":"model","createdAt":)" +
           std::to_string(ms - 100) + R"(}},"usage":)" + usage + extra + "}";
}

std::string fixture(const std::string& relative) { return fsx::normalize((fixtures::fixtureDir() / relative).string()); }

const SourceRow& rowOf(const Snapshot& snap, SourceKind kind) {
    return *std::find_if(snap.sources.begin(), snap.sources.end(), [&](const SourceRow& r) { return r.source == kind; });
}

void setMtime(const std::string& path, std::int64_t ms) {
    struct timespec times[2];
    times[0].tv_sec = times[1].tv_sec = static_cast<time_t>(ms / 1000);
    times[0].tv_nsec = times[1].tv_nsec = static_cast<long>((ms % 1000) * 1'000'000);
    utimensat(AT_FDCWD, path.c_str(), times, 0);
}

}  // namespace

// MARK: - Roots and location lists

TEST(CommandCodeRoots, TheRootIsUnderHomeWhenItIsNotBlank) {
    // The reference's cases (reference.py check_commandcode_roots).
    const auto root = [](std::map<std::string, std::string> env) { return commandcode::automaticRoot(environmentOf(std::move(env)), "/home/dev"); };
    EXPECT_EQ(root({}), "/home/dev/.commandcode/projects");
    EXPECT_EQ(root({{"HOME", "/srv/h"}}), "/srv/h/.commandcode/projects");
    EXPECT_EQ(root({{"HOME", " \t"}}), "/home/dev/.commandcode/projects") << "Python whitespace is blank";
    EXPECT_EQ(root({{"HOME", ""}}), "/home/dev/.commandcode/projects");
    EXPECT_EQ(root({{"USERPROFILE", "/srv/u"}}), "/home/dev/.commandcode/projects");
    EXPECT_EQ(SourceLocations::defaultRoot(SourceKind::CommandCode, environmentOf({{"HOME", "/srv/h"}}), "/h"), "/srv/h/.commandcode/projects");

    EXPECT_EQ(userRoot("/work/cc", RootFamily::CommandCode), "/work/cc/projects");
    EXPECT_EQ(userRoot("/home/dev/.commandcode/", RootFamily::CommandCode), "/home/dev/.commandcode/projects");
    EXPECT_EQ(userRoot("/work/cc/projects", RootFamily::CommandCode), "/work/cc/projects");
}

TEST(CommandCodeRoots, AUserLocationIsReadAsItsProjectsFolder) {
    LocationLists lists;
    lists.set(RootFamily::CommandCode, {DataLocation::automaticEntry(), DataLocation::at("/work/cc/projects"), DataLocation::at("/work/cc")});
    const auto l = SourceLocations::resolve(lists, environmentOf({{"HOME", "/srv/h"}}), "/h");
    EXPECT_EQ(l.commandCodeRoots, (std::vector<std::string>{"/srv/h/.commandcode/projects", "/work/cc/projects"})) << "each root once";
    const auto roots = l.fileRoots();
    ASSERT_FALSE(roots.empty());
    EXPECT_EQ(roots.back(), (std::pair<RootFamily, std::string>{RootFamily::CommandCode, "/work/cc/projects"}));
}

TEST(CommandCodeRoots, AConfigFolderAndItsProjectsFolderAreOneLocation) {
    TempDir temp;
    fs::create_directories(temp.file(".commandcode/projects"));
    const auto environment = environmentOf({{"HOME", temp.path.string()}});
    const auto key = [&](const std::string& relative) { return locationKey(temp.file(relative), RootFamily::CommandCode); };
    EXPECT_EQ(key(".commandcode"), key(".commandcode/projects"));
    const auto automatic = automaticKeys(RootFamily::CommandCode, LocationLists(), environment, "/h");
    EXPECT_EQ(automatic.keys, std::vector<std::string>{temp.file(".commandcode/projects")});
    LocationLists lists;
    EXPECT_EQ(lists.add(temp.file(".commandcode"), RootFamily::CommandCode, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(temp.file("work/.commandcode"), RootFamily::CommandCode, automatic), AddOutcome::Added);
    EXPECT_EQ(lists.add(temp.file("work/.commandcode/projects"), RootFamily::CommandCode, automatic), AddOutcome::AlreadyListed);
    EXPECT_FALSE(automaticIsWiderThanDefault(RootFamily::CommandCode));
    EXPECT_FALSE(acceptsDatabaseFile(RootFamily::CommandCode));

    const auto entry = locationEntry(RootFamily::CommandCode, DataLocation::automaticEntry(), environment, "/h");
    EXPECT_TRUE(entry.exists);
    EXPECT_EQ(entry.reveal, temp.file(".commandcode/projects"));
    fs::remove(temp.file(".commandcode/projects"));
    EXPECT_FALSE(locationEntry(RootFamily::CommandCode, DataLocation::automaticEntry(), environment, "/h").exists)
        << "a config folder without projects is not found";
}

TEST(CommandCodeRoots, TheSourceAndItsListComeAfterOpenBitFun) {
    const auto& order = locationListOrder();
    EXPECT_EQ(order.size(), 24u);
    EXPECT_EQ(*std::next(order.rbegin(), 2), RootFamily::CommandCode);
    EXPECT_EQ(listName(RootFamily::CommandCode), "commandCode");
    EXPECT_EQ(listNamed("commandCode"), RootFamily::CommandCode);
    EXPECT_EQ(familyOf(SourceKind::CommandCode), RootFamily::CommandCode);
    EXPECT_EQ(sourceId(SourceKind::CommandCode), "commandCode");
    EXPECT_EQ(sourceFromId("commandCode"), SourceKind::CommandCode);
    EXPECT_EQ(*std::next(MonitorConfig::allSources().rbegin(), 2), SourceKind::CommandCode) << "before MiniMax Code in the source order";
    EXPECT_EQ(MonitorConfig::allSources().size(), 25u);
}

// METRICS 6.9: no first token, reasoning inside the output like DeepSeek Harness, tool actions like Claude's.
TEST(CommandCodeRoots, WhatThePerformanceScoreCanRead) {
    EXPECT_TRUE(perf::notRecorded(perf::Id::L, SourceKind::CommandCode));
    EXPECT_TRUE(perf::notRecorded(perf::Id::R, SourceKind::CommandCode));
    EXPECT_FALSE(perf::notRecorded(perf::Id::N, SourceKind::CommandCode));
    EXPECT_FALSE(perf::notRecorded(perf::Id::H, SourceKind::CommandCode));
    EXPECT_TRUE(work::hasActions(SourceKind::CommandCode));

    engine::ThinkingWindow window;
    window.add(SourceKind::CommandCode, 10, 4);
    window.add(SourceKind::Codex, 10, 4);
    EXPECT_EQ(window.weight, 20);
    EXPECT_EQ(window.reasoning, 4) << "Command Code's weight adds nothing to the reasoning share";
    EXPECT_EQ(window.reasoningWeight, 10);
}

// MARK: - Discovery

TEST(CommandCodeDiscovery, FindsOnlySessionFiles) {
    fixtures::JsonFile expected(fixtures::fixtureDir() / "parser-expected.json");
    ASSERT_TRUE(expected.ok);
    const auto root = fixture("commandcode/projects");
    const auto prefix = fsx::normalize(fixtures::fixtureDir().string()) + "/";
    std::vector<std::string> found, want;
    for (const auto& file : discovery::enumerate(root, RootFamily::CommandCode)) {
        found.push_back(file.path.substr(prefix.size()));
        EXPECT_TRUE(discovery::isAcceptablePath(root, file.path, RootFamily::CommandCode)) << file.path;
    }
    std::sort(found.begin(), found.end());
    for (const auto& path : expected.root()["commandCode"]["discover"].elements()) want.push_back(*path.string());
    EXPECT_EQ(found, want);
    EXPECT_EQ(want.size(), 6u);
    for (const auto* relative : {"stray.jsonl", ".trash/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.jsonl",
                                 "users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.checkpoints.jsonl",
                                 "users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.prompts.jsonl",
                                 "users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13.jsonl.4242.tmp",
                                 "users-dev-projects-lumen/6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13/nested.jsonl"}) {
        EXPECT_FALSE(discovery::isAcceptablePath(root, root + "/" + relative, RootFamily::CommandCode)) << relative;
    }
}

// MARK: - Parser

// parser-expected.json `commandCode.tailReads`: a read that starts inside the file takes the header line first.
TEST(CommandCodeParser, AReadPastTheStartTakesTheHeaderFirst) {
    fixtures::JsonFile expected(fixtures::fixtureDir() / "parser-expected.json");
    ASSERT_TRUE(expected.ok);
    const auto reads = expected.root()["commandCode"]["tailReads"].elements();
    ASSERT_FALSE(reads.empty());
    for (const auto& want : reads) {
        const auto path = fixture(*want["file"].string());
        SCOPED_TRACE(path);
        Deduper deduper;
        Collector sink;
        auto parser = makeParser(RootFamily::CommandCode, path, fixture("commandcode/projects"), deduper);
        auto tailer = makeTailer(RootFamily::CommandCode, path);
        tailer->startAt(*fixtures::optInt(want["offset"]), Alignment::SkipToNextLine);
        tailer->read(*parser, sink);
        EXPECT_EQ(parser->project(), fixtures::optString(want["project"]));
        EXPECT_EQ(phaseId(parser->phase()), *want["phase"].string());
        EXPECT_EQ(parser->inFlightStartMs(), fixtures::optInt(want["inFlightStartMs"]));
        EXPECT_EQ(parser->lastLineMs(), fixtures::optInt(want["lastLineMs"]));
        std::vector<std::string> keys;
        for (const auto& key : want["responseKeys"].elements()) keys.push_back(*key.string());
        EXPECT_EQ(sink.order, keys);
    }
}

// METRICS 4.22 Metadata: the agent's model is that of the latest response that names one.
TEST(CommandCodeParser, AResponseWithoutAModelKeepsTheAgentsModel) {
    constexpr std::int64_t t = 1792836000000;
    const auto usage = R"({"inputTokens":100,"outputTokens":10})";
    Deduper deduper;
    Collector sink;
    CommandCodeParser parser("/h/.commandcode/projects/w-nova/s1.jsonl", deduper);
    for (const auto& line : {header(t), prompt("e1", t + 1000), response("e2", t + 5000, usage, R"(,"model":"gpt-5.5")"),
                             prompt("e3", t + 6000), response("e4", t + 9000, usage), prompt("e5", t + 10000),
                             response("e6", t + 12000, usage, R"(,"model":"")")}) {
        parser.feed(line, sink);
    }
    ASSERT_EQ(sink.order.size(), 3u);
    EXPECT_EQ(sink.byKey[sink.order[0]].model, "gpt-5.5");
    EXPECT_EQ(sink.byKey[sink.order[1]].model, std::nullopt) << "the response itself names none";
    EXPECT_EQ(sink.byKey[sink.order[2]].model, std::nullopt) << "an empty model is none";
    EXPECT_EQ(parser.model(), "gpt-5.5");
    EXPECT_EQ(sink.byKey[sink.order[1]].startMs, t + 6000);
    EXPECT_EQ(sink.byKey[sink.order[1]].endMs, t + 8900);
}

// METRICS 4.22 Record classification: only the first header counts, and one of another version makes the file
// contribute nothing; lines before the header are ignored.
TEST(CommandCodeParser, OnlyAFirstHeaderOfVersionThreeOpensTheFile) {
    constexpr std::int64_t t = 1792836000000;
    const auto usage = R"({"inputTokens":100,"outputTokens":10})";
    const auto readLines = [&](const std::vector<std::string>& lines) {
        Deduper deduper;
        Collector sink;
        CommandCodeParser parser("/h/.commandcode/projects/w-nova/s1.jsonl", deduper);
        for (const auto& line : lines) parser.feed(line, sink);
        return std::make_tuple(sink.order.size(), parser.lastLineMs(), parser.project(), parser.copyFacts().readsEntries);
    };
    EXPECT_EQ(readLines({header(t), response("e1", t + 5000, usage)}),
              std::make_tuple(std::size_t{1}, std::optional(t + 5000), std::optional<std::string>("nova"), true));
    EXPECT_EQ(readLines({header(t, 4), header(t), response("e1", t + 5000, usage)}),
              std::make_tuple(std::size_t{0}, std::optional<std::int64_t>(), std::optional<std::string>(), false));
    EXPECT_EQ(readLines({response("e1", t + 5000, usage), header(t)}),
              std::make_tuple(std::size_t{0}, std::optional(t), std::optional<std::string>("nova"), true));
    auto decimal = header(t);
    decimal.replace(decimal.find("\"version\":3"), 11, "\"version\":3.0");
    EXPECT_EQ(std::get<0>(readLines({decimal, response("e1", t + 5000, usage)})), 1u) << "the number 3";
    auto text = header(t);
    text.replace(text.find("\"version\":3"), 11, "\"version\":\"3\"");
    EXPECT_EQ(std::get<0>(readLines({text, response("e1", t + 5000, usage)})), 0u);
}

// METRICS 4.22 Tokens: input is at least its cache parts, the 1-hour part at most the cache writes; four zeros are no
// response but still end the phase.
TEST(CommandCodeParser, TokensAndEmptyUsage) {
    constexpr std::int64_t t = 1792836000000;
    Deduper deduper;
    Collector sink;
    CommandCodeParser parser("/h/.commandcode/projects/w-nova/s1.jsonl", deduper);
    parser.feed(header(t), sink);
    parser.feed(response("e1", t + 5000, R"({"inputTokens":100,"outputTokens":7,"cacheReadTokens":300,"cacheWriteTokens":50,)"
                                         R"("cacheWriteTokens1h":80,"costUsd":1.5})"),
                sink);
    ASSERT_EQ(sink.order.size(), 1u);
    const auto& r = sink.byKey[sink.order[0]];
    EXPECT_EQ(r.key, "commandcode:e1:" + std::to_string(t + 5000));
    EXPECT_EQ(r.tokens, (TokenCounts{350, 300, 50, 7, 0, 50}));
    EXPECT_EQ(r.source, SourceKind::CommandCode);
    EXPECT_EQ(r.provider, std::nullopt);
    parser.feed(prompt("e2", t + 6000), sink);
    parser.feed(R"({"type":"message","id":"e3","timestamp":")" + iso(t + 7000) +
                    R"(","message":{"role":"assistant","content":[{"type":"tool_use","id":"c1","name":"x","input":{}}]},)"
                    R"("usage":{"inputTokens":0,"outputTokens":0,"cacheReadTokens":0,"cacheWriteTokens":0}})",
                sink);
    EXPECT_EQ(sink.order.size(), 1u);
    EXPECT_EQ(parser.phase(), Phase::Tools);
    EXPECT_EQ(parser.lastLineMs(), t + 7000);
}

// METRICS 4.22 Agents, actions: a call happened when its response ended; results carry no error flag.
TEST(CommandCodeParser, ActionsAreCalledAtTheResponsesEnd) {
    constexpr std::int64_t t = 1792836000000;
    Deduper deduper;
    Collector sink;
    CommandCodeParser parser("/h/.commandcode/projects/w-nova/s1.jsonl", deduper);
    work::ActionReader actions(parser.agentId(), 0);
    parser.setLineObserver(&actions);
    parser.feed(header(t), sink);
    parser.feed(R"({"type":"message","id":"e1","timestamp":")" + iso(t + 30000) +
                    R"(","message":{"role":"assistant","content":[{"type":"tool_use","id":"c1","name":"shell","input":{"command":"ls"}}],)"
                    R"("meta":{"createdAt":)" + std::to_string(t + 4000) + R"(}},"usage":{"inputTokens":10,"outputTokens":5},"model":"m"})",
                sink);
    parser.feed(R"({"type":"message","id":"e2","timestamp":")" + iso(t + 30000) +
                    R"(","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"c1","is_error":true,"content":"no"}]}})",
                sink);
    ASSERT_EQ(actions.actions().size(), 1u);
    const auto& a = actions.actions().front();
    EXPECT_EQ(a.tool, "shell");
    EXPECT_EQ(a.callMs, t + 4000);
    EXPECT_EQ(a.resultMs, t + 30000);
    EXPECT_EQ(a.failed, std::nullopt);
    EXPECT_EQ(a.model, "m");
    EXPECT_EQ(parser.phase(), Phase::Generating);
    EXPECT_EQ(parser.inFlightStartMs(), t + 30000);
}

// MARK: - Monitor

// Through the monitor: the automatic root under `$HOME`, every session file counted, no parents, the working folder;
// an older file started at its end reads its header before the round appended to it.
TEST(CommandCodeMonitor, SessionFilesAndAnOlderFileThatGrows) {
    TempDir temp;
    const auto t = kNowMs - 60'000;
    const auto usage = R"({"inputTokens":1000,"outputTokens":40})";
    const auto main = temp.write(".commandcode/projects/w-nova/a1.jsonl", header(t) + "\n" + prompt("e1", t + 1000) + "\n" +
                                                                         response("e2", t + 5000, usage, R"(,"model":"gpt-5.5")") + "\n");
    const auto fork = temp.write(".commandcode/projects/w-nova/a2.jsonl", header(t + 6000) + "\n");
    const auto old = temp.write(".commandcode/projects/w-lumen/a3.jsonl", header(kTodayStartMs - 7'200'000, 3, "/w/lumen") + "\n");
    setMtime(old, kTodayStartMs - 3'600'000);
    MonitorConfig config;
    config.locations = SourceLocations::resolve(LocationLists(), environmentOf({{"HOME", temp.path.string()}}), "/nonexistent-home");
    config.enabled = {SourceKind::CommandCode};
    Monitor monitor(config);
    monitor.start(kNowMs, kTodayStartMs);
    auto snap = monitor.snapshot(kNowMs, kTodayStartMs);
    EXPECT_EQ(snap.todayRequests, 1);
    const auto& row = rowOf(snap, SourceKind::CommandCode);
    EXPECT_TRUE(row.available);
    EXPECT_EQ(row.path, temp.file(".commandcode/projects"));
    EXPECT_EQ(row.sessions, 2) << "every session file of today, forks included";
    EXPECT_EQ(monitor.agents().at(main).source, SourceKind::CommandCode);
    EXPECT_EQ(monitor.agents().at(main).model, "gpt-5.5");
    EXPECT_EQ(monitor.cwdOf(main), "/w/nova");
    EXPECT_EQ(monitor.parentOf(fork), std::nullopt);
    EXPECT_FALSE(monitor.agents().contains(old)) << "started at its end";

    std::ofstream(old, std::ios::app) << prompt("e3", kNowMs - 3000) << "\n" << response("e4", kNowMs - 1000, usage) << "\n";
    monitor.poll(kNowMs + 11'000, kTodayStartMs);
    snap = monitor.snapshot(kNowMs + 11'000, kTodayStartMs);
    EXPECT_EQ(snap.todayRequests, 2);
    ASSERT_TRUE(monitor.agents().contains(old));
    EXPECT_EQ(monitor.agents().at(old).project, "lumen") << "the header, read first";
    EXPECT_EQ(monitor.agents().at(old).lastLineMs, kNowMs - 1000);
}

// MARK: - Traffic

TEST(CommandCodeTraffic, TheNpmPackageIsTheAgent) {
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
    EXPECT_EQ(matchSource(env, process("/usr/bin/node", {"node", "/usr/lib/node_modules/command-code/dist/index.mjs"}), {}), SourceKind::CommandCode);
    EXPECT_EQ(matchSource(env, process("/home/dev/.bun/bin/bun", {"bun", "/home/dev/.bun/install/global/node_modules/command-code/dist/index.mjs", "acp"}), {}),
              SourceKind::CommandCode);
    EXPECT_EQ(matchSource(env, process("/usr/bin/node", {"node", "/home/dev/src/command-code/dist/index.mjs"}), {}), std::nullopt)
        << "a checkout is not the package";
    EXPECT_EQ(matchSource(env, process("/usr/bin/python3", {"python3", "/usr/lib/node_modules/command-code/dist/index.mjs"}), {}), std::nullopt)
        << "a script host only";
    EXPECT_EQ(matchSource(env, process("/usr/local/bin/cmd", {"cmd"}), {}), std::nullopt) << "no native build";
}
