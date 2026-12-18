#include <gtest/gtest.h>

#include <QColor>
#include <QImage>

#include "../character_support.hpp"
#include "agentspeed/character/rig.hpp"
#include "agentspeed/share/numbers.hpp"
#include "agentspeed/share/sample_history.hpp"
#include "share/share_character.hpp"
#include "share/share_content.hpp"
#include "share/share_export.hpp"
#include "share/share_menu.hpp"
#include "strings.hpp"

// Share cards on Linux (SHARE 4, 5, 7): what a card prints in words, its dates, the still of a character, safe file
// names and the entries' kinds. The texts come from the bundled string tables, never written out here.
namespace {

namespace as = agentspeed::share;

const std::int64_t kToday = *as::parseDay("2026-12-18");  // a Friday

as::Report weekReport(std::int64_t today = kToday) {
    static const auto days = as::sampleHistory(kToday, 500);
    return as::build(days, as::period(as::Kind::Week, 0, today, 1, as::firstDay(days)), std::nullopt, today, nullptr);
}

Strings& strings(const QString& language) {
    static Strings table;
    table.setChoice(language);
    return table;
}

}  // namespace

TEST(ShareContent, AWeekCardInWords) {
    const auto& s = strings(QStringLiteral("zh-Hant"));
    const auto title = as::Title{"t", "m"};
    const auto c = share::content(weekReport(), title, s, {}, true, kToday);
    EXPECT_FALSE(c.isEmpty);
    EXPECT_EQ(c.kind, s.t(QStringLiteral("share.kind.week")));
    EXPECT_EQ(c.range, QStringLiteral("2026/12/13 – 12/19"));
    EXPECT_EQ(c.heroNumber, QStringLiteral("6.82"));
    EXPECT_EQ(c.heroUnit, QStringLiteral("億"));
    EXPECT_EQ(c.exact, s.fmt(QStringLiteral("share.card.exact"), {QStringLiteral("682,010,849")}));
    EXPECT_EQ(c.cost, s.fmt(QStringLiteral("share.card.cost"), {QStringLiteral("US$378.72")}));
    ASSERT_TRUE(c.champion);
    EXPECT_EQ(c.champion->eyebrow, s.t(QStringLiteral("share.card.champion.week")));
    EXPECT_EQ(c.champion->name, s.t(QStringLiteral("source.claudeDesktop")));
    EXPECT_EQ(c.champion->title, title);
    // Four rows, then three and two for a long title and motto; the rest merged into one.
    ASSERT_EQ(c.rowSets.size(), 3);
    EXPECT_EQ(c.rowSets[0].size(), 4);
    EXPECT_EQ(c.rowSets[1].size(), 3);
    EXPECT_EQ(c.rowSets[2].size(), 2);
    EXPECT_EQ(c.rowSets[0][0].name, s.t(QStringLiteral("source.claudeDesktop")));
    EXPECT_EQ(c.rowSets[0][0].value, QStringLiteral("1.87億"));
    EXPECT_EQ(c.rowSets[0][0].detail, QStringLiteral("US$149.59"));
    EXPECT_EQ(c.rowSets[0][3].name, s.fmt(QStringLiteral("share.card.others"), {6}));
    EXPECT_EQ(c.rowSets[2][1].name, s.fmt(QStringLiteral("share.card.others"), {8}));
    double fractions = 0;
    for (const auto& row : c.rowSets[0]) fractions += row.fraction;
    EXPECT_NEAR(fractions, 1, 0.02);
    ASSERT_EQ(c.stats.size(), 3);
    EXPECT_EQ(c.stats[0].label, s.t(QStringLiteral("share.stat.requests")));
    EXPECT_EQ(c.stats[0].value, QStringLiteral("13,303"));
    EXPECT_EQ(c.stats[1].label, s.t(QStringLiteral("share.stat.activeDays")));
    EXPECT_EQ(c.stats[1].value, QStringLiteral("6/6"));
    EXPECT_EQ(c.stats[2].label, s.t(QStringLiteral("share.stat.speed")));
    EXPECT_EQ(c.stats[2].value, QStringLiteral("70 ") + s.t(QStringLiteral("unit.tokS")));
    EXPECT_EQ(c.footer, s.t(QStringLiteral("share.card.footer")));
    EXPECT_EQ(c.address, QStringLiteral("github.com/zoefix/agent-speed"));
}

