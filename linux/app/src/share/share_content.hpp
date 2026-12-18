#pragma once

#include <QColor>
#include <QString>
#include <QVector>
#include <cstdint>
#include <optional>

#include "agentspeed/share/report.hpp"
#include "agentspeed/share/titles.hpp"

class Strings;

// SHARE 5: everything a card prints, in words, built from a report; drawn by the card painter.
namespace share {

// The display currency of DESIGN 9 *Amount*: its code and the rate from US dollars.
struct Money {
    QString currency = QStringLiteral("USD");
    QString rate = QStringLiteral("1");
    QString amountText(std::int64_t microUsd, const QString& language) const;
};

struct CardContent {
    struct Champion {
        QString eyebrow, name;
        QColor tint;
        std::optional<agentspeed::share::Title> title;
        bool operator==(const Champion&) const = default;
    };
    struct Row {
        QString name;
        QColor tint;
        QString value;
        // The amount, empty when costs are hidden or there are none.
        QString detail;
        // Share of the card's whole, 0…1, for the bar.
        double fraction = 0;
        bool operator==(const Row&) const = default;
    };
    struct Stat {
        QString label, value;
        bool operator==(const Stat&) const = default;
    };

    QString language;
    QString kind, range;
    bool isEmpty = true;
    QString emptyText, heroEyebrow;
    QString heroNumber, heroUnit;
    QString exact;
    // Empty when costs are hidden or there are none.
    QString cost;
    std::optional<Champion> champion;
    QString rowsTitle;
    // The rows at four, three and two lines: the card keeps the most that fit beside a long title and motto.
    QVector<QVector<Row>> rowSets;
    QVector<Row> rows() const { return rowSets.isEmpty() ? QVector<Row>() : rowSets.front(); }
    QVector<Stat> stats;
    QString footer, address;
    // The glow when no character is shown: the champion's color.
    QColor tint;
    bool operator==(const CardContent&) const = default;
};

inline constexpr int kRowLimits[] = {4, 3, 2};
inline constexpr const char* kAddress = "github.com/zoefix/agent-speed";

enum class DateStyle { Date, MonthDay, YearMonth, Weekday };
// The history window's date formats in the app language: `2026/12/18`, `12/18`, `2026年12月`, `週五`; English spells
// the month (`Dec 18, 2026`).
QString dateText(std::int64_t day, DateStyle style, const QString& language);

QString kindText(const agentspeed::share::Report& report, const Strings& strings);
// The period as the card dates it: `2026/12/18 週五`, `2026/12/14 – 12/20`, `2026年12月`, `2026`, or for a career
// `2025/6/1 起 · 第 563 天`.
QString rangeText(const agentspeed::share::Report& report, const Strings& strings, std::int64_t today);
CardContent content(const agentspeed::share::Report& report, const std::optional<agentspeed::share::Title>& title,
                    const Strings& strings, const Money& money, bool showsCost, std::int64_t today);

}  // namespace share
