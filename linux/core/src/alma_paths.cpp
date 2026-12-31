#include <algorithm>
#include <set>

#include "agentspeed/alma.hpp"
#include "agentspeed/fs_util.hpp"
#include "agentspeed/location_lists.hpp"

// METRICS 2, 4.25 Roots and discovery: Alma's data folders and the database of each.
namespace agentspeed::alma {

namespace {

std::string variable(const Environment& environment, const std::string& name, const std::string& otherwise) {
    const auto value = environment(name);
    return value && !value->empty() ? *value : otherwise;
}

}  // namespace

std::vector<std::string> automaticFolders(const Environment& environment, const std::string& home) {
    if (auto folder = variable(environment, "ALMA_DATA_DIR", {}); !folder.empty()) return {std::move(folder)};
    return {fsx::join(variable(environment, "XDG_CONFIG_HOME", fsx::join(home, ".config")), "alma"),
            fsx::join(variable(environment, "XDG_DATA_HOME", fsx::join(home, ".local/share")), "alma")};
}

std::string databaseOf(const std::string& folder) { return fsx::join(folder, kDatabaseName); }

bool isDatabaseFile(const std::string& path) { return !path.empty() && fsx::isPlainFile(path); }

std::vector<std::string> databases(const std::vector<std::string>& folders) {
    std::set<std::string> seen;
    std::vector<std::string> out;
    for (const auto& folder : folders) {
        auto database = databaseOf(folder);
        if (folder.empty() || !isDatabaseFile(database) || !seen.insert(resolvedPath(database)).second) continue;
        out.push_back(std::move(database));
    }
    return out;
}

std::string displayRoot(const std::vector<std::string>& folders) {
    const auto found = std::find_if(folders.begin(), folders.end(), [](const std::string& f) { return isDatabaseFile(databaseOf(f)); });
    if (found != folders.end()) return *found;
    return folders.empty() ? std::string() : folders.front();
}

}  // namespace agentspeed::alma
