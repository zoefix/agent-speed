#include <gtest/gtest.h>

#include <algorithm>
#include <fstream>
#include <map>
#include <set>
#include <sstream>

#include "agentspeed/character/rig.hpp"
#include "agentspeed/share/numbers.hpp"
#include "agentspeed/share/period.hpp"
#include "agentspeed/share/report.hpp"
#include "agentspeed/share/sample_history.hpp"
#include "agentspeed/share/still.hpp"
#include "agentspeed/share/titles.hpp"
#include "character_support.hpp"

// Share cards (SHARE): the periods they cover, who wins, the numbers they print and the title draw. Ported from macOS
// ShareCardTests.
namespace {

using namespace agentspeed;
using namespace agentspeed::share;

const std::int64_t kToday = *parseDay("2026-12-18");  // a Friday

struct ModelSpec {
    std::string model;
    std::int64_t output;
    double costUsd;
};

history::DailyUsage usage(const std::string& day, SourceKind source, std::int64_t input, std::int64_t output, double costUsd,
                          const std::vector<ModelSpec>& models = {}) {
    history::DailyUsage d;
    d.key = {day, source};
    d.totals.requests = 10;
    d.totals.input = input;
    d.totals.output = output;
    d.totals.measuredOutput = output;
    d.totals.measuredMs = output / 50 * 1000;
    d.totals.agents = 1;
    d.totals.costMicroUsd = static_cast<std::int64_t>(costUsd * 1'000'000);
    for (const auto& m : models) {
        history::ModelTotals t;
        t.requests = 5;
        t.output = m.output;
        t.costMicroUsd = static_cast<std::int64_t>(m.costUsd * 1e6);
        d.totals.models[m.model] = t;
    }
    return d;
}

std::string text(std::int64_t day) { return dayText(day); }

}  // namespace

TEST(SharePeriods, WeeksStartOnTheRegionsFirstWeekday) {
    EXPECT_EQ(weekday(kToday), 6);
    const auto sunday = period(Kind::Week, 0, kToday, 1, std::nullopt);
    EXPECT_EQ(text(sunday.range.start), "2026-12-13");
    EXPECT_EQ(text(sunday.range.end), "2026-12-19");
    const auto monday = period(Kind::Week, -1, kToday, 2, std::nullopt);
    EXPECT_EQ(text(monday.range.start), "2026-12-07");
    EXPECT_EQ(text(monday.range.end), "2026-12-13");
    ASSERT_TRUE(sunday.counted(kToday));
    EXPECT_EQ(sunday.counted(kToday)->count(), 6);
}

TEST(SharePeriods, MonthsAndYearsStepAcrossYearEnds) {
    const auto month = period(Kind::Month, -12, kToday, 1, std::nullopt);
    EXPECT_EQ(text(month.range.start), "2025-12-01");
    EXPECT_EQ(text(month.range.end), "2025-12-31");
    EXPECT_EQ(text(period(Kind::Month, -10, kToday, 1, std::nullopt).range.end), "2026-02-28");
    EXPECT_EQ(text(period(Kind::Month, -22, kToday, 1, std::nullopt).range.end), "2025-02-28");
    EXPECT_EQ(text(period(Kind::Month, -34, kToday, 1, std::nullopt).range.end), "2024-02-29");
    const auto year = period(Kind::Year, -1, kToday, 1, std::nullopt);
    EXPECT_EQ(text(year.range.start), "2025-01-01");
    EXPECT_EQ(text(year.range.end), "2025-12-31");
    EXPECT_EQ(period(Kind::Day, 3, kToday, 1, std::nullopt).range.start, kToday);
    EXPECT_EQ(text(period(Kind::Day, -18, kToday, 1, std::nullopt).range.start), "2026-11-30");
}

TEST(SharePeriods, CareerRunsFromTheFirstDayWithUsage) {
    const auto first = *parseDay("2025-06-01");
    const auto career = period(Kind::Career, -4, kToday, 1, first);
    EXPECT_EQ(career.range.start, first);
    EXPECT_EQ(career.range.end, kToday);
    EXPECT_EQ(career.offset, 0);
    const auto week = period(Kind::Week, 0, kToday, 1, parseDay("2026-12-15"));
    EXPECT_FALSE(hasEarlier(week, parseDay("2026-12-15")));
    EXPECT_TRUE(hasEarlier(week, parseDay("2026-12-01")));
    EXPECT_FALSE(hasEarlier(career, first));
    EXPECT_EQ(kindFromId("career"), Kind::Career);
    EXPECT_FALSE(kindFromId("decade"));
}

