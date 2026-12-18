#include "agentspeed/share/still.hpp"

#include <algorithm>
#include <cmath>

#include "agentspeed/character/rig.hpp"

namespace agentspeed::share {

std::optional<std::pair<double, double>> restOffset(const std::vector<double>& vertices, const std::vector<double>& uv) {
    if (vertices.size() != uv.size() || vertices.size() < 2) return std::nullopt;
    const double dx = vertices[0] - uv[0], dy = vertices[1] - uv[1];
    for (std::size_t i = 0; i + 1 < vertices.size(); i += 2) {
        if (std::abs(vertices[i] - uv[i] - dx) > 0.75 || std::abs(vertices[i + 1] - uv[i + 1] - dy) > 0.75) return std::nullopt;
    }
    return std::pair(dx, dy);
}

std::optional<std::vector<StillPart>> restLayout(const character::Rig& rig) {
    if (!(rig.canvasWidth >= 1 && rig.canvasHeight >= 1 && rig.canvasWidth <= 4096 && rig.canvasHeight <= 4096)) return std::nullopt;
    const auto values = rig.defaults();
    std::vector<character::Affine2> world;
    rig.worldTransforms(values, world);
    std::vector<double> opacities;
    rig.opacities(values, opacities);
    std::vector<StillPart> parts;
    std::vector<double> skinned;
    for (std::size_t index = 0; index < rig.parts.size(); ++index) {
        const double opacity = index < opacities.size() ? opacities[index] : 1;
        if (opacity < 0.002) continue;
        const auto& part = rig.parts[index];
        rig.skin(static_cast<int>(index), world, skinned);
        const auto offset = restOffset(skinned, part.uv);
        if (!offset) return std::nullopt;
        parts.push_back({skinned, part.triangles, std::min(opacity, 1.0), offset->first, offset->second});
    }
    return parts;
}

}  // namespace agentspeed::share
