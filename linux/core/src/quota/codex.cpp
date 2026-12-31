#include "agentspeed/quota/codex.hpp"

#include <algorithm>
#include <tuple>

#include "agentspeed/quota/estimate/model.hpp"

namespace agentspeed::quota {

using estimate::kInstanceJoinMs;
using estimate::kKeepMs;

void CodexCollector::observe(const RateLimitLine& line) {
    if (line.windows.empty()) return;
    const std::lock_guard<std::mutex> lock(mutex_);
    if (!enabled_) return;
    const Snapshot read{SourceKind::Codex, line.ts, line.windows};
    const auto& longest = line.windows[longestOf(line.windows)];
    bool changed = false;
    if (!newest_ || line.ts > newest_->observedMs) {
        newest_ = read;
        changed = true;
    }
    auto group = std::find_if(groups_.begin(), groups_.end(), [&](const Group& g) { return isSameInstance(g.longest, longest); });
    if (group == groups_.end()) {
        group = groups_.insert(groups_.end(), Group{longest, read, std::nullopt});
        changed = true;
    } else if (line.ts > group->snapshot.observedMs) {
        group->snapshot = read;
        changed = true;
    }
    if (line.turnMs && (!group->activityMs || *line.turnMs > *group->activityMs)) {
        group->activityMs = line.turnMs;
        changed = true;
    }
    if (!changed) return;
    ++version_;
    // A group not observed for 8 days goes; the newest one stays, however old.
    std::erase_if(groups_, [&](const Group& g) { return g.snapshot.observedMs < newest_->observedMs - kKeepMs; });
}

CodexCollector::Observer CodexCollector::observer() {
    return [this](const RateLimitLine& line) { observe(line); };
}

void CodexCollector::setSeveralHomes(bool several) {
    const std::lock_guard<std::mutex> lock(mutex_);
    if (several_ == several) return;
    several_ = several;
    ++version_;
}

// The longest window has reset: by the clock or, before that, once one of the same length began after the group's newest
// line; a response under way still writes the old values. The vendor sometimes resets a week early, for everyone.
bool CodexCollector::hasStartedOver(const Group& group, const std::vector<const Group*>& groups, std::int64_t nowMs) {
    const auto& window = group.longest;
    if (!window.resetsAtMs) return false;
    if (nowMs >= *window.resetsAtMs) return true;
    return std::any_of(groups.begin(), groups.end(), [&](const Group* other) {
        const auto& next = other->longest;
        if (other == &group || next.kind != window.kind || next.minutes != window.minutes || !next.resetsAtMs) return false;
        return startOf(*next.resetsAtMs, next.minutes.value_or(0)) >= group.snapshot.observedMs - kInstanceJoinMs;
    });
}

std::optional<Snapshot> CodexCollector::snapshot(std::int64_t nowMs) const {
    const std::lock_guard<std::mutex> lock(mutex_);
    if (!several_ || !newest_) return newest_;
    const auto keep = std::min(newest_->observedMs, nowMs - kKeepMs);
    std::vector<const Group*> groups;
    for (const auto& g : groups_) {
        if (g.snapshot.observedMs >= keep) groups.push_back(&g);
    }
    // Before those that started over, by the latest turn (none last), then by the newest line.
    const auto rank = [&](const Group* g) {
        return std::make_tuple(hasStartedOver(*g, groups, nowMs), !g->activityMs, -g->activityMs.value_or(0), -g->snapshot.observedMs);
    };
    const auto first = std::min_element(groups.begin(), groups.end(), [&](const Group* a, const Group* b) { return rank(a) < rank(b); });
    return first == groups.end() ? newest_ : std::optional<Snapshot>((*first)->snapshot);
}

std::uint64_t CodexCollector::version() const {
    const std::lock_guard<std::mutex> lock(mutex_);
    return version_;
}

void CodexCollector::setEnabled(bool enabled) {
    const std::lock_guard<std::mutex> lock(mutex_);
    enabled_ = enabled;
    if (!enabled) forget();
}

void CodexCollector::clear() {
    const std::lock_guard<std::mutex> lock(mutex_);
    forget();
}

void CodexCollector::forget() {
    if (!newest_) return;
    newest_.reset();
    groups_.clear();
    ++version_;
}

}  // namespace agentspeed::quota
