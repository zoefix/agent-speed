#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

// SHARE 1: the periods a share card covers. Days are local Gregorian dates counted from 1970-01-01.
namespace agentspeed::share {

struct Civil {
    int year = 1970, month = 1, day = 1;
};

// `YYYY-MM-DD` → days from 1970-01-01; nullopt for anything else.
std::optional<std::int64_t> parseDay(std::string_view text);
std::string dayText(std::int64_t day);
Civil civil(std::int64_t day);
std::int64_t dayOf(int year, int month, int day);
// 1 = Sunday … 7 = Saturday, as macOS `Calendar` and SHARE 1 number weekdays.
int weekday(std::int64_t day);
int daysInMonth(int year, int month);

enum class Kind { Day, Week, Month, Year, Career };
inline constexpr Kind kKinds[] = {Kind::Day, Kind::Week, Kind::Month, Kind::Year, Kind::Career};
std::string_view kindId(Kind kind);
std::optional<Kind> kindFromId(std::string_view id);

struct DayRange {
    std::int64_t start = 0, end = 0;
    std::int64_t count() const { return end - start + 1; }
    bool operator==(const DayRange&) const = default;
};

// A period a card covers. `offset` 0 is the period holding today, -1 the one before it, and so on.
struct Period {
    Kind kind = Kind::Week;
    int offset = 0;
    // The whole period; it may run past today while it is still going.
    DayRange range;

    // The days that can hold usage: the range up to today.
    std::optional<DayRange> counted(std::int64_t today) const;
    bool isCurrent() const { return offset == 0; }
    bool operator==(const Period&) const = default;
};

// The period of `kind` `offset` periods from the one holding `today` (offsets above 0 count as 0). Weeks start on
// `firstWeekday` (1 = Sunday). A career runs from the first day with usage to today.
Period period(Kind kind, int offset, std::int64_t today, int firstWeekday, std::optional<std::int64_t> firstDay);
// Whether a period before `period` can still hold usage.
bool hasEarlier(const Period& period, std::optional<std::int64_t> firstDay);

}  // namespace agentspeed::share
