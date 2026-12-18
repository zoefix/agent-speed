#include "agentspeed/share/numbers.hpp"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <utility>
#include <vector>

namespace agentspeed::share {

namespace {

struct Shown {
    double value;
    std::string text;
};

// Three significant digits, at least the integer part (`12.8`, `128`, `1,284`); the same operations as the macOS
// reference, so both round alike.
Shown significant(double value) {
    const int digits = value < 10 ? 2 : value < 100 ? 1 : 0;
    const double scale = std::pow(10.0, digits);
    const double rounded = std::round(value * scale) / scale;
    if (digits == 0) return {rounded, grouped(static_cast<std::int64_t>(rounded))};
    // A value that rounds up to the next decade keeps three digits (9.996 → 10.0).
    if (rounded >= 10 && digits == 2) return significant(rounded);
    if (rounded >= 100 && digits == 1) return significant(rounded);
    char text[64];
    std::snprintf(text, sizeof text, "%.*f", digits, rounded);
    return {rounded, text};
}

}  // namespace

std::string grouped(std::int64_t value) {
    const bool negative = value < 0;
    const auto magnitude = negative ? std::uint64_t{0} - static_cast<std::uint64_t>(value) : static_cast<std::uint64_t>(value);
    const std::string digits = std::to_string(magnitude);
    std::string out;
    const auto n = digits.size();
    for (std::size_t i = 0; i < n; ++i) {
        if (i > 0 && (n - i) % 3 == 0) out += ',';
        out += digits[i];
    }
    return negative ? "-" + out : out;
}

Compact compact(std::int64_t value, std::string_view language) {
    value = std::max<std::int64_t>(value, 0);
    std::vector<std::pair<double, const char*>> steps;
    if (language == "zh-Hant") steps = {{1e12, "兆"}, {1e8, "億"}, {1e4, "萬"}};
    else if (language == "zh-Hans") steps = {{1e12, "万亿"}, {1e8, "亿"}, {1e4, "万"}};
    else if (language == "ja") steps = {{1e12, "兆"}, {1e8, "億"}, {1e4, "万"}};
    else steps = {{1e12, "T"}, {1e9, "B"}, {1e6, "M"}, {1e3, "K"}};
    const auto raw = static_cast<double>(value);
    for (std::size_t index = 0; index < steps.size(); ++index) {
        const auto [size, unit] = steps[index];
        const auto shown = significant(raw / size);
        if (shown.value < 1) continue;
        // 9,999.5 萬 rounds into the next unit up.
        if (index > 0 && shown.value >= steps[index - 1].first / size) {
            return {significant(raw / steps[index - 1].first).text, steps[index - 1].second};
        }
        return {shown.text, unit};
    }
    return {grouped(value), ""};
}

}  // namespace agentspeed::share
