#pragma once

#include <cstdint>
#include <string>
#include <string_view>

// SHARE 5: a big figure read at a glance in the reader's own units (萬/億 in Chinese and Japanese, K/M/B in English),
// with three significant digits, and the exact count with grouping beside it.
namespace agentspeed::share {

struct Compact {
    std::string number;
    // Empty below the first unit.
    std::string unit;
    bool operator==(const Compact&) const = default;
};

// `language`: zh-Hant, zh-Hans, ja or en (anything else reads as en).
Compact compact(std::int64_t value, std::string_view language);
// `1,284,503,221`
std::string grouped(std::int64_t value);

}  // namespace agentspeed::share
