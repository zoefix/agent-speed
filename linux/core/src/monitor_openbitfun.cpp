#include "agentspeed/monitor.hpp"
#include "agentspeed/openbitfun_source.hpp"

// OpenBitFun (METRICS 4.21): the ledgers and homes of its location list, read by one reader. Rediscovery resolves the
// roots and the session folders again and retries the waiting records.
namespace agentspeed {

void Monitor::initOpenBitFun() {
    const auto& roots = config_.locations.openBitFunRoots;
    if (config_.enabled.contains(SourceKind::OpenBitFun) && !roots.empty()) openBitFun_ = std::make_unique<openbitfun::Source>(roots);
}

void Monitor::seedOpenBitFun(std::int64_t todayStartMs) {
    if (!openBitFun_ || openBitFunSeeded_) return;
    applyOpenBitFun(openBitFun_->seed(clockMs_, todayStartMs));
    openBitFunSeeded_ = true;
}

bool Monitor::refreshOpenBitFun(bool discover, std::int64_t nowMs, std::int64_t todayStartMs) {
    if (!openBitFun_ || !openBitFunSeeded_) return false;
    return applyOpenBitFun(discover ? openBitFun_->rediscover(nowMs, todayStartMs) : openBitFun_->refresh(nowMs));
}

bool Monitor::applyOpenBitFun(const openbitfun::Update& update) {
    bool pushed = false;
    for (const auto& [id, agent] : update.agents) {
        if (!agent.lastLineMs) continue;
        AgentInfo info;
        info.id = id;
        info.source = SourceKind::OpenBitFun;
        info.project = agent.project;
        info.model = agent.model;
        info.isSubagent = agent.isSubagent;
        info.phase = agent.phase;
        info.inFlightStartMs = agent.inFlightStartMs;
        info.lastLineMs = agent.lastLineMs;
        // A sub-agent session's parent is the agent of `relationship.parentSessionId`, when tracked (METRICS 6.7).
        pushInfo(std::move(info), {id, LinkKind::OpenBitFunSession, id, agent.parentId, std::nullopt, 0});
        pushed = true;
    }
    for (const auto& emitted : update.responses) upsert(emitted.response, emitted.completion, emitted.seeded);
    return pushed || !update.responses.empty();
}

// METRICS 2.1: the first root that names a ledger or a home now, else the first root, and whether one does.
std::pair<std::string, bool> Monitor::openBitFunStatus() const {
    if (openBitFun_) return {openBitFun_->displayRoot(), openBitFun_->available()};
    const auto& roots = config_.locations.openBitFunRoots;
    return {openbitfun::displayRoot(roots), !openbitfun::rootsOf(roots).empty()};
}

}  // namespace agentspeed
