#pragma once

#include <cstdint>
#include <functional>
#include <mutex>
#include <optional>
#include <vector>

#include "agentspeed/quota/codex_line.hpp"
#include "agentspeed/quota/window.hpp"

// QUOTAS 3: the account's limits that Codex writes into its rollouts with every token count, across every Codex location.
// With one Codex home the newest line is shown. Several homes can have an account each at work (Several accounts): lines
// whose longest windows are one instance are one account's, and the account in which a turn began last is shown, with its
// own newest line, so windows of two accounts never mix.
namespace agentspeed::quota {

// Thread-safe: the monitor thread feeds it, any thread reads it.
class CodexCollector {
public:
    using Observer = std::function<void(const RateLimitLine& line)>;

    // Ignored while disabled.
    void observe(const RateLimitLine& line);
    // For Monitor::setRateLimitObserver; the collector must outlive the monitor's parsers.
    Observer observer();
    // Whether Codex has several homes (codex::Homes).
    void setSeveralHomes(bool several);

    // The snapshot to show at `nowMs`.
    std::optional<Snapshot> snapshot(std::int64_t nowMs) const;
    // Counts every line that changed something, so a reader can tell it has news.
    std::uint64_t version() const;
    // QUOTAS 9.1: Codex disabled in Data sources (or its switch off) reads no quota: what it held goes and observations are
    // dropped until it is enabled again.
    void setEnabled(bool enabled);
    void clear();

private:
    // The lines of one account in one instance of its longest window.
    struct Group {
        // The first line's longest window, which the others' are compared with.
        Window longest;
        // The newest line, whatever its turn.
        Snapshot snapshot;
        // The latest turn of its lines; nullopt while only sub-agents wrote.
        std::optional<std::int64_t> activityMs;
    };

    static bool hasStartedOver(const Group& group, const std::vector<const Group*>& groups, std::int64_t nowMs);
    void forget();

    mutable std::mutex mutex_;
    std::optional<Snapshot> newest_;
    std::vector<Group> groups_;
    std::uint64_t version_ = 0;
    bool several_ = false;
    bool enabled_ = true;
};

}  // namespace agentspeed::quota