TEST(ShareContent, TheCostSwitchHidesEveryAmount) {
    const auto& s = strings(QStringLiteral("en"));
    const auto c = share::content(weekReport(), std::nullopt, s, {}, false, kToday);
    EXPECT_TRUE(c.cost.isEmpty());
    for (const auto& set : c.rowSets) {
        for (const auto& row : set) EXPECT_TRUE(row.detail.isEmpty()) << row.name.toStdString();
    }
    EXPECT_EQ(c.range, QStringLiteral("Dec 13, 2026 – Dec 19"));
    EXPECT_EQ(c.heroNumber + c.heroUnit, QStringLiteral("682M"));
}

TEST(ShareContent, AnEmptyPeriodSaysSo) {
    const auto& s = strings(QStringLiteral("ja"));
    const auto report = as::build({}, as::period(as::Kind::Month, -1, kToday, 1, std::nullopt), std::nullopt, kToday, nullptr);
    const auto c = share::content(report, std::nullopt, s, {}, true, kToday);
    EXPECT_TRUE(c.isEmpty);
    EXPECT_EQ(c.emptyText, s.t(QStringLiteral("share.empty")));
    EXPECT_FALSE(c.champion);
    EXPECT_EQ(c.range, QStringLiteral("2026年11月"));
}

TEST(ShareContent, AgentCardsRankModelsByOutput) {
    const auto& s = strings(QStringLiteral("zh-Hant"));
    const auto days = as::sampleHistory(kToday, 500);
    const auto first = as::firstDay(days, agentspeed::SourceKind::Codex);
    const auto report = as::build(days, as::period(as::Kind::Career, 0, kToday, 1, first), agentspeed::SourceKind::Codex, kToday, nullptr);
    const auto c = share::content(report, std::nullopt, s, {}, true, kToday);
    EXPECT_EQ(c.kind, s.t(QStringLiteral("share.card.career")));
    ASSERT_TRUE(first);
    EXPECT_EQ(c.range, s.fmt(QStringLiteral("share.card.since"), {share::dateText(*first, share::DateStyle::Date, QStringLiteral("zh-Hant")),
                                                                    QString::fromStdString(as::grouped(kToday - *first + 1))}));
    ASSERT_TRUE(c.champion);
    EXPECT_EQ(c.champion->eyebrow, s.t(QStringLiteral("share.card.champion.agent")));
    EXPECT_EQ(c.rowsTitle, s.t(QStringLiteral("share.card.models")));
    ASSERT_EQ(c.rowSets[0].size(), 2);
    // The agent's color, fainter for each model after the first.
    EXPECT_GT(c.rowSets[0][0].tint.alphaF(), c.rowSets[0][1].tint.alphaF());
    EXPECT_EQ(c.stats[0].label, s.t(QStringLiteral("share.stat.activeDays")));
}

TEST(ShareDates, TheHistoryWindowsFormatsInEachLanguage) {
    const auto day = kToday;
    EXPECT_EQ(share::dateText(day, share::DateStyle::Date, QStringLiteral("zh-Hant")), QStringLiteral("2026/12/18"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::Date, QStringLiteral("en")), QStringLiteral("Dec 18, 2026"));
    EXPECT_EQ(share::dateText(*as::parseDay("2025-08-06"), share::DateStyle::Date, QStringLiteral("ja")), QStringLiteral("2025/8/6"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::MonthDay, QStringLiteral("zh-Hans")), QStringLiteral("12/18"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::YearMonth, QStringLiteral("ja")), QStringLiteral("2026年12月"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::YearMonth, QStringLiteral("en")), QStringLiteral("Dec 2026"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::Weekday, QStringLiteral("zh-Hant")), QStringLiteral("週五"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::Weekday, QStringLiteral("zh-Hans")), QStringLiteral("周五"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::Weekday, QStringLiteral("ja")), QStringLiteral("金"));
    EXPECT_EQ(share::dateText(day, share::DateStyle::Weekday, QStringLiteral("en")), QStringLiteral("Fri"));
    // A week across New Year names the year twice.
    const auto& s = strings(QStringLiteral("zh-Hant"));
    const auto report = as::build({}, as::period(as::Kind::Week, -50, kToday, 1, std::nullopt), std::nullopt, kToday, nullptr);
    EXPECT_EQ(share::rangeText(report, s, kToday), QStringLiteral("2025/12/28 – 2026/1/3"));
}

