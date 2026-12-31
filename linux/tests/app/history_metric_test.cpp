#include <gtest/gtest.h>

#include <QFile>
#include <QJSEngine>
#include <QString>
#include <memory>

#include "strings.hpp"

// The metrics of the Usage History window (DESIGN 4b, item 3) as its script computes them: the total tokens (input with its
// cache plus output), the stacking order, a single day's bars, and the numbers of METRICS 7.
namespace {

// Codex writes the most, Claude Code reads the most, Gemini only reads and has no known cost.
constexpr const char* kRows = R"js(
    function row(date, source, input, output, cost, models) {
        return { date: date, source: source, host: "local", requests: 2, input: input, cachedInput: 0, cacheWriteInput: 0,
                 output: output, reasoning: 0, measuredOutput: output, measuredMs: 10000, unfinalized: 0, agents: 1,
                 cost: cost, unpriced: 0, peak: null, models: models || [] }
    }
    function model(name, output, cost) {
        return { name: name, requests: 1, output: output, measuredOutput: output, measuredMs: 5000, cost: cost }
    }
    var rows = [row("2026-10-20", "codex", 100000, 9000, 3000000, [model("gpt-a", 6000, 1000000), model("gpt-b", 3000, 2000000)]),
                row("2026-10-20", "claudeCode", 896000, 4000, 1000000), row("2026-10-20", "gemini", 50000, 0, null),
                row("2026-10-21", "codex", 30000, 2000, 500000), row("2026-10-21", "claudeCode", 10000, 500, 0)]
    var all = days(rows, "all", "2026-10-01", "2026-10-31", [], [], false, [])
    var codex = days(rows, "codex", "2026-10-01", "2026-10-31", [], [], false, [])
    var range = totals(all)
)js";

class HistoryMetric : public ::testing::Test {
protected:
    void SetUp() override {
        QFile file(QStringLiteral(AGENTSPEED_APP_DIR "/qml/History.js"));
        ASSERT_TRUE(file.open(QIODevice::ReadOnly));
        // `.pragma library` is a directive of QML, not of the language.
        const auto script = QString::fromUtf8(file.readAll()).remove(QStringLiteral(".pragma library"));
        engine_ = std::make_unique<QJSEngine>();
        ASSERT_FALSE(engine_->evaluate(script).isError());
        const auto rows = engine_->evaluate(QString::fromUtf8(kRows));
        ASSERT_FALSE(rows.isError()) << rows.toString().toStdString();
    }

    // What a script expression gives, as JSON.
    QString json(const char* expression) {
        const auto value = engine_->evaluate(QStringLiteral("JSON.stringify(") + QString::fromUtf8(expression) + QLatin1Char(')'));
        EXPECT_FALSE(value.isError()) << expression << ": " << value.toString().toStdString();
        return value.toString();
    }

private:
    std::unique_ptr<QJSEngine> engine_;
};

}  // namespace

TEST_F(HistoryMetric, TheChoicesComeInTheOrderOfTheSpecAndAnUnknownOneIsTheOutput) {
    EXPECT_EQ(json("metrics"), QStringLiteral(R"(["output","total","cost","traffic"])"));
    EXPECT_EQ(json("['total', 'cost', 'tokens', '', undefined].map(metricOf)"), QStringLiteral(R"(["total","cost","output","output","output"])"));
}

TEST_F(HistoryMetric, EveryNameOfAMetricIsTranslated) {
    Strings strings;
    for (const char* language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        SCOPED_TRACE(language);
        strings.setChoice(QString::fromUtf8(language));
        for (const char* metric : {"output", "total", "cost", "traffic"}) {
            SCOPED_TRACE(metric);
            const auto name = QString::fromUtf8(metric);
            for (const auto& key : {QStringLiteral("history.chart.") + name, QStringLiteral("history.table.") + name}) {
                EXPECT_NE(strings.t(key), key);
            }
        }
        EXPECT_NE(strings.t(QStringLiteral("history.chart.total.byModel")), QStringLiteral("history.chart.total.byModel"));
    }
    strings.setChoice(QStringLiteral("zh-Hant"));
    EXPECT_EQ(json("metricName('total')"), QStringLiteral(R"("history.chart.total.hint")"));
    EXPECT_EQ(strings.t(QStringLiteral("history.chart.total.hint")), QStringLiteral("每日總 token（輸入含快取 + 輸出）"));
}

