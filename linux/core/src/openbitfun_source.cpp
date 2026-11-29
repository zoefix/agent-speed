#include "agentspeed/openbitfun_source.hpp"

namespace agentspeed::openbitfun {

Source::Source(std::vector<Root> roots) : roots_(std::move(roots)), reader_(std::make_unique<Reader>(roots_)) {
    displayRoot_ = openbitfun::displayRoot(roots_);
}

bool Source::available() const { return seeded_ ? reader_->detected() : !rootsOf(roots_).empty(); }

std::optional<std::string> Source::cwdOf(const std::string& agentId) const {
    const auto* agent = reader_->agent(agentId);
    return agent ? agent->cwdPath() : std::nullopt;
}

Update Source::seed(std::int64_t nowMs, std::int64_t todayStartMs) {
    todayStartMs_ = todayStartMs;
    reader_ = std::make_unique<Reader>(roots_);
    handed_.clear();
    reader_->startup(todayStartMs - kWindowMs, nowMs);
    seeded_ = true;
    displayRoot_ = openbitfun::displayRoot(roots_);
    return collect(true);
}

Update Source::refresh(std::int64_t nowMs) {
    if (!seeded_) return {};
    reader_->cycle(nowMs, todayStartMs_ - kWindowMs, false);
    return collect(false);
}

Update Source::rediscover(std::int64_t nowMs, std::int64_t todayStartMs) {
    todayStartMs_ = todayStartMs;
    if (!seeded_) return seed(nowMs, todayStartMs);
    reader_->cycle(nowMs, todayStartMs - kWindowMs, true);
    displayRoot_ = openbitfun::displayRoot(roots_);
    return collect(false);
}

Update Source::collect(bool seeded) {
    Update update;
    for (const auto& emission : reader_->emitted()) {
        update.responses.push_back({emission.response, !emission.replaces, seeded || emission.seeded});
    }
    for (const auto& id : reader_->agentIds()) {
        const auto& agent = *reader_->agent(id);
        AgentState state;
        state.id = agent.id;
        state.project = agent.project();
        state.cwdPath = agent.cwdPath();
        state.model = agent.model;
        state.parentId = agent.parentId;
        state.isSubagent = agent.isSubagent();
        state.phase = agent.phase;
        state.inFlightStartMs = agent.inFlightStartMs();
        state.lastLineMs = agent.lastLineMs;
        const auto known = handed_.find(id);
        if (known != handed_.end() && known->second == state) continue;
        handed_[id] = state;
        update.agents[id] = std::move(state);
    }
    return update;
}

}  // namespace agentspeed::openbitfun