TEST(ShareStill, PartsAreCutFromTheAtlasAtRest) {
    auto json = tiny_pack::rigJSON();
    // Part b scaled up from its atlas: no plain offset, so no still.
    const agentspeed::character::Rig scaled(agentspeed::character::RigDocument::decode(json));
    QImage atlas(16, 16, QImage::Format_ARGB32_Premultiplied);
    atlas.fill(QColor(255, 0, 0));
    EXPECT_TRUE(share::composeStill(scaled, atlas).isNull());

    // At rest (its Grow driver neutral at the default) and part b at its atlas size.
    for (const auto& [from, to] : {std::pair<std::string, std::string>{R"("vertices":[40,40,60,40,60,60])", R"("vertices":[40,40,50,40,50,50])"},
                                   {"[[-1,-0.5],[1,0.25]]", "[[-1,-0.5],[1,0.5]]"}}) {
        json.replace(json.find(from), from.size(), to);
    }
    const agentspeed::character::Rig plain(agentspeed::character::RigDocument::decode(json));
    const QImage still = share::composeStill(plain, atlas);
    ASSERT_FALSE(still.isNull());
    // Cropped to the parts: a 10 pt square at (20, 20) and a triangle up to (50, 50).
    EXPECT_EQ(still.size(), QSize(30, 30));
    EXPECT_EQ(qRed(still.pixel(5, 5)), 255);
    EXPECT_EQ(qAlpha(still.pixel(15, 5)), 0);
    EXPECT_EQ(qAlpha(still.pixel(28, 22)), 255);
    QImage clear(4, 4, QImage::Format_ARGB32_Premultiplied);
    clear.fill(Qt::transparent);
    EXPECT_TRUE(share::cropToContent(clear).isNull());
}

TEST(ShareExport, FileNamesAreSafe) {
    EXPECT_EQ(share::safeFileName(QStringLiteral("Agent Speed 週報 2026/12/13")), QStringLiteral("Agent Speed 週報 2026-12-13"));
    EXPECT_EQ(share::safeFileName(QStringLiteral("../..")), QStringLiteral("-"));
    EXPECT_EQ(share::safeFileName(QString()), QStringLiteral("Agent Speed"));
    EXPECT_EQ(share::safeFileName(QStringLiteral("a\nb\tc:d*e?f\"g<h>i|j")), QStringLiteral("a-b-c-d-e-f-g-h-i-j"));
    EXPECT_EQ(share::safeFileName(QString(200, QLatin1Char('x'))).size(), 120);
    const QImage image(4, 4, QImage::Format_RGB32);
    EXPECT_TRUE(share::pngData(image).startsWith("\x89PNG"));
}

TEST(ShareEntries, EveryMenuListsTheFiveKinds) {
    const auto& s = strings(QStringLiteral("zh-Hant"));
    const auto entries = share::kindEntries();
    ASSERT_EQ(entries.size(), 5);
    QStringList ids, titles;
    for (const auto& e : entries) {
        ids << e.id;
        titles << s.t(e.titleKey);
        EXPECT_EQ(e.separatorBefore, e.id == QLatin1String("career")) << e.id.toStdString();
    }
    EXPECT_EQ(ids, (QStringList{QStringLiteral("day"), QStringLiteral("week"), QStringLiteral("month"), QStringLiteral("year"),
                                QStringLiteral("career")}));
    EXPECT_EQ(titles, (QStringList{s.t(QStringLiteral("share.kind.day")), s.t(QStringLiteral("share.kind.week")),
                                   s.t(QStringLiteral("share.kind.month")), s.t(QStringLiteral("share.kind.year")),
                                   s.t(QStringLiteral("share.card.career"))}));
    for (const auto& title : titles) EXPECT_FALSE(title.startsWith(QStringLiteral("share."))) << title.toStdString();
}