TEST_F(HistoryMetric, ATotalIsTheInputWithItsCacheAndTheOutput) {
    EXPECT_EQ(json("all.map(d => metricValue(d, 'total'))"), QStringLiteral("[1059000,42500]"));
    EXPECT_EQ(json("metricValue(range, 'total')"), QStringLiteral("1101500"));
    EXPECT_EQ(json("['codex', 'claudeCode', 'gemini', 'pi'].map(s => sourceValue(all[0], 'total', s))"), QStringLiteral("[109000,900000,50000,0]"));
    EXPECT_EQ(json("[metricValue(all[0], 'output'), metricValue(all[0], 'cost')]"), QStringLiteral("[13000,4000000]"));
}

TEST_F(HistoryMetric, BarsStackByTheMetricLargestAtTheBottom) {
    EXPECT_EQ(json("sourceOrder(range, 'total')"), QStringLiteral(R"(["claudeCode","codex","gemini"])"));
    EXPECT_EQ(json("sourceOrder(range, 'output')"), QStringLiteral(R"(["codex","claudeCode","gemini"])"));
}

TEST_F(HistoryMetric, ADayBySourceIsSortedAndSharedByTheTotal) {
    EXPECT_EQ(json("breakdown(all[0], 'all', 'total').rows.map(r => [r.source, r.value, r.output])"),
              QStringLiteral(R"([["claudeCode",900000,4000],["codex",109000,9000],["gemini",50000,0]])"));
    EXPECT_EQ(json("breakdown(all[0], 'all', 'total').rows.map(r => Math.round(r.share * 1000))"), QStringLiteral("[850,103,47]"));
    EXPECT_EQ(json("breakdown(all[0], 'all', 'output').rows.map(r => r.source)"), QStringLiteral(R"(["codex","claudeCode","gemini"])"));
}

// The history keeps no input per model (METRICS 8): with the total, models keep their output.
TEST_F(HistoryMetric, ADayByModelKeepsTheOutput) {
    EXPECT_EQ(json("breakdown(codex[0], 'codex', 'total')"), json("breakdown(codex[0], 'codex', 'output')"));
    EXPECT_EQ(json("breakdown(codex[0], 'codex', 'total').measure"), QStringLiteral(R"("output")"));
    EXPECT_EQ(json("breakdown(codex[0], 'codex', 'total').rows.map(r => [r.name, r.value])"), QStringLiteral(R"([["gpt-a",6000],["gpt-b",3000]])"));
}

TEST_F(HistoryMetric, ADayFollowsCostAndTrafficToo) {
    EXPECT_EQ(json("breakdown(all[0], 'all', 'cost').rows.map(r => [r.source, r.value])"),
              QStringLiteral(R"([["codex",3000000],["claudeCode",1000000],["gemini",null]])"));
    EXPECT_EQ(json("breakdown(codex[0], 'codex', 'cost').rows.map(r => r.name)"), QStringLiteral(R"(["gpt-b","gpt-a"])"));
    EXPECT_EQ(json("breakdown(all[0], 'all', 'traffic', { bySource: { pi: { rx: 9, tx: 1 } } }).rows.map(r => [r.source, r.value])[0]"),
              QStringLiteral(R"(["pi",10])"));
    EXPECT_EQ(json("breakdown(all[0], 'all', 'traffic', { bySource: { pi: { rx: 0, tx: 0 } } }).rows.map(r => r.source)"),
              QStringLiteral(R"(["codex","claudeCode","gemini"])"));
    // One source that only used the network shows its one bar (DESIGN 10).
    EXPECT_EQ(json("breakdown(emptyDay('2026-10-20'), 'pi', 'traffic', { bySource: { pi: { rx: 9, tx: 1 } } })"),
              QStringLiteral(R"({"measure":"traffic","bySource":true,"rows":[{"source":"pi","name":"","output":0,"value":10,"share":1}]})"));
}

TEST_F(HistoryMetric, NumbersKeepThreeDigitsUpToBillions) {
    EXPECT_EQ(json("[0, 999, 1000, 12800, 128000, 999700, 1280000, 128000000].map(compact)"),
              QStringLiteral(R"(["0","999","1.00k","12.8k","128k","1.00M","1.28M","128M"])"));
    EXPECT_EQ(json("[999700000, 2491000000, 12800000000, 128000000000].map(compact)"), QStringLiteral(R"(["1.00B","2.49B","12.8B","128B"])"));
}
