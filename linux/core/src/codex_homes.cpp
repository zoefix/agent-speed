#include "agentspeed/codex_homes.hpp"

#include <algorithm>
#include <iterator>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/locations.hpp"

namespace agentspeed::paths {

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
    if (ids.size() > kMaxOrcaAccounts) ids.resize(kMaxOrcaAccounts);
    std::vector<std::string> homes;
    for (const auto& id : ids) {
        if (auto home = fsx::join(id, kHome); fsx::isPlainDirectory(home)) homes.push_back(std::move(home));
    }
    return homes;
}

}  // namespace

OrcaCodexFolders OrcaCodexFolders::of(const Environment& environment, const std::string& home) {
    const auto data = fsx::join(orcaDataFolder(environment, home), "orca");
    OrcaCodexFolders folders;
    folders.desktop = normalizeRoot(fsx::join(data, "codex-accounts"));
    folders.headless = normalizeRoot(fsx::join(home, ".local/share/orca/codex-accounts"));
    folders.shared = normalizeRoot(fsx::join(data, "codex-runtime-home"));
    folders.store = normalizeRoot(fsx::join(home, ".codex/sessions"));
    folders.defaultRoot = normalizeRoot(SourceLocations::defaultRoot(SourceKind::Codex, environment, home));
    return folders;
}

std::vector<std::string> OrcaCodexFolders::all() const {
    std::vector<std::string> folders;
    for (const auto* folder : {&desktop, &headless, &shared}) {
        if (!folder->empty()) folders.push_back(*folder);
    }
    return folders;
}

bool OrcaCodexFolders::holds(const std::string& path) const {
    const auto folders = all();
    return std::any_of(folders.begin(), folders.end(), [&](const std::string& folder) { return fsx::isBelow(path, folder); });
}

OrcaCodexHomes OrcaCodexFolders::homesNow() const {
    OrcaCodexHomes found;
    if (desktop.empty()) return found;
    std::vector<std::string> folders{desktop};
    if (headless != desktop) folders.push_back(headless);
    for (const auto& folder : folders) {
        auto homes = accountHomes(folder);
        if (homes.empty()) continue;
        found.accountFolders.push_back(folder);
        std::move(homes.begin(), homes.end(), std::back_inserter(found.accounts));
    }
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
    const auto runtime = fsx::join(shared, kHome);
    const bool hasRuntime = fsx::isPlainDirectory(runtime);
    if (auto sessions = fsx::join(runtime, kSessions); hasRuntime && fsx::isPlainDirectory(sessions)) {
        found.roots.push_back(std::move(sessions));
    }
    // Orca shares history through `~/.codex`, whatever `$CODEX_HOME` says.
    if ((!found.accounts.empty() || hasRuntime) && defaultRoot != store) found.roots.insert(found.roots.begin(), store);
    return found;
}

}  // namespace agentspeed::paths
