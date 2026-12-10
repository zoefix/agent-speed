#pragma once

#include <functional>
#include <optional>
#include <string>

// METRICS 4.22: where Command Code keeps its sessions.
namespace agentspeed::commandcode {

using Environment = std::function<std::optional<std::string>(const std::string&)>;

// The automatic entry's root: `<home>/.commandcode/projects`, with `<home>` = `$HOME` when it is not blank (Python
// whitespace), used as it is, else the home folder. No variable of Command Code's own moves it.
std::string automaticRoot(const Environment& environment, const std::string& home);

}  // namespace agentspeed::commandcode
