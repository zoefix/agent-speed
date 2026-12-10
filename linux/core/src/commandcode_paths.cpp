#include "agentspeed/commandcode.hpp"

#include "agentspeed/fs_util.hpp"
#include "agentspeed/text.hpp"

namespace agentspeed::commandcode {

std::string automaticRoot(const Environment& environment, const std::string& home) {
    const auto variable = environment("HOME");
    return fsx::join(variable && text::hasVisibleText(*variable) ? *variable : home, ".commandcode/projects");
}

}  // namespace agentspeed::commandcode
