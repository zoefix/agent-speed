#include <algorithm>
#include <array>
#include <set>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/location_lists.hpp"
#include "agentspeed/minimax.hpp"
#include "agentspeed/text.hpp"

// METRICS 2, 4.24 Roots and discovery: the data folder, the profile folders and the user locations of MiniMax Code.
namespace agentspeed::minimax {

namespace {

constexpr std::string_view kProfilePrefix = ".minimax-";
// What a user location may be, in lookup order: a data folder, its `v2` folder, its `v2/sqlite` folder.
constexpr std::array<const char*, 3> kLocationTails = {"v2/sqlite/runtime-state.sqlite", "sqlite/runtime-state.sqlite", "runtime-state.sqlite"};

std::optional<std::string> trimmedVariable(const Environment& environment, const std::string& name) {
    const auto value = environment(name);
    if (!value || !text::hasVisibleText(*value)) return std::nullopt;
    return text::strip(*value);
}

bool isAlphanumeric(char c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'); }

// `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`, without `..` and not ending with `.` (the runtime's profile names).
bool isProfileName(std::string_view name) {
    if (name.empty() || name.size() > 64 || !isAlphanumeric(name.front()) || name.back() == '.') return false;
    if (name.find("..") != std::string_view::npos) return false;
    return std::all_of(name.begin(), name.end(), [](char c) { return isAlphanumeric(c) || c == '.' || c == '_' || c == '-'; });
}

}  // namespace

std::string dataFolder(const Environment& environment, const std::string& home) {
    if (auto folder = trimmedVariable(environment, "MINIMAX_DATA_DIR")) return *folder;
    if (auto folder = trimmedVariable(environment, "MAVIS_DATA_DIR")) return *folder;
    return fsx::join(home, ".minimax");
}

std::vector<std::string> profileFolders(const std::string& home) {
    std::vector<std::string> names;
    for (const auto& entry : fsx::list(home)) {
        const std::string_view name(entry.name);
        if (name.size() > kProfilePrefix.size() && name.starts_with(kProfilePrefix) && isProfileName(name.substr(kProfilePrefix.size()))) {
            names.push_back(entry.name);
        }
    }
    std::sort(names.begin(), names.end());
    std::vector<std::string> out;
    for (const auto& name : names) out.push_back(fsx::join(home, name));
    return out;
}

std::vector<std::string> automaticFolders(const Environment& environment, const std::string& home) {
    std::vector<std::string> out{dataFolder(environment, home)};
    for (auto& folder : profileFolders(home)) out.push_back(std::move(folder));
    return out;
}

std::string databaseOf(const std::string& folder) { return fsx::join(folder, kLocationTails.front()); }

bool isDatabaseFile(const std::string& path) { return !path.empty() && fsx::isPlainFile(path); }

std::optional<std::string> resolveLocation(const std::string& folder) {
    if (folder.empty()) return std::nullopt;
    for (const auto* tail : kLocationTails) {
        if (auto candidate = fsx::join(folder, tail); isDatabaseFile(candidate)) return candidate;
    }
    return std::nullopt;
}

std::string expectedDatabaseOf(const std::string& folder) {
    if (auto database = resolveLocation(folder)) return *database;
    for (const auto* tail : kLocationTails) {
        auto candidate = fsx::join(folder, tail);
        if (fsx::isDirectory(fsx::parentOf(candidate))) return candidate;
    }
    return fsx::join(folder, kDatabaseName);
}

std::string folderOfDatabase(const std::string& database) { return fsx::parentOf(fsx::parentOf(fsx::parentOf(database))); }

std::vector<std::string> Root::databasesNow() const {
    std::vector<std::string> out;
    switch (kind) {
        case Kind::DataFolder:
            if (auto database = databaseOf(path); isDatabaseFile(database)) out.push_back(std::move(database));
            break;
        case Kind::Profiles:
            for (const auto& folder : profileFolders(path)) {
                if (auto database = databaseOf(folder); isDatabaseFile(database)) out.push_back(std::move(database));
            }
            break;
        case Kind::Location:
            if (auto database = resolveLocation(path)) out.push_back(std::move(*database));
            break;
    }
    return out;
}

std::vector<std::string> databases(const std::vector<Root>& roots) {
    std::set<std::string> seen;
    std::vector<std::string> out;
    for (const auto& root : roots) {
        for (auto& database : root.databasesNow()) {
            if (seen.insert(resolvedPath(database)).second) out.push_back(std::move(database));
        }
    }
    return out;
}

std::string displayRoot(const std::vector<Root>& roots) {
    for (const auto& root : roots) {
        const auto found = root.databasesNow();
        if (found.empty()) continue;
        return root.kind == Root::Kind::Profiles ? folderOfDatabase(found.front()) : root.path;
    }
    return roots.empty() ? std::string() : roots.front().path;
}

std::pair<std::optional<std::string>, std::optional<std::string>> splitModel(const std::optional<std::string>& raw) {
    if (!raw || !text::hasVisibleText(*raw)) return {std::nullopt, std::nullopt};
    auto value = text::strip(*raw);
    const auto slash = value.find('/');
    if (slash != std::string::npos && slash > 0 && slash + 1 < value.size()) return {value.substr(slash + 1), value.substr(0, slash)};
    return {std::move(value), std::nullopt};
}

void Owners::add(std::string_view msgId, std::string_view session) {
    owners_.try_emplace(std::hash<std::string_view>{}(msgId), std::hash<std::string_view>{}(session));
}

bool Owners::ownedByOther(std::string_view msgId, std::string_view session) const {
    const auto it = owners_.find(std::hash<std::string_view>{}(msgId));
    return it != owners_.end() && it->second != std::hash<std::string_view>{}(session);
}

}  // namespace agentspeed::minimax
