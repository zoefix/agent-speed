#include <gtest/gtest.h>
#include <unistd.h>

#include <algorithm>
#include <cstdlib>
#include <filesystem>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/monitor.hpp"
#include "fixture_support.hpp"

using namespace agentspeed;

namespace {

std::string fixturePath(const std::string& relative) { return fsx::normalize((fixtures::fixtureDir() / relative).string()); }

// Every source's root points into spec/fixtures; nothing of this machine is read.
MonitorConfig fixtureConfig(std::set<SourceKind> enabled) {
    RootSettings s;
    s.codex = fixturePath("codex/sessions");
    s.claude = fixturePath("claude/projects");
    s.dsh = fixturePath("dsh/sessions");
    s.openCode = fixturePath("opencode");
    s.gemini = fixturePath("gemini/tmp");
    s.omp = fixturePath("omp/agent/sessions");
    s.antigravity = fixturePath("antigravity/antigravity-cli");
    s.workBuddy = fixturePath("workbuddy/.workbuddy");
    s.workBuddyAi = fixturePath("workbuddy/.workbuddy-ai");
    s.zcode = fixturePath("zcode/cli/db/db.sqlite");
    s.kimi = fixturePath("kimi/sessions");
    s.grokBuild = fixturePath("grok/sessions");
    s.pi = fixturePath("pi/agent/sessions");
    s.openClaw = fixturePath("openclaw/.openclaw");
    s.hermes = fixturePath("hermes/home");
    s.droid = fixturePath("droid/.factory");
    s.devin = fixturePath("devin/share/devin");
    s.qoder = fixturePath("qoder/home/Library/Application Support/Qoder");
    s.qoderCli = fixturePath("qoder-cli");
    s.codeBuddyCode = fixturePath("codebuddy");
    s.openBitFun = fixturePath("openbitfun/both");
    MonitorConfig config;
    config.locations = SourceLocations::resolve(s, processEnvironment(), "/nonexistent-home");
    config.enabled = std::move(enabled);
    return config;
}

constexpr std::int64_t kDayStart = 1792454400000;  // 2026-10-20T00:00:00Z

const SourceRow& rowOf(const Snapshot& snap, SourceKind kind) {
    return *std::find_if(snap.sources.begin(), snap.sources.end(), [&](const SourceRow& r) { return r.source == kind; });
}

}  // namespace

TEST(Monitor, HarnessesReachTheLiveMonitor) {
    Monitor monitor(fixtureConfig({SourceKind::ZCode, SourceKind::Kimi, SourceKind::GrokBuild}));
    const auto now = kDayStart + 30'000'000;
    monitor.start(now, kDayStart);
    const auto snap = monitor.snapshot(now, kDayStart);
    EXPECT_EQ(snap.todayRequests, 16);
    EXPECT_EQ(snap.todayOutput, 2475);
    EXPECT_EQ(monitor.sessionCount(SourceKind::ZCode, kDayStart), 2);
    EXPECT_EQ(monitor.sessionCount(SourceKind::Kimi, kDayStart), 3);
    const auto subagentWithParent = [&](SourceKind kind) {
        for (const auto& [id, agent] : monitor.agents()) {
            if (agent.source == kind && agent.isSubagent && monitor.parentOf(id)) return true;
        }
        return false;
    };
    EXPECT_TRUE(subagentWithParent(SourceKind::Kimi));
    EXPECT_TRUE(subagentWithParent(SourceKind::ZCode));
    EXPECT_TRUE(rowOf(snap, SourceKind::Kimi).available);
    EXPECT_TRUE(rowOf(snap, SourceKind::ZCode).available);
}

TEST(Monitor, EverySourceIsReadFromItsRoot) {
    Monitor monitor(fixtureConfig(MonitorConfig::allSources()));
    const auto now = kDayStart + 86'399'000;
    monitor.start(now, kDayStart);
    monitor.poll(now + 1000, kDayStart);
    const auto snap = monitor.snapshot(now + 1000, kDayStart);
    for (const auto& row : snap.sources) {
        SCOPED_TRACE(std::string(sourceId(row.source)));
        EXPECT_TRUE(row.enabled);
        EXPECT_TRUE(row.available) << row.path;
    }
    const auto responses = monitor.responses();
    std::set<SourceKind> seen;
    for (const auto& r : responses) seen.insert(r.source);
    for (const auto kind : MonitorConfig::allSources()) {
        EXPECT_TRUE(seen.contains(kind)) << sourceId(kind);
    }
    EXPECT_GT(snap.todayOutput, 0);
    EXPECT_GT(snap.todayCostMicroUsd, 0);
    EXPECT_GT(rowOf(snap, SourceKind::ClaudeCode).todayCostMicroUsd, 0);
    EXPECT_GT(monitor.trackedFiles(), 40u);
}