TEST(ShareReport, ChampionIsTheAgentWithTheHighestCostThenTokens) {
    std::vector<history::DailyUsage> days = {
        usage("2026-12-17", SourceKind::ClaudeCode, 9'000'000, 100'000, 4),
        usage("2026-12-17", SourceKind::Codex, 100'000, 200'000, 6),
        usage("2026-12-18", SourceKind::Codex, 0, 50'000, 1),
        usage("2026-12-01", SourceKind::Gemini, 0, 999'999'999, 999),  // outside the week
    };
    const auto week = period(Kind::Week, 0, kToday, 1, std::nullopt);
    const auto report = build(days, week, std::nullopt, kToday, nullptr);
    EXPECT_EQ(report.tokens, 9'100'000 + 300'000 + 50'000);
    ASSERT_EQ(report.agents.size(), 2u);
    EXPECT_EQ(report.agents[0].source, SourceKind::ClaudeCode);
    EXPECT_EQ(report.agents[1].source, SourceKind::Codex);
    EXPECT_EQ(report.champion(), SourceKind::Codex);
    EXPECT_EQ(report.activeDays, 2);
    EXPECT_EQ(report.agents[1].activeDays, 2);
    EXPECT_EQ(report.firstDay, parseDay("2026-12-17"));
    EXPECT_EQ(report.lastDay, kToday);

    for (auto& day : days) day.totals.costMicroUsd = 0;
    EXPECT_EQ(build(days, week, std::nullopt, kToday, nullptr).champion(), SourceKind::ClaudeCode);
}

TEST(ShareReport, VendorsRankByModelCost) {
    const std::vector<history::DailyUsage> days = {
        usage("2026-12-18", SourceKind::OpenCode, 0, 500, 3, {{"kimi-k3", 400, 1}, {"deepseek-v4", 100, 2}}),
        usage("2026-12-18", SourceKind::Codex, 0, 500, 0.5, {{"gpt-6.1-sol", 500, 0.5}}),
    };
    const auto today = period(Kind::Day, 0, kToday, 1, std::nullopt);
    const auto report = build(days, today, std::nullopt, kToday, nullptr);
    ASSERT_EQ(report.models.size(), 3u);
    EXPECT_EQ(report.models[0].model, "deepseek-v4");
    EXPECT_EQ(report.models[1].model, "kimi-k3");
    EXPECT_EQ(report.models[2].model, "gpt-6.1-sol");
    // Without a price table a model's vendor is its source's (CHARACTERS 7).
    ASSERT_FALSE(report.vendors.empty());
    EXPECT_EQ(report.vendors.front().vendor, "openai");
    const auto agent = build(days, today, SourceKind::OpenCode, kToday, nullptr);
    EXPECT_EQ(agent.champion(), SourceKind::OpenCode);
    EXPECT_EQ(agent.agents.size(), 1u);
}

TEST(ShareReport, AnEmptyPeriodHasNoChampion) {
    const auto lastMonth = period(Kind::Month, -1, kToday, 1, std::nullopt);
    const auto report = build({usage("2026-12-18", SourceKind::Codex, 0, 5, 1)}, lastMonth, std::nullopt, kToday, nullptr);
    EXPECT_TRUE(report.isEmpty());
    EXPECT_FALSE(report.champion());
    const auto agent = build({usage("2026-12-18", SourceKind::Codex, 0, 5, 1)}, lastMonth, SourceKind::Codex, kToday, nullptr);
    EXPECT_FALSE(agent.champion());
}

// The sample history is macOS `PreviewHistory.days`: the same totals as the macOS reference cards of 2026-12-18.
TEST(ShareReport, SampleHistoryMatchesTheMacOSPreview) {
    const auto days = sampleHistory(kToday, 500);
    const auto week = build(days, period(Kind::Week, 0, kToday, 1, std::nullopt), std::nullopt, kToday, nullptr);
    EXPECT_EQ(week.tokens, 682'010'849);
    EXPECT_EQ(week.requests, 13'303);
    const auto day = build(days, period(Kind::Day, 0, kToday, 1, std::nullopt), std::nullopt, kToday, nullptr);
    EXPECT_EQ(day.tokens, 136'680'947);
    const auto first = firstDay(days);
    ASSERT_TRUE(first);
    EXPECT_EQ(text(*first), "2025-08-06");
    const auto career = build(days, period(Kind::Career, 0, kToday, 1, first), std::nullopt, kToday, nullptr);
    EXPECT_EQ(career.tokens, 28'756'939'303);
    EXPECT_EQ(career.activeDays, 494);
}

TEST(ShareNumbers, CompactNumbersUseTheReadersUnits) {
    EXPECT_EQ(compact(682'010'849, "zh-Hant"), (Compact{"6.82", "億"}));
    EXPECT_EQ(compact(87'300'000, "zh-Hans"), (Compact{"8,730", "万"}));
    EXPECT_EQ(compact(99'995'000, "ja"), (Compact{"1.00", "億"}));
    EXPECT_EQ(compact(1'284'503'221, "en"), (Compact{"1.28", "B"}));
    EXPECT_EQ(compact(999'600, "en"), (Compact{"1.00", "M"}));
    EXPECT_EQ(compact(9'949, "zh-Hant"), (Compact{"9,949", ""}));
    EXPECT_EQ(compact(9'999, "zh-Hant"), (Compact{"1.00", "萬"}));
    EXPECT_EQ(compact(0, "en"), (Compact{"0", ""}));
    EXPECT_EQ(compact(28'756'939'303, "zh-Hant"), (Compact{"288", "億"}));
    EXPECT_EQ(compact(9'996, "fr"), (Compact{"10.0", "K"}));
    EXPECT_EQ(grouped(1'284'503'221), "1,284,503,221");
    EXPECT_EQ(grouped(999), "999");
    EXPECT_EQ(grouped(-1234), "-1,234");
}

TEST(ShareTitles, BundledTitlesAreAPoolPerLanguage) {
    std::ifstream file(std::string(AGENTSPEED_SPEC_DIR) + "/assets/share-titles.json", std::ios::binary);
    ASSERT_TRUE(file);
    std::stringstream buffer;
    buffer << file.rdbuf();
    const auto pool = TitlePool::decode(buffer.str());
    ASSERT_TRUE(pool);
    for (const std::string language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        const auto& titles = pool->pool(language);
        EXPECT_GE(titles.size(), 400u) << language;
        std::set<std::string> unique;
        for (const auto& t : titles) unique.insert(t.title);
        EXPECT_EQ(unique.size(), titles.size()) << language << " repeats a title";
    }
    EXPECT_FALSE(TitlePool::decode(R"({"format": "other", "version": 1, "titles": {}})"));
    EXPECT_FALSE(TitlePool::decode(R"({"format": "agent-speed-share-titles", "version": 2, "titles": {}})"));
}

TEST(ShareTitles, DrawsDoNotRepeatWithinHalfThePool) {
    std::vector<Title> titles;
    for (int i = 0; i < 10; ++i) titles.push_back({"t" + std::to_string(i), "m" + std::to_string(i)});
    std::map<std::string, std::vector<int>> stored;
    TitleDeck::Storage storage{[&](const std::string& key) { return stored[key]; },
                               [&](const std::string& key, const std::vector<int>& recent) { stored[key] = recent; }};
    TitleDeck deck(TitlePool({{"en", titles}}), storage, 7);
    std::vector<std::string> drawn;
    for (int i = 0; i < 200; ++i) {
        const auto title = deck.draw("en");
        ASSERT_TRUE(title);
        drawn.push_back(title->title);
        const auto from = drawn.size() > 6 ? drawn.end() - 6 : drawn.begin();
        const std::set<std::string> window(from, drawn.end());
        ASSERT_EQ(window.size(), static_cast<std::size_t>(drawn.end() - from)) << "a title came back within five draws";
    }
    EXPECT_EQ(stored["shareRecentTitles.en"].size(), 5u);
    // The memory outlives the deck: a new deck over the same storage keeps avoiding the last draws.
    TitleDeck again(TitlePool({{"en", titles}}), storage, 11);
    const auto next = again.draw("en");
    ASSERT_TRUE(next);
    EXPECT_EQ(std::count(drawn.end() - 5, drawn.end(), next->title), 0);
    // A language without a pool borrows English.
    EXPECT_TRUE(deck.draw("ja"));
    EXPECT_FALSE(TitleDeck(TitlePool(), storage).draw("en"));
}

TEST(ShareStill, PartsSitOnTheAtlasByOneOffset) {
    const auto offset = restOffset({110, 220, 130, 240.5}, {10, 20, 30, 40});
    ASSERT_TRUE(offset);
    EXPECT_DOUBLE_EQ(offset->first, 100);
    EXPECT_DOUBLE_EQ(offset->second, 200);
    EXPECT_FALSE(restOffset({110, 220, 131, 240}, {10, 20, 30, 40}));
    EXPECT_FALSE(restOffset({110, 220}, {10, 20, 30, 40}));
    EXPECT_FALSE(restOffset({}, {}));
}

TEST(ShareStill, TheRigAtRestIsPlainAtlasOffsets) {
    auto json = tiny_pack::rigJSON();
    // The tiny rig's part b is drawn twice its atlas size: no still from its rig.
    EXPECT_FALSE(restLayout(character::Rig(character::RigDocument::decode(json))));
    // At rest (its Grow driver neutral at the default) and part b at its atlas size.
    for (const auto& [from, to] : {std::pair<std::string, std::string>{R"("vertices":[40,40,60,40,60,60])", R"("vertices":[40,40,50,40,50,50])"},
                                   {"[[-1,-0.5],[1,0.25]]", "[[-1,-0.5],[1,0.5]]"}}) {
        json.replace(json.find(from), from.size(), to);
    }
    const auto parts = restLayout(character::Rig(character::RigDocument::decode(json)));
    ASSERT_TRUE(parts);
    ASSERT_EQ(parts->size(), 2u);
    EXPECT_DOUBLE_EQ((*parts)[0].dx, 20);
    EXPECT_DOUBLE_EQ((*parts)[0].dy, 20);
    EXPECT_EQ((*parts)[0].triangles.size(), 6u);
    EXPECT_DOUBLE_EQ((*parts)[1].dx, 40);
    EXPECT_DOUBLE_EQ((*parts)[1].opacity, 1);
}
