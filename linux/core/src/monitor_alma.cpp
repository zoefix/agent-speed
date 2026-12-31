#include "agentspeed/alma_source.hpp"
#include "agentspeed/monitor.hpp"

// Alma (METRICS 4.25): one chat database per data folder of the list. Rediscovery looks the databases up again, and a
// list that changed starts every reader over.
namespace agentspeed {

void Monitor::initAlma() {
    const auto& roots = config_.locations.almaRoots;
    if (config_.enabled.contains(SourceKind::Alma) && !roots.empty()) alma_ = std::make_unique<alma::Source>(roots, deduper_);
}

void Monitor::seedAlma(std::int64_t todayStartMs) {
    if (!alma_ || almaSeeded_) return;
    for (const auto& update : alma_->seed(todayStartMs)) applyAlma(update, true);
    almaSeeded_ = true;
}

// The 1-second check reads every database whose file or `-wal` changed; rediscovery looks the databases up again first.
bool Monitor::refreshAlma(bool discover, std::int64_t todayStartMs) {
    if (!alma_ || !almaSeeded_) return false;
    bool changed = false;
    for (const auto& update : discover ? alma_->rediscover(todayStartMs) : alma_->refresh()) changed |= applyAlma(update, update.seeded);
    return changed;
}

bool Monitor::applyAlma(const alma::Update& update, bool seeded) {
    for (const auto& id : update.removed) {
        almaPushed_.erase(id);
        removeAgent(id);
    }
    bool pushed = false;
    for (const auto& [id, agent] : update.agents) {
        if (!agent.lastLineMs) continue;
        if (const auto known = almaPushed_.find(id); known != almaPushed_.end() && known->second == agent) continue;
        almaPushed_[id] = agent;
        AgentInfo info;
        info.id = id;
        info.source = SourceKind::Alma;
        info.project = agent.project;
        info.model = agent.model;
        info.isSubagent = agent.isSubagent;
        info.phase = agent.phase;
        info.inFlightStartMs = agent.inFlightStartMs;
        info.lastLineMs = agent.lastLineMs;
        // A sub-agent's parent is its thread's agent, a side chat's that of the thread it is beside (METRICS 6.7).
        pushInfo(std::move(info), {id, LinkKind::AlmaAgent, id, agent.parentAgentId, std::nullopt, 0});
        pushed = true;
    }
    // A call without a thread has no agent (`<database path>#background`) and counts in every total.
    for (const auto& [response, completion] : update.responses) upsert(response, completion, seeded);
    return pushed || !update.responses.empty() || !update.removed.empty();
}

// METRICS 2.1: the first data folder that has a database, else the first one, and whether any has.
std::pair<std::string, bool> Monitor::almaStatus() const {
    if (alma_) return {alma_->displayRoot(), alma_->available()};
    const auto& roots = config_.locations.almaRoots;
    return {alma::displayRoot(roots), !alma::databases(roots).empty()};
}

}  // namespace agentspeed
