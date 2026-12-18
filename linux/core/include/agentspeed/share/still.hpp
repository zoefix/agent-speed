#pragma once

#include <cstdint>
#include <optional>
#include <utility>
#include <vector>

namespace agentspeed::character {
class Rig;
}

// SHARE 4: a character still for a card — the idle rig at rest (every parameter at its default), each visible part an
// atlas cut-out placed by one offset.
namespace agentspeed::share {

struct StillPart {
    // Canvas positions (x y pairs) and their triangles.
    std::vector<double> vertices;
    std::vector<std::uint32_t> triangles;
    double opacity = 1;
    // Atlas pixel (u, v), top-left origin, lands on canvas (u + dx, v + dy).
    double dx = 0, dy = 0;
};

// The single offset from atlas to canvas of a part at rest; nullopt when its vertices do not keep the atlas layout
// (within 0.75 px).
std::optional<std::pair<double, double>> restOffset(const std::vector<double>& vertices, const std::vector<double>& uv);
// Every visible part of the rig at rest, in draw order; nullopt when one does not sit on the atlas by a plain offset or
// the canvas is empty or larger than 4096 px.
std::optional<std::vector<StillPart>> restLayout(const character::Rig& rig);

}  // namespace agentspeed::share
