#pragma once

#include <functional>
#include <map>
#include <string>
#include <vector>

#include "agentspeed/discovery.hpp"

// METRICS 4.2 Same file: Orca links one rollout into several Codex homes under one file name (hard links). It is one file,
// read under one of its names.
namespace agentspeed {

class RolloutNames {
public:
    // The files of one root as a discovery gives them.
    using Files = std::vector<discovery::DiscoveredFile>;

    // Takes a complete discovery: the files of every Codex root, the roots in list order; none of them with a single root,
    // where nothing is compared. `inUse`: the path is read already and still names the file it was read as. Such a name
    // stays in use; else the first in root order, then in path order, is.
    void update(const std::vector<const Files*>& roots, const std::function<bool(const discovery::DiscoveredFile&)>& inUse);

    // The other names, which are not read, each with the name in use of its file.
    const std::map<std::string, std::string>& aliases() const { return aliases_; }
    void removeAliases(Files& files) const;

private:
    std::map<std::string, std::string> aliases_;
};

}  // namespace agentspeed
