#include <algorithm>
#include <set>
#include <utility>

#include "agentspeed/codex_parser.hpp"
#include "agentspeed/monitor.hpp"

// Codex's homes besides the default one, which come and go while the monitor runs: OpenClaw's agent-scoped ones (METRICS
// 4.14) and Orca's, one per account (4.2); its rollouts, of which one file may have names in several homes; and the limits
// Codex writes into them, which the quota reads (QUOTAS 3).
namespace agentspeed {

void Monitor::followCodexHomes() {
    const auto& locations = config_.locations;
    orcaHomes_ = locations.orcaCodex.homesNow();
    if (!locations.codexAutomatic) return;
    const auto listed = locations.codexRootsWith(locations.openClawRootsNow(environment_, home_), orcaHomes_);
    const auto placeOf = [&](const std::string& path) {
        return static_cast<std::size_t>(std::find(listed.begin(), listed.end(), path) - listed.begin());
    };
    std::set<std::string> known;
    for (auto& r : roots_) {
        if (r.family != RootFamily::Codex) continue;
        r.rank = placeOf(r.path);
        // A home of Orca's that is gone leaves the list with its files.
        if (r.whileFound) r.retired = r.rank == listed.size();
        known.insert(r.path);
    }
    for (const auto& path : listed) {
        if (!known.insert(path).second) continue;
        addRoot(RootFamily::Codex, path);
        roots_.back().rank = placeOf(path);
    }
}

Monitor::Rollouts Monitor::discoverRollouts() {
    std::vector<std::size_t> roots;
    for (std::size_t r = 0; r < roots_.size(); ++r) {
        if (roots_[r].family == RootFamily::Codex && roots_[r].enabled && roots_[r].available) roots.push_back(r);
    }
    std::stable_sort(roots.begin(), roots.end(), [this](std::size_t a, std::size_t b) { return roots_[a].rank < roots_[b].rank; });
    Rollouts found;
    std::vector<const RolloutNames::Files*> compared;
    for (const auto r : roots) {
        auto& files = found[r] = discovery::enumerate(roots_[r].path, roots_[r].family, roots_[r].layout);
        if (roots.size() > 1) compared.push_back(&files);
    }
    rolloutNames_.update(compared, [this](const discovery::DiscoveredFile& file) {
        const auto tracked = files_.find(file.path);
        return tracked != files_.end() && tracked->second->tailer->reads(file.device, file.inode);
    });
    for (auto& [r, files] : found) rolloutNames_.removeAliases(files);
    noteCodexHomes(roots.size());
    return found;
}

std::vector<discovery::DiscoveredFile> Monitor::filesOf(std::size_t root, Rollouts& rollouts) const {
    const auto& r = roots_[root];
    if (r.family != RootFamily::Codex) return discovery::enumerate(r.path, r.family, r.layout);
    const auto found = rollouts.find(root);
    if (found == rollouts.end()) return {};
    return std::move(found->second);
}

void Monitor::noteCodexHomes(std::size_t roots) {
    quota::CodexHomes homes;
    if (familyEnabled(RootFamily::Codex) && (!orcaHomes_.accounts.empty() || roots > 1)) {
        homes.several = true;
        homes.sharedHistory = orcaHomes_.sharedHistory;
        homes.orcaFolders = config_.locations.orcaCodex.all();
        homes.names = rolloutNames_.aliases();
    }
    if (codexHomes_ == homes) return;
    codexHomes_ = std::move(homes);
    if (codexHomesObserver_) codexHomesObserver_(*codexHomes_);
}

void Monitor::observeRateLimits(Tracked& file) {
    auto* codex = dynamic_cast<CodexParser*>(file.parser.get());
    if (!codex) return;
    // Without an observer the parser hashes no creator.
    CodexParser::RateLimitObserver observer;
    if (rateLimitObserver_) observer = [this](const quota::RateLimitLine& line) { rateLimitObserver_(line); };
    codex->setRateLimitObserver(std::move(observer));
}

void Monitor::setRateLimitObserver(std::function<void(const quota::RateLimitLine&)> observer) {
    rateLimitObserver_ = std::move(observer);
    for (auto& [path, file] : files_) observeRateLimits(*file);
}

}  // namespace agentspeed
