#include "agentspeed/minimax_source.hpp"
#include "agentspeed/monitor.hpp"

// MiniMax Code (METRICS 4.24): one runtime database per data folder of the list. Rediscovery resolves the roots again,
// new profile folders included, and a list of databases that changed starts every reader over.
namespace agentspeed {

void Monitor::initMiniMax() {
    const auto& roots = config_.locations.miniMaxRoots;
    if (config_.enabled.contains(SourceKind::MiniMaxCode) && !roots.empty()) miniMax_ = std::make_unique<minimax::Source>(roots, deduper_);
}

void Monitor::seedMiniMax(std::int64_t todayStartMs) {
    if (!miniMax_ || miniMaxSeeded_) return;
    for (const auto& update : miniMax_->seed(todayStartMs)) applyMiniMax(update, true);
    miniMaxSeeded_ = true;
}

// The 1-second check reads every database whose file or `-wal` changed; rediscovery resolves the roots again first.
bool Monitor::refreshMiniMax(bool discover, std::int64_t todayStartMs) {
    if (!miniMax_ || !miniMaxSeeded_) return false;
    bool changed = false;
    for (const auto& update : discover ? miniMax_->rediscover(todayStartMs) : miniMax_->refresh()) changed |= applyMiniMax(update, update.seeded);
    return changed;
}

bool Monitor::applyMiniMax(const minimax::Update& update, bool seeded) {
    for (const auto& id : update.removed) {
        miniMaxPushed_.erase(id);
        windowActions_.erase(id);
        removeAgent(id);
    }
    bool pushed = false;
    for (const auto& [id, agent] : update.agents) {
        if (!agent.lastLineMs) continue;
        if (const auto known = miniMaxPushed_.find(id); known != miniMaxPushed_.end() && known->second == agent) continue;
        miniMaxPushed_[id] = agent;
        AgentInfo info;
        info.id = id;
        info.source = SourceKind::MiniMaxCode;
        info.project = agent.project;
        info.model = agent.model;
        info.isSubagent = agent.isSubagent;
        info.phase = agent.phase;
        info.inFlightStartMs = agent.inFlightStartMs;
        info.lastLineMs = agent.lastLineMs;
        // A sub-agent session's parent is its database's session of `parent_session_id`, when tracked (METRICS 6.7).
        pushInfo(std::move(info), {id, LinkKind::MiniMaxSession, id, agent.parentAgentId, std::nullopt, 0});
        pushed = true;
    }
    // Responses and the tool calls of their steps (METRICS 6.10), in the order the rows were read.
    for (const auto& emitted : update.emitted) {
        if (emitted.response) {
            upsert(*emitted.response, emitted.completion, seeded);
            continue;
        }
        const auto& tool = *emitted.tool;
        auto& reader = windowActions_[tool.agentId];
        if (!reader) reader = makeActions(tool.agentId, SourceKind::MiniMaxCode);
        reader->setSeeding(seeded);
        const auto& action = tool.action;
        reader->record({{work::ToolEvent::Kind::Call, tool.callId, action.tool, action.digest, std::nullopt}}, action.callMs, action.model);
        if (action.resultMs) reader->record({{work::ToolEvent::Kind::Result, tool.callId, {}, {}, action.failed}}, *action.resultMs, action.model);
    }
    return pushed || !update.emitted.empty() || !update.removed.empty();
}

// METRICS 2.1: the folder of the first root that names an existing database, else the first root, and whether any does.
std::pair<std::string, bool> Monitor::miniMaxStatus() const {
    if (miniMax_) return {miniMax_->displayRoot(), miniMax_->available()};
    const auto& roots = config_.locations.miniMaxRoots;
    return {minimax::displayRoot(roots), !minimax::databases(roots).empty()};
}

}  // namespace agentspeed
