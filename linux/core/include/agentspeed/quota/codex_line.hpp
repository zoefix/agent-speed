#pragma once

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <vector>

#include "agentspeed/json.hpp"
#include "agentspeed/quota/window.hpp"

// QUOTAS 3: the account's limits that Codex writes into its rollouts with every token count, as the Codex parser hands them
// on, and what tells the account they are of.
namespace agentspeed::quota {

// The windows of one `rate_limits` object: `limit_id` `"codex"`, null or absent; `primary` then `secondary`, each an
// object with a numeric `used_percent` and `window_minutes` above 0; one window per kind (the first). `lineMs` is the
// line's timestamp, which an older Codex's `resets_in_seconds` counts from.
std::vector<Window> codexWindows(const json::Value& rateLimits, std::int64_t lineMs);

// The window that stands for a line's account, by its index: the most minutes, the first of two equal ones. An account has
// one window of each length at a time.
std::size_t longestOf(const std::vector<Window>& windows);
// Both are one window of one account (QUOTAS 3, 10.4): equal kind, name and length, and resets at most 2 minutes apart or
// both unknown.
bool isSameInstance(const Window& a, const Window& b);
// When a window that resets at `resetsAtMs` began; saturated.
std::int64_t startOf(std::int64_t resetsAtMs, std::int64_t minutes);

// The account that created a rollout, as its key (QUOTAS 10.1), and the time of the rollout's first line with a window. Only
// that line is certain to be the creator's: a session can go on under another account.
struct CodexCreator {
    std::string key;
    std::int64_t firstMs = 0;
    bool operator==(const CodexCreator&) const = default;
};

// A `token_count` line with at least one window; copied history never gives one (METRICS 3.5).
struct RateLimitLine {
    // The rollout, as its agent id.
    std::string file;
    std::int64_t ts = 0;
    std::vector<Window> windows;
    // `plan_type` as QUOTAS 10.2 keeps it.
    std::optional<std::string> plan;
    // The start of the line's turn; nullopt for a sub-agent, whose lines are no activity of its account.
    std::optional<std::int64_t> turnMs;
    // Known when the rollout names it and was read from its beginning.
    std::optional<CodexCreator> creator;
    // The `rate_limits` object itself; it lives only while the line is handed over.
    json::Value limits;
};

// The line of `limits` written at `ts`, without its turn and creator; nullopt when it has no window.
std::optional<RateLimitLine> rateLimitLineOf(const std::string& file, std::int64_t ts, const json::Value& limits);

}  // namespace agentspeed::quota
