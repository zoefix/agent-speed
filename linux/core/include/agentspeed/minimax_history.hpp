#pragma once

#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/actions.hpp"
#include "agentspeed/minimax.hpp"
#include "agentspeed/model.hpp"

// METRICS 4.24 History, 8: MiniMax Code's part of the daily history, one entry per session of a runtime database.
namespace agentspeed::history {

struct MiniMaxSession {
    // The entry's store key: `<database path>#<session id>`.
    std::string key, database;
    // The last version of each call, in first-seen order.
    std::vector<ParsedResponse> responses;
    // The session's completions in order (METRICS 6.11): a call (its first emission), or a tool call with the key of the
    // call that issued it.
    struct Completion {
        std::string responseKey;
        std::optional<work::Action> action;
    };
    std::vector<Completion> completions;
    std::int64_t size = 0, modified = 0;
};

// Reads the sessions whose identity changed since the store's, databases in list order: a session an earlier database
// has is left out, and the databases read own their calls' keys in that order. Not thread-safe: owned by the analyzer.
class MiniMaxPlanner {
public:
    // `unchanged(key, size, modified)` says whether the stored entry still holds.
    std::vector<MiniMaxSession> plan(const std::vector<minimax::Root>& roots,
                                     const std::function<bool(const std::string&, std::int64_t, std::int64_t)>& unchanged);
    int discovered() const { return discovered_; }
    int unreadable() const { return unreadable_; }

    // A session's identity as the entry's size and modification: the count and highest `id` of its message rows and of
    // its token rows, and its `updated_at_ms`.
    static std::pair<std::int64_t, std::int64_t> identity(const minimax::SessionStats& stats, std::optional<std::int64_t> updatedMs);

private:
    int discovered_ = 0, unreadable_ = 0;
};

}  // namespace agentspeed::history
