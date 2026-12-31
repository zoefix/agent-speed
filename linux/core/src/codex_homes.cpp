#include "agentspeed/codex_homes.hpp"

#include <algorithm>
#include <iterator>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/locations.hpp"

namespace agentspeed::codex {

namespace {

constexpr const char* kHome = "home";
constexpr const char* kSessions = "sessions";

// The real `<id>/home` folders of one `codex-accounts` folder.
std::vector<std::string> accountHomes(const std::string& accounts) {
    std::vector<std::string> ids;
    for (const auto& e : fsx::list(accounts)) {
        if (e.stat.directory && e.name.front() != '.') ids.push_back(e.path);
    }
    std::sort(ids.begin(), ids.end());
    if (ids.size() > kMaxAccounts) ids.resize(kMaxAccounts);
    std::vector<std::string> homes;
    for (const auto& id : ids) {
        if (auto home = fsx::join(id, kHome); fsx::isPlainDirectory(home)) homes.push_back(std::move(home));
    }
    return homes;
}

}  // namespace

OrcaFolders OrcaFolders::of(const Environment& environment, const std::string& home) {
    const auto data = fsx::join(paths::orcaDataFolder(environment, home), "orca");
    OrcaFolders folders;
    folders.desktop = paths::normalizeRoot(fsx::join(data, "codex-accounts"));
    folders.headless = paths::normalizeRoot(fsx::join(home, ".local/share/orca/codex-accounts"));
    folders.runtime = paths::normalizeRoot(fsx::join(data, "codex-runtime-home/home"));
    folders.store = paths::normalizeRoot(fsx::join(home, ".codex/sessions"));
    folders.defaultRoot = paths::normalizeRoot(SourceLocations::defaultRoot(SourceKind::Codex, environment, home));
    return folders;
}

OrcaHomes OrcaFolders::homesNow() const {
    OrcaHomes found;
    std::vector<std::string> folders;
    if (!desktop.empty()) folders.push_back(desktop);
    if (!headless.empty() && headless != desktop) folders.push_back(headless);
    for (const auto& folder : folders) {
        auto homes = accountHomes(folder);
        if (homes.empty()) continue;
        found.accountFolders.push_back(folder);
        std::move(homes.begin(), homes.end(), std::back_inserter(found.accounts));
    }
    if (!runtime.empty() && fsx::isPlainDirectory(runtime)) found.runtime = runtime;

    for (const auto& account : found.accounts) {
        auto sessions = fsx::join(account, kSessions);
        const auto stat = fsx::statOf(sessions);
        if (!stat) continue;
        if (stat->directory) {
            found.roots.push_back(std::move(sessions));
        } else if (stat->link && fsx::isDirectory(sessions)) {
            found.sharedHistory = true;
        }
    }
    if (!found.runtime.empty()) {
        if (auto sessions = fsx::join(found.runtime, kSessions); fsx::isPlainDirectory(sessions)) found.roots.push_back(std::move(sessions));
    }
    // Orca shares history through `~/.codex`, whatever `$CODEX_HOME` says.
    const bool keepsHome = !found.accounts.empty() || !found.runtime.empty();
    if (keepsHome && defaultRoot != store) found.roots.insert(found.roots.begin(), store);
    return found;
}

const std::string* Homes::homeOf(const std::string& rollout) const {
    for (const auto& home : orca) {
        if (rollout.size() > home.size() && rollout[home.size()] == '/' && rollout.starts_with(home)) return &home;
    }
    const auto other = linked.find(rollout);
    return other == linked.end() ? nullptr : &other->second;
}

}  // namespace agentspeed::codex
