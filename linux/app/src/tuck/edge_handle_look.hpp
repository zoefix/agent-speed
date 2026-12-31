#pragma once

#include <QPainterPath>
#include <QRectF>
#include <optional>

#include "orb/color.hpp"
#include "tuck/edge_tuck_geometry.hpp"

class QPainter;

// The picture of an edge handle (DESIGN 2, *Tuck into the edge*): a slim pill growing out of the screen edge in the orb's
// own body, rim, shadow and unlit token, so that it reads as a sliver of the window it stands for, with a live bar that
// still tells whether the agents run and how fast.
namespace tuck {

// What the live bar shows.
struct Reading {
    std::optional<double> heat;  // the window's heat, 0…1; none while it is idle
    bool glows = false;          // from the overdrive tier up
    bool operator==(const Reading&) const = default;
};

// The live bar as drawn, so that one reading can ease into the next.
struct Bar {
    double filled = 0;      // length of the filled part, from the bar's center outwards
    orb::Rgba track, fill;  // the fill is clear while idle
    double glow = 0;        // the glow's share of the fill
    Bar mixed(const Bar& to, double t) const;
};

struct HandleLook {
    // Room for the shadow and the glow around the grown pill.
    static constexpr double kMargin = 12;
    static constexpr double kBarWidth = 3, kBarLength = 28;

    bool dark = true;
    // An opaque body with a 1 pt outline, and no glow.
    bool highContrast = false;
    // Something blends windows with what is behind them; else the pill is opaque and stands without shadow or glow.
    bool composited = true;

    Bar bar(const Reading& reading) const;
    bool operator==(const HandleLook&) const = default;
};

// A handle in its window: `rest` is its place there, `depth` how far it reaches in now.
struct HandlePose {
    Edge edge = Edge::Right;
    QRectF rest;
    double depth = kDepth;
};

// The pill of a handle: only its inner corners are round, for it goes on past the edge, where its window cuts it.
QPainterPath pillPath(const HandlePose& pose);
void paintHandle(QPainter& p, const HandlePose& pose, const HandleLook& look, const Bar& bar);

}  // namespace tuck