// METRICS 6.9: the Codex tool-call fixture has four measured responses and three tool calls with results.
TEST(Monitor, ScoresTheListedAgentsWithThePerformanceScore) {
    Monitor monitor(fixtureConfig({SourceKind::Codex}));
    monitor.setScoreSets({std::nullopt, std::vector<SourceKind>{SourceKind::Codex}});
    constexpr std::int64_t kNow = 1792490897100 + 60'000;  // a minute after the fixture's last line
    monitor.start(kNow, kDayStart);
    const auto snap = monitor.snapshot(kNow, kDayStart);
    const auto it = std::find_if(snap.agents.begin(), snap.agents.end(), [](const AgentRow& a) {
        return a.id.find("rollout-2026-10-20T10-08-00-tools") != std::string::npos;
    });
    ASSERT_NE(it, snap.agents.end());
    ASSERT_TRUE(it->perf);
    const auto& value = it->perf->score;
    ASSERT_TRUE(value.score.has_value());
    EXPECT_EQ(value.n, 4);
    EXPECT_TRUE(value.provisional);
    EXPECT_TRUE(value.components[0].present);
    EXPECT_EQ(value.model, std::optional<std::string>("gpt-6.1-sol"));
    ASSERT_EQ(snap.scoreSets.size(), 2u);
    EXPECT_NE(snap.scoreSets[0].value.form, perf::Form::None);
    EXPECT_TRUE(snap.scoreSets[0].value.agent.has_value());
    EXPECT_GE(snap.scoreSets[0].scored, 1);
    EXPECT_TRUE(snap.scoreSets[0].provisional);
    EXPECT_FALSE(snap.scoreGroups.empty());
}

// METRICS 6.9 Readouts of a set on the engine tick: the set's 首字 pools its listed agents' sample latencies, and its
// running models are its non-idle agents with a model, each model once.
TEST(Monitor, AnOrbsSetReadsItsFirstTokenLatencyAndRunningModels) {
    Monitor monitor(fixtureConfig({SourceKind::Codex}));
    monitor.setScoreSets({std::nullopt, std::vector<SourceKind>{SourceKind::Codex}, std::vector<SourceKind>{SourceKind::Gemini}});
    constexpr std::int64_t kNow = 1792490897100 + 60'000;
    monitor.start(kNow, kDayStart);
    const auto snap = monitor.snapshot(kNow, kDayStart);
    ASSERT_EQ(snap.scoreSets.size(), 3u);
    std::vector<perf::ReadoutAgent> pooled;
    std::map<std::string, std::int64_t> running;
    for (const auto& a : snap.agents) {
        ASSERT_TRUE(a.perf);
        pooled.push_back({a.perf->score.latencies, std::nullopt, Phase::Idle, std::nullopt, a.source});
        const auto& info = monitor.agents().at(a.id);
        if (perf::effectivePhase(info.phase, info.lastLineMs, kNow) != Phase::Idle && a.model && !a.model->empty()) ++running[*a.model];
    }
    const auto& codex = snap.scoreSets[1];
    EXPECT_EQ(codex.firstLatency, perf::setFirstLatency(pooled));
    EXPECT_GE(codex.firstLatency.n, 3);
    ASSERT_TRUE(codex.firstLatency.ms.has_value());
    EXPECT_EQ(snap.scoreSets[0].firstLatency, codex.firstLatency);
    ASSERT_EQ(codex.models.size(), running.size());
    for (const auto& m : codex.models) EXPECT_EQ(m.agents, running[m.model]) << m.model;
    // A set of sources the orb's monitor does not read has neither.
    EXPECT_EQ(snap.scoreSets[2].firstLatency, (perf::SetLatency{std::nullopt, 0}));
    EXPECT_TRUE(snap.scoreSets[2].models.empty());
}

TEST(Monitor, RediscoversNewlyCreatedOrcaAntigravitySlots) {
    namespace fs = std::filesystem;
    std::string pattern = (fs::temp_directory_path() / "agentspeed-orca-live-XXXXXX").string();
    const fs::path tempDir = fs::canonical(fs::path(::mkdtemp(pattern.data())));
    const char* priorXdg = std::getenv("XDG_CONFIG_HOME");
    const std::optional<std::string> savedXdg = priorXdg ? std::optional<std::string>(priorXdg) : std::nullopt;
    struct Guard {
        fs::path dir;
        std::optional<std::string> xdg;
        ~Guard() {
            if (xdg) ::setenv("XDG_CONFIG_HOME", xdg->c_str(), 1);
            else ::unsetenv("XDG_CONFIG_HOME");
            std::error_code ignored;
            fs::remove_all(dir, ignored);
        }
    } guard{tempDir, savedXdg};

    const fs::path xdgDir = tempDir / "cfg";
    fs::create_directories(xdgDir);
    ::setenv("XDG_CONFIG_HOME", xdgDir.c_str(), 1);

    MonitorConfig config;
    config.enabled = {SourceKind::Antigravity};
    config.locations.antigravityAutomatic = true;
    Monitor monitor(std::move(config));
    const auto now = kDayStart + 30'000'000;
    monitor.start(now, kDayStart);

    const fs::path slotConversations = xdgDir / "orca/agy-sessions/slot-live/conversations";
    fs::create_directories(slotConversations);
    const std::string dbName = "3f6c2a10-8b4d-4e5f-9a1b-2c3d4e5f6a7b.db";
    const fs::path destDb = slotConversations / dbName;
    fs::copy_file(fixturePath("antigravity/antigravity-cli/conversations/" + dbName), destDb);
    fs::last_write_time(destDb, fs::file_time_type::clock::now());

    monitor.poll(now + 15'000, kDayStart);
    const std::string expectedId = fsx::normalize(destDb.string());
    EXPECT_TRUE(monitor.agents().contains(expectedId)) << expectedId;
}
