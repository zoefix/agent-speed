#include "agentspeed/rollout_names.hpp"

#include <algorithm>
#include <map>
#include <string_view>
#include <utility>

namespace agentspeed {

namespace {

std::string_view fileName(const std::string& path) {
    const auto slash = path.find_last_of('/');
    return slash == std::string::npos ? std::string_view(path) : std::string_view(path).substr(slash + 1);
}

struct Name {
    std::size_t root = 0;
    const discovery::DiscoveredFile* file = nullptr;
};

}  // namespace

void RolloutNames::update(const std::vector<const Files*>& roots, const std::function<bool(const discovery::DiscoveredFile&)>& inUse) {
    linked_.clear();
    skipped_.clear();
    std::unordered_set<std::string_view> seen, repeated;
    for (const auto* files : roots) {
        for (const auto& file : *files) {
            const auto name = fileName(file.path);
            if (!seen.insert(name).second) repeated.insert(name);
        }
    }
    if (repeated.empty()) return;
    std::map<std::string_view, std::vector<Name>> groups;
    for (std::size_t root = 0; root < roots.size(); ++root) {
        for (const auto& file : *roots[root]) {
            if (const auto name = fileName(file.path); repeated.contains(name)) groups[name].push_back({root, &file});
        }
    }
    for (auto& [name, found] : groups) {
        std::sort(found.begin(), found.end(), [](const Name& a, const Name& b) {
            return a.root != b.root ? a.root < b.root : a.file->path < b.file->path;
        });
        std::map<std::pair<std::int64_t, std::int64_t>, std::vector<const discovery::DiscoveredFile*>> files;
        for (const auto& [root, file] : found) {
            // An unknown identity equals nothing.
            if (file->inode == 0) continue;
            auto& same = files[{file->device, file->inode}];
            // One path that two roots reach is one name.
            const auto& path = file->path;
            if (std::none_of(same.begin(), same.end(), [&](const auto* other) { return other->path == path; })) same.push_back(file);
        }
        for (auto& [identity, same] : files) {
            if (same.size() < 2) continue;
            const auto used = std::find_if(same.begin(), same.end(), [&](const auto* file) { return inUse(*file); });
            if (used != same.end()) std::rotate(same.begin(), used, used + 1);
            auto& names = linked_.emplace_back();
            for (const auto* file : same) {
                if (!names.empty()) skipped_.insert(file->path);
                names.push_back(file->path);
            }
        }
    }
}

void RolloutNames::removeSkipped(Files& files) const {
    if (!skipped_.empty()) std::erase_if(files, [this](const discovery::DiscoveredFile& file) { return skips(file.path); });
}

}  // namespace agentspeed
