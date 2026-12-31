#include "tuck/edge_tuck_geometry.hpp"

#include <algorithm>
#include <cmath>

namespace tuck {

namespace {

double distance(QPointF center, double half, Edge edge, const QRectF& usable) {
    switch (edge) {
        case Edge::Left: return center.x() - half - usable.left();
        case Edge::Right: return usable.right() - center.x() - half;
        case Edge::Top: return center.y() - half - usable.top();
        case Edge::Bottom: break;
    }
    return usable.bottom() - center.y() - half;
}

bool isDocked(QPointF center, double half, Edge edge, const QRectF& usable) { return distance(center, half, edge, usable) <= kDockReach; }

struct Span {
    double low, high;
};

double redockedOnAxis(double at, double half, Span usable, double newHalf, Span newUsable) {
    const double toLow = at - half - usable.low, toHigh = usable.high - at - half;
    if (toLow <= kDockReach && toLow <= toHigh) at = newUsable.low + toLow + newHalf;
    else if (toHigh <= kDockReach) at = newUsable.high - toHigh - newHalf;
    return std::clamp(at, newUsable.low + newHalf, std::max(newUsable.low + newHalf, newUsable.high - newHalf));
}

// `depth` deep from the edge, from `start` for `length` along it.
QRectF strip(Edge edge, const QRectF& usable, double start, double length, double depth) {
    switch (edge) {
        case Edge::Left: return {usable.left(), start, depth, length};
        case Edge::Right: return {usable.right() - depth, start, depth, length};
        case Edge::Top: return {start, usable.top(), length, depth};
        case Edge::Bottom: break;
    }
    return {start, usable.bottom() - depth, length, depth};
}

}  // namespace

QString edgeName(Edge edge) {
    switch (edge) {
        case Edge::Left: return QStringLiteral("left");
        case Edge::Right: return QStringLiteral("right");
        case Edge::Top: return QStringLiteral("top");
        case Edge::Bottom: break;
    }
    return QStringLiteral("bottom");
}

std::optional<Edge> edgeNamed(const QString& name) {
    for (const Edge edge : kEdges) {
        if (name == edgeName(edge)) return edge;
    }
    return std::nullopt;
}

std::optional<Edge> chosenEdge(QPointF released, QPointF resting, double half, const QRectF& usable) {
    std::optional<Edge> nearest;
    for (const Edge edge : kEdges) {
        if (!isDocked(released, half, edge, usable) || !isDocked(resting, half, edge, usable)) continue;
        if (!nearest || distance(released, half, edge, usable) < distance(released, half, *nearest, usable)) nearest = edge;
    }
    return nearest;
}

std::optional<Edge> dockedEdge(std::optional<Edge> chosen, QPointF center, double half, const QRectF& usable) {
    if (chosen && isDocked(center, half, *chosen, usable)) return chosen;
    const auto nearer = [&](Edge low, Edge high) { return distance(center, half, low, usable) <= distance(center, half, high, usable) ? low : high; };
    for (const Edge edge : {nearer(Edge::Left, Edge::Right), nearer(Edge::Top, Edge::Bottom)}) {
        if (isDocked(center, half, edge, usable)) return edge;
    }
    return std::nullopt;
}

QPointF redocked(QPointF center, double half, const QRectF& usable, double newHalf, const QRectF& newUsable) {
    return {redockedOnAxis(center.x(), half, {usable.left(), usable.right()}, newHalf, {newUsable.left(), newUsable.right()}),
            redockedOnAxis(center.y(), half, {usable.top(), usable.bottom()}, newHalf, {newUsable.top(), newUsable.bottom()})};
}

QRectF handleAt(Edge edge, QPointF center, const QRectF& usable, const std::vector<QRectF>& taken) {
    const bool vertical = isVertical(edge);
    const double low = vertical ? usable.top() : usable.left();
    const double room = vertical ? usable.height() : usable.width();
    const double length = std::min(kLength, room);
    const double depth = std::min(kDepth, vertical ? usable.width() : usable.height());
    const auto inside = [&](double start) { return std::clamp(std::round(start), low, low + room - length); };
    const auto at = [&](double start) { return strip(edge, usable, start, length, depth); };
    const auto isFree = [&](double start) {
        const QRectF target = targetOf(edge, at(start), usable);
        return std::none_of(taken.begin(), taken.end(), [&](const QRectF& other) { return other.intersects(target); });
    };
    const double wanted = inside((vertical ? center.y() : center.x()) - length / 2);
    if (isFree(wanted)) return at(wanted);
    // Beside one of the others, on the side with the shorter way.
    std::optional<double> nearest;
    for (const auto& other : taken) {
        const double before = (vertical ? other.top() : other.left()) - kTargetOverhang - length;
        const double after = (vertical ? other.bottom() : other.right()) + kTargetOverhang;
        for (const double start : {inside(before), inside(after)}) {
            if (isFree(start) && (!nearest || std::abs(start - wanted) < std::abs(*nearest - wanted))) nearest = start;
        }
    }
    return at(nearest.value_or(wanted));
}

QRectF targetOf(Edge edge, const QRectF& handle, const QRectF& usable) {
    const bool vertical = isVertical(edge);
    const double start = (vertical ? handle.top() : handle.left()) - kTargetOverhang;
    const double length = (vertical ? handle.height() : handle.width()) + 2 * kTargetOverhang;
    return strip(edge, usable, start, length, kTargetDepth) & usable;
}

QRegion corridorOf(const QRectF& target, QPointF center, const QRegion& window) {
    return QRegion((target | QRectF(center, QSizeF(1, 1))).toAlignedRect()) - window;
}

Frame frameAt(double progress, const QRectF& body, const QRectF& handle, bool crossfade) {
    const double start = crossfade ? 0 : kFadeStart;
    const double faded = std::clamp((progress - start) / (1 - start), 0.0, 1.0);
    if (crossfade) return {body, 1 - faded, faded};
    const auto mix = [progress](double from, double to) { return from + (to - from) * progress; };
    return {QRectF(mix(body.x(), handle.x()), mix(body.y(), handle.y()), mix(body.width(), handle.width()), mix(body.height(), handle.height())),
            1 - faded, faded};
}

QRectF pictureIn(const QRectF& window, const QRectF& body, const QRectF& drawn) {
    if (body.isEmpty()) return window;
    const double scaleX = drawn.width() / body.width(), scaleY = drawn.height() / body.height();
    return {drawn.x() - (body.x() - window.x()) * scaleX, drawn.y() - (body.y() - window.y()) * scaleY, window.width() * scaleX,
            window.height() * scaleY};
}

}  // namespace tuck
