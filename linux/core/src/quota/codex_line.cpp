#include "agentspeed/quota/codex_line.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

#include "agentspeed/quota/estimate/accounts.hpp"
#include "agentspeed/quota/estimate/model.hpp"

namespace agentspeed::quota {

namespace {

constexpr double kInt64Edge = 9223372036854775808.0;  // 2^63

// Python's int() of a finite double, saturated.
std::int64_t truncated(double value) {
    if (value >= kInt64Edge) return std::numeric_limits<std::int64_t>::max();
    if (value < -kInt64Edge) return std::numeric_limits<std::int64_t>::min();
    return static_cast<std::int64_t>(std::trunc(value));
}

std::int64_t saturatedProduct(std::int64_t value, std::int64_t factor) {
    std::int64_t out = 0;
    if (__builtin_mul_overflow(value, factor, &out)) {
        return (value < 0) != (factor < 0) ? std::numeric_limits<std::int64_t>::min() : std::numeric_limits<std::int64_t>::max();
    }
    return out;
}

std::int64_t saturatedSum(std::int64_t a, std::int64_t b) {
    std::int64_t out = 0;
    if (__builtin_add_overflow(a, b, &out)) return b < 0 ? std::numeric_limits<std::int64_t>::min() : std::numeric_limits<std::int64_t>::max();
    return out;
}

std::int64_t saturatedDifference(std::int64_t a, std::int64_t b) {
    std::int64_t out = 0;
    if (__builtin_sub_overflow(a, b, &out)) return b < 0 ? std::numeric_limits<std::int64_t>::max() : std::numeric_limits<std::int64_t>::min();
    return out;
}

// 290–310 minutes is the 5-hour window (older versions wrote 299), 10000–10160 the weekly one.
Kind kindOf(std::int64_t minutes) {
    if (minutes >= 290 && minutes <= 310) return Kind::FiveHour;
    if (minutes >= 10000 && minutes <= 10160) return Kind::SevenDay;
    return Kind::Other;
}

std::int64_t minutesOf(const Window& window) { return window.minutes.value_or(defaultMinutes(window.kind).value_or(0)); }

}  // namespace

std::vector<Window> codexWindows(const json::Value& rateLimits, std::int64_t lineMs) {
    std::vector<Window> found;
    if (!rateLimits.isObject()) return found;
    const auto limitId = rateLimits["limit_id"];
    if (limitId.valid() && !limitId.isNull() && !limitId.equals("codex")) return found;
    for (const auto slotName : {"primary", "secondary"}) {
        const auto slot = rateLimits[slotName];
        if (!slot.isObject()) continue;
        const auto used = slot["used_percent"].finiteNumber();
        const auto length = slot["window_minutes"].finiteNumber();
        if (!used || !length) continue;
        const std::int64_t minutes = truncated(*length);
        if (minutes <= 0) continue;
        const Kind kind = kindOf(minutes);
        std::optional<std::int64_t> resets;
        if (const auto at = slot["resets_at"].finiteNumber()) {
            resets = saturatedProduct(truncated(*at), 1000);
        } else if (const auto after = slot["resets_in_seconds"].finiteNumber()) {
            resets = saturatedSum(lineMs, truncated(*after * 1000));
        }
        const bool taken = std::any_of(found.begin(), found.end(), [&](const Window& w) {
            return w.kind == kind && (kind != Kind::Other || w.minutes == minutes);
        });
        if (taken) continue;
        found.push_back(makeWindow(kind, *used, resets, std::nullopt,
                                   kind == Kind::Other ? std::optional<std::int64_t>(minutes) : std::nullopt));
    }
    return found;
}

std::size_t longestOf(const std::vector<Window>& windows) {
    std::size_t longest = 0;
    for (std::size_t i = 1; i < windows.size(); ++i) {
        if (minutesOf(windows[i]) > minutesOf(windows[longest])) longest = i;
    }
    return longest;
}

bool isSameInstance(const Window& a, const Window& b) {
    if (a.kind != b.kind || a.name != b.name || minutesOf(a) != minutesOf(b)) return false;
    if (!a.resetsAtMs || !b.resetsAtMs) return a.resetsAtMs == b.resetsAtMs;
    const auto [first, last] = std::minmax(*a.resetsAtMs, *b.resetsAtMs);
    return saturatedDifference(last, first) <= estimate::kInstanceJoinMs;
}

std::int64_t startOf(std::int64_t resetsAtMs, std::int64_t minutes) {
    return saturatedDifference(resetsAtMs, saturatedProduct(minutes, estimate::kMinute));
}

std::optional<RateLimitLine> rateLimitLineOf(const std::string& file, std::int64_t ts, const json::Value& limits) {
    RateLimitLine line;
    line.windows = codexWindows(limits, ts);
    if (line.windows.empty()) return std::nullopt;
    line.file = file;
    line.ts = ts;
    line.plan = estimate::cleanPlan(limits["plan_type"]);
    line.limits = limits;
    return line;
}

}  // namespace agentspeed::quota
