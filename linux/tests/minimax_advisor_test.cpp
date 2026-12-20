#include <gtest/gtest.h>

#include <numeric>

#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/minimax_source.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/report_json.hpp"
#include "agentspeed/tz.hpp"
#include "minimax_test_support.hpp"

// MiniMax Code (METRICS 4.24): consultations have no token rows of their own.
using namespace agentspeed;
using minimax_test::step;
using minimax_test::usage;
using report::Json;

namespace {

constexpr std::int64_t kT = 1'797'498'000'000;

std::string toolWithResult(const std::string& name, const std::string& id, const std::string& result, int status = 2) {
    return Json::object({{"tool_name", Json::of(name)}, {"tool_call_id", Json::of(id)}, {"tool_call_status", Json::of(status)},
                         {"tool_call_result_data", Json::of(result)}}).compact();
}

std::string advisor(const std::string& id, const std::string& details, int status = 2) {
    return toolWithResult("advisor", id, R"({"details":)" + details + "}", status);
}

std::string review(const std::string& calls) { return R"({"kind":"advisor_review","tool_calls":[)" + calls + "]}"; }

struct Read {
    std::vector<ParsedResponse> responses;
    std::vector<minimax::Tool> tools;
    int completions = 0;

    explicit Read(const std::vector<minimax::Update>& updates) {
        for (const auto& update : updates) {
            for (const auto& e : update.emitted) {
                if (e.response) responses.push_back(*e.response);
                if (e.completion) ++completions;
                if (e.tool) tools.push_back(*e.tool);
            }
        }
    }
};

class MiniMaxAdvisor : public ::testing::Test {
protected:
    void SetUp() override { db_.session("main", kT); }

    minimax_test::TempDir temp_;
    minimax_test::RuntimeDatabase db_{temp_.file("data/v2/sqlite/runtime-state.sqlite")};
    Deduper keys_;
    minimax::Source source_{{minimax::Root::folder(temp_.file("data"))}, keys_};
};

}  // namespace

