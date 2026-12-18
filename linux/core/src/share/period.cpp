#include "agentspeed/share/period.hpp"

#include <algorithm>
#include <cstdio>

#include "agentspeed/rfc3339.hpp"

namespace agentspeed::share {

namespace {

std::int64_t floorDiv(std::int64_t a, std::int64_t b) {
    const std::int64_t q = a / b;
    return a % b != 0 && (a < 0) != (b < 0) ? q - 1 : q;
}

bool digits(std::string_view text) {
    return std::all_of(text.begin(), text.end(), [](char c) { return c >= '0' && c <= '9'; });
}

int number(std::string_view text) {
    int value = 0;
    for (char c : text) value = value * 10 + (c - '0');
    return value;
}

}  // namespace

std::optional<std::int64_t> parseDay(std::string_view text) {
    if (text.size() != 10 || text[4] != '-' || text[7] != '-') return std::nullopt;
    const auto y = text.substr(0, 4), m = text.substr(5, 2), d = text.substr(8, 2);
    if (!digits(y) || !digits(m) || !digits(d)) return std::nullopt;
    const int year = number(y), month = number(m), day = number(d);
    if (month < 1 || month > 12 || day < 1 || day > daysInMonth(year, month)) return std::nullopt;
    return dayOf(year, month, day);
}

Civil civil(std::int64_t days) {
    const std::int64_t z = days + 719468;
    const std::int64_t era = floorDiv(z, 146097);
    const auto doe = static_cast<unsigned>(z - era * 146097);
    const unsigned yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    const unsigned doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    const unsigned mp = (5 * doy + 2) / 153;
    const auto day = static_cast<int>(doy - (153 * mp + 2) / 5 + 1);
    const auto month = static_cast<int>(mp < 10 ? mp + 3 : mp - 9);
    const auto year = static_cast<int>(static_cast<std::int64_t>(yoe) + era * 400 + (month <= 2 ? 1 : 0));
    return {year, month, day};
}

std::string dayText(std::int64_t day) {
    const auto c = civil(day);
    char text[16];
    std::snprintf(text, sizeof text, "%04d-%02d-%02d", c.year, c.month, c.day);
    return text;
}

std::int64_t dayOf(int year, int month, int day) {
    return daysFromCivil(year, static_cast<unsigned>(month), static_cast<unsigned>(day));
}

int weekday(std::int64_t day) {
    // 1970-01-01 was a Thursday (5).
    return static_cast<int>(((day % 7) + 7 + 4) % 7) + 1;
}

int daysInMonth(int year, int month) {
    static constexpr int lengths[] = {31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31};
    const bool leap = (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;
    return month == 2 && leap ? 29 : lengths[std::clamp(month, 1, 12) - 1];
}

std::string_view kindId(Kind kind) {
    switch (kind) {
        case Kind::Day: return "day";
        case Kind::Week: return "week";
        case Kind::Month: return "month";
        case Kind::Year: return "year";
        case Kind::Career: return "career";
    }
    return "week";
}

std::optional<Kind> kindFromId(std::string_view id) {
    for (const auto kind : kKinds) {
        if (kindId(kind) == id) return kind;
    }
    return std::nullopt;
}

std::optional<DayRange> Period::counted(std::int64_t today) const {
    if (range.start > today) return std::nullopt;
    return DayRange{range.start, std::min(range.end, today)};
}

Period period(Kind kind, int offset, std::int64_t today, int firstWeekday, std::optional<std::int64_t> firstDay) {
    offset = std::min(offset, 0);
    const auto now = civil(today);
    switch (kind) {
        case Kind::Day: return {kind, offset, {today + offset, today + offset}};
        case Kind::Week: {
            const int back = (weekday(today) - firstWeekday + 7) % 7;
            const std::int64_t start = today - back + 7LL * offset;
            return {kind, offset, {start, start + 6}};
        }
        case Kind::Month: {
            const std::int64_t total = static_cast<std::int64_t>(now.year) * 12 + (now.month - 1) + offset;
            const auto year = static_cast<int>(floorDiv(total, 12));
            const auto month = static_cast<int>(total - static_cast<std::int64_t>(year) * 12 + 1);
            return {kind, offset, {dayOf(year, month, 1), dayOf(year, month, daysInMonth(year, month))}};
        }
        case Kind::Year: {
            const int year = now.year + offset;
            return {kind, offset, {dayOf(year, 1, 1), dayOf(year, 12, 31)}};
        }
        case Kind::Career: return {kind, 0, {std::min(firstDay.value_or(today), today), today}};
    }
    return {kind, offset, {today, today}};
}

bool hasEarlier(const Period& period, std::optional<std::int64_t> firstDay) {
    if (period.kind == Kind::Career || !firstDay) return false;
    return period.range.start > *firstDay;
}

}  // namespace agentspeed::share