TEST_F(MiniMaxAdvisor, TheStepAndEachConsultationKeepTheirOwnUsageAndTiming) {
    const auto cli = advisor("a", R"({"providerId":" custom_provider:x ","modelId":" org/model ","durationMs":810.9,)"
                                  R"("inputTokens":1600,"outputTokens":30,"outcome":"advice"})");
    const auto desktop = advisor("b", R"({"providerId":"minimax","modelId":"MiniMax-M4","durationMs":49324,"inputTokens":232649,)"
                                      R"("cacheReadTokens":896,"outputTokens":3052,"outcome":"advice"})");
    db_.token("main", "turn", "minimax/MiniMax-M3", kT, 70, 20, 10);
    db_.row("main", "m", "assistant", "turn", kT + 60'000, step(usage(70, 20, 10, 0, 900, 300), {cli, desktop}));

    const Read live(source_.seed(kT));
    ASSERT_EQ(live.responses.size(), 3u);
    EXPECT_EQ(live.completions, 3);
    const auto& main = live.responses[0];
    EXPECT_EQ(main.key, "minimaxCode:m");
    EXPECT_EQ(main.endMs, kT + 900);
    EXPECT_EQ(main.firstMs, kT + 600);
    EXPECT_EQ(main.tokens, (TokenCounts{80, 10, 0, 20}));
    const auto& a = live.responses[1];
    EXPECT_EQ(a.key, "minimaxCode:m#a");
    EXPECT_EQ(a.model, "org/model");
    EXPECT_EQ(a.provider, "custom_provider:x");
    EXPECT_EQ(a.startMs, kT + 60'000 - 810);
    EXPECT_EQ(a.tokens, (TokenCounts{1600, 0, 0, 30}));
    const auto& b = live.responses[2];
    EXPECT_EQ(b.key, "minimaxCode:m#b");
    EXPECT_EQ(b.model, "MiniMax-M4");
    EXPECT_EQ(b.provider, "minimax");
    EXPECT_EQ(b.startMs, kT + 60'000 - 49'324);
    EXPECT_EQ(b.tokens, (TokenCounts{232649, 896, 0, 3052}));
    pricing::PriceBook prices;
    EXPECT_GT(prices.cost(b, "2026-12-17").value_or(0), 0);
    for (const auto* call : {&a, &b}) {
        EXPECT_EQ(call->agentId, db_.path() + "#main");
        EXPECT_EQ(call->source, SourceKind::MiniMaxCode);
        EXPECT_EQ(call->endMs, kT + 60'000);
        EXPECT_EQ(call->firstMs, std::nullopt);
        EXPECT_EQ(call->requestCount, 1);
        EXPECT_TRUE(call->final);
        EXPECT_FALSE(call->fast);
    }
    ASSERT_EQ(live.tools.size(), 2u);
    for (const auto& tool : live.tools) {
        EXPECT_EQ(tool.responseKey, main.key);
        EXPECT_EQ(tool.action.tool, "advisor");
        EXPECT_EQ(tool.action.model, "MiniMax-M3");
        EXPECT_EQ(tool.action.callMs, main.endMs);
        EXPECT_EQ(tool.action.resultMs, kT + 60'000);
    }
    EXPECT_EQ(source_.agents().at(0).phase, Phase::Generating);
    history::MiniMaxPlanner planner;
    const auto sessions = planner.plan(source_.roots(), [](const auto&, auto, auto) { return false; });
    ASSERT_EQ(sessions.size(), 1u);
    EXPECT_EQ(sessions.front().responses, live.responses);
    EXPECT_EQ(sessions.front().completions.size(), 5u);
}

TEST_F(MiniMaxAdvisor, TheMonitorCountsANestedConsultationOnlyWhenTheStepSettles) {
    const std::string nested = R"({"tool_name":"advisor","tool_call_id":"a","parent_tool_call_id":"run",)"
                               R"("tool_call_result_data":"{\"details\":{\"durationMs\":1500,\"inputTokens\":40,\"outputTokens\":12}}"})";
    const auto id = db_.row("main", "m", "assistant", "turn", kT, minimax_test::pending({nested}));
    MonitorConfig config;
    config.enabled = {SourceKind::MiniMaxCode};
    config.locations.miniMaxRoots = source_.roots();
    Monitor monitor(config);
    monitor.start(kT, kT);
    EXPECT_TRUE(monitor.responses().empty());

    db_.replace(id, kT + 3000, step(usage(10, 5), {minimax_test::tool("run_code", "run"), nested}));
    ASSERT_TRUE(monitor.poll(kT + 3000, kT));
    const auto snapshot = monitor.snapshot(kT + 3000, kT);
    EXPECT_EQ(snapshot.todayRequests, 2);
    EXPECT_EQ(snapshot.todayInput, 50);
    EXPECT_EQ(snapshot.todayOutput, 17);
    const auto completions = monitor.takeCompletions();
    ASSERT_EQ(completions.size(), 2u);
    EXPECT_EQ(completions.back().output, 12);
    EXPECT_EQ(completions.back().speed, 8.0);
    const auto* actions = monitor.actionsFor(db_.path() + "#main");
    ASSERT_NE(actions, nullptr);
    ASSERT_EQ(actions->actions().size(), 1u);
    EXPECT_EQ(actions->actions().front().tool, "run_code");
}

TEST_F(MiniMaxAdvisor, AProactiveReviewLeavesTheRunningTurnAlone) {
    db_.row("main", "u", "user", "turn", kT, minimax_test::kUser);
    source_.seed(kT);
    const auto call = toolWithResult("advisor_review", "r", R"({"details":{"modelId":"M4","durationMs":1200,"outputTokens":25,"steps":2}})");
    db_.row("main", "review", "assistant", "turn", kT + 1500, review(call));
    const Read live(source_.refresh());
    ASSERT_EQ(live.responses.size(), 1u);
    EXPECT_EQ(live.completions, 1);
    const auto& r = live.responses.front();
    EXPECT_EQ(r.key, "minimaxCode:review#r");
    EXPECT_EQ(r.startMs, kT + 300);
    EXPECT_EQ(r.endMs, kT + 1500);
    EXPECT_EQ(r.firstMs, std::nullopt);
    EXPECT_EQ(r.tokens.output, 25);
    EXPECT_EQ(r.model, "M4");
    EXPECT_EQ(r.provider, std::nullopt);
    EXPECT_TRUE(live.tools.empty());
    const auto agent = source_.agents().at(0);
    EXPECT_EQ(agent.phase, Phase::Generating);
    EXPECT_EQ(agent.inFlightStartMs, kT);
    EXPECT_EQ(agent.lastLineMs, kT + 1500);
    EXPECT_EQ(agent.model, "MiniMax-M3"); // an advisor call never becomes the agent's model
}

TEST_F(MiniMaxAdvisor, FailedConsultationsCountOnlyWithUsage) {
    const auto timeout = advisor("timeout", R"({"inputTokens":0,"outputTokens":0,"durationMs":30000,"outcome":"timed_out"})", 3);
    const auto failed = advisor("failed", R"({"inputTokens":19,"outcome":"provider_error"})", 3);
    db_.row("main", "m", "assistant", "turn", kT, step(usage(5, 1), {timeout, failed}));
    const Read live(source_.seed(kT));
    ASSERT_EQ(live.responses.size(), 2u);
    const auto& r = live.responses.back();
    EXPECT_EQ(r.key, "minimaxCode:m#failed");
    EXPECT_EQ(r.tokens.input, 19);
    EXPECT_EQ(r.startMs, std::nullopt);
    EXPECT_EQ(r.firstMs, std::nullopt);
    EXPECT_EQ(r.endMs, kT);
    EXPECT_EQ(r.model, std::nullopt);
    EXPECT_EQ(r.provider, std::nullopt);
    ASSERT_EQ(live.tools.size(), 2u);
    for (const auto& tool : live.tools) EXPECT_EQ(tool.action.failed, true);
}

TEST_F(MiniMaxAdvisor, CachesShareTheInputAndMissingFieldsDoNotComeFromTheStep) {
    const auto a = advisor("a", R"({"providerId":"  ","modelId":" org/model ","durationMs":0.9,"inputTokens":9.5,)"
                                R"("cacheReadTokens":6.7,"cacheWriteTokens":40,"outputTokens":-5})");
    const auto b = advisor("b", R"({"providerId":"minimax","modelId":"  ","durationMs":1e999,"inputTokens":4,)"
                                R"("cacheReadTokens":10,"cacheWriteTokens":2,"outputTokens":1e999})");
    const auto c = advisor("c", R"({"inputTokens":"5","cacheReadTokens":4,"outputTokens":false})");
    db_.row("main", "m", "assistant", "turn", kT, step(usage(0, 0, 0, 0, 800, 300), {a, b, c}));
    const Read live(source_.seed(kT));
    EXPECT_TRUE(live.tools.empty());
    ASSERT_EQ(live.responses.size(), 2u);
    const auto& first = live.responses.front();
    EXPECT_EQ(first.model, "org/model");
    EXPECT_EQ(first.provider, std::nullopt);
    EXPECT_EQ(first.tokens, (TokenCounts{9, 6, 3, 0}));
    EXPECT_EQ(first.startMs, std::nullopt);
    const auto& last = live.responses.back();
    EXPECT_EQ(last.model, std::nullopt);
    EXPECT_EQ(last.provider, std::nullopt);
    EXPECT_EQ(last.tokens, (TokenCounts{4, 4, 0, TokenCounts::kMax}));
    EXPECT_EQ(last.startMs, std::nullopt);
}

TEST_F(MiniMaxAdvisor, OnlyOneJsonObjectWithinOneMiBOfDecodedResultDataQualifies) {
    std::string limit = R"({"tool_name":"advisor","details":{"outputTokens":8},"extra":"界"})";
    limit.resize(1u << 20, ' ');
    const auto calls = step(usage(5, 1), {
        toolWithResult("advisor", "at", limit),
        toolWithResult("advisor", "over", limit + " "),
        toolWithResult("advisor", "broken", "{"),
        toolWithResult("advisor", "trailing", R"({"details":{"inputTokens":1}}{})"),
        toolWithResult("advisor", "nan", R"({"details":{"inputTokens":1,"durationMs":NaN}})"),
        toolWithResult("advisor", "deep", std::string(10000, '[')),
        toolWithResult("advisor", "array", R"([{"details":{"inputTokens":1}}])"),
        toolWithResult("advisor", "bad", R"({"details":[{"inputTokens":1}]})"),
        R"({"tool_name":"advisor","tool_call_id":"object","tool_call_result_data":{"details":{"inputTokens":1}}})",
        R"({"tool_name":"advisor","tool_call_id":3,"tool_call_result_data":"{\"details\":{\"inputTokens\":1}}"})",
        R"({"tool_name":"advisor","tool_call_id":"missing"})",
    });
    db_.row("main", "m", "assistant", "turn", kT, calls);
    const Read live(source_.seed(kT));
    ASSERT_EQ(live.responses.size(), 2u);
    EXPECT_EQ(live.responses.back().key, "minimaxCode:m#at");
    EXPECT_EQ(live.responses.back().tokens.output, 8);
    EXPECT_EQ(live.tools.size(), 10u);
    EXPECT_EQ(source_.malformedRows(), 0);
}

TEST_F(MiniMaxAdvisor, ResultsOfOtherToolsAndWrongRowKindsAreIgnored) {
    const std::string data = R"({"details":{"inputTokens":30}})";
    const auto read = toolWithResult("read", "r", data);
    const auto display = toolWithResult("advisor_review", "d", data);
    const auto consult = toolWithResult("advisor", "a", data);
    db_.row("main", "m", "assistant", "turn", kT, step(usage(5, 1), {read, toolWithResult("write", "w", "{"), display}));
    db_.row("main", "r", "assistant", "turn", kT + 1, review(consult));
    db_.row("main", "u", "user", "turn", kT + 2, review(display));
    db_.row("main", "p", "assistant", "turn", kT + 3, minimax_test::pending({consult}));
    const Read live(source_.seed(kT));
    ASSERT_EQ(live.responses.size(), 1u);
    EXPECT_EQ(live.responses.front().key, "minimaxCode:m");
    EXPECT_EQ(source_.malformedRows(), 0);
}

TEST_F(MiniMaxAdvisor, TheOriginalSubagentOwnsTheReviewAcrossForksAndDatabases) {
    const auto row = review(toolWithResult("advisor_review", "r", R"({"details":{"inputTokens":10}})"));
    db_.session("child", kT, "/w/aurora", "main");
    db_.row("child", "m", "assistant", "turn", kT, row);
    db_.row("main", "m", "assistant", "turn", kT + 1, row);
    minimax_test::RuntimeDatabase other(temp_.file("other/v2/sqlite/runtime-state.sqlite"));
    other.session("other", kT);
    other.row("other", "m", "assistant", "turn", kT + 2, row);
    minimax::Source source({source_.roots().front(), minimax::Root::folder(temp_.file("other"))}, keys_);
    const Read live(source.seed(kT));
    ASSERT_EQ(live.responses.size(), 1u);
    EXPECT_EQ(live.responses.front().agentId, db_.path() + "#child");
    EXPECT_EQ(source.activeSessionCount(kT), 2);
    for (const auto& agent : source.agents()) {
        if (agent.sessionId == "child") {
            EXPECT_TRUE(agent.isSubagent);
            EXPECT_EQ(agent.parentAgentId, db_.path() + "#main");
        }
        if (agent.sessionId == "main") {
            EXPECT_EQ(agent.lastLineMs, kT + 1);
        }
    }
    history::MiniMaxPlanner planner;
    const auto sessions = planner.plan(source.roots(), [](const auto&, auto, auto) { return false; });
    ASSERT_EQ(sessions.size(), 3u);
    for (const auto& session : sessions) {
        if (session.key == db_.path() + "#child") {
            EXPECT_EQ(session.responses, live.responses);
        } else {
            EXPECT_TRUE(session.responses.empty());
            EXPECT_TRUE(session.completions.empty());
        }
    }
}

TEST_F(MiniMaxAdvisor, RereadingAnAdvisorUpdatesItsResponseOnly) {
    const auto first = review(toolWithResult("advisor_review", "r", R"({"details":{"outputTokens":7}})"));
    const auto id = db_.row("main", "m", "assistant", "turn", kT, first);
    const Read live(source_.seed(kT));
    ASSERT_EQ(live.completions, 1);
    const auto next = review(toolWithResult("advisor_review", "r", R"({"details":{"outputTokens":9}})"));
    db_.replace(id, kT + 1, next);
    const Read again(source_.seed(kT));
    ASSERT_EQ(again.responses.size(), 1u);
    EXPECT_EQ(again.responses.front().key, "minimaxCode:m#r");
    EXPECT_EQ(again.responses.front().tokens.output, 9);
    EXPECT_EQ(again.completions, 0);
}

TEST_F(MiniMaxAdvisor, HistoryKeepsOneRequestPerKeyAndNoFirstTokenLatency) {
    const auto a = toolWithResult("advisor_review", "r", R"({"details":{"durationMs":1500,"outputTokens":12}})");
    const auto b = toolWithResult("advisor_review", "r", R"({"details":{"durationMs":1800,"outputTokens":14}})");
    const auto c = toolWithResult("advisor_review", "other", R"({"details":{"outputTokens":10}})");
    db_.row("main", "m", "assistant", "turn", kT, review(a + "," + b + "," + c));
    SourceLocations locations;
    locations.miniMaxRoots = source_.roots();
    auto store = history::Store::open(temp_.file("history.sqlite"));
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    const auto run = [&] { return analyzer.run(locations, {SourceKind::MiniMaxCode}, TimeZone::utc(), "UTC"); };
    EXPECT_EQ(run().sessionsAnalyzed, 1);
    const auto days = analyzer.days();
    ASSERT_EQ(days.size(), 1u);
    const auto& totals = days.front().totals;
    EXPECT_EQ(totals.requests, 2);
    EXPECT_EQ(totals.output, 24);
    EXPECT_EQ(totals.measuredOutput, 14);
    EXPECT_EQ(totals.measuredMs, 1800);
    const auto records = analyzer.perfRecords();
    ASSERT_EQ(records.size(), 1u);
    const auto& record = records.front().record;
    EXPECT_EQ(record.n, 1);
    EXPECT_EQ(record.toolN, 0);
    EXPECT_EQ(record.durationMsSum, 1800);
    EXPECT_EQ(std::accumulate(record.latencyBins.begin(), record.latencyBins.end(), 0), 0);
    EXPECT_EQ(run().sessionsAnalyzed, 0);
}
