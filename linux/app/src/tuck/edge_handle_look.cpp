#include "tuck/edge_handle_look.hpp"

#include <QLinearGradient>
#include <QPainter>
#include <algorithm>
#include <cmath>

namespace tuck {

namespace {

constexpr double kCorner = 5;
constexpr double kOverhang = 8;

QColor color(const orb::Rgba& c, double share = 1) { return QColor::fromRgbF(c.r, c.g, c.b, static_cast<float>(std::clamp(c.a * share, 0.0, 1.0))); }

QRectF pillRect(const HandlePose& h) {
    const double reach = kGrownDepth + kOverhang;
    switch (h.edge) {
        case Edge::Left: return {h.rest.left() + h.depth - reach, h.rest.top(), reach, h.rest.height()};
        case Edge::Right: return {h.rest.right() - h.depth, h.rest.top(), reach, h.rest.height()};
        case Edge::Top: return {h.rest.left(), h.rest.top() + h.depth - reach, h.rest.width(), reach};
        case Edge::Bottom: break;
    }
    return {h.rest.left(), h.rest.bottom() - h.depth, h.rest.width(), reach};
}

QPainterPath rounded(const QRectF& rect, double radius) {
    QPainterPath path;
    path.addRoundedRect(rect, radius, radius);
    return path;
}

// A soft light or shadow around `rect`, `reach` wide, outside `hole` only: rings that add up to `share` of the color at
// the rectangle and fade out like a blur.
void paintHalo(QPainter& p, const QRectF& rect, double radius, double reach, const orb::Rgba& tint, double share, const QPainterPath& hole = {}) {
    constexpr int rings = 8;
    constexpr double sum = rings * (rings + 1) / 2.0;
    for (int i = rings; i >= 1; --i) {
        const double d = reach * i / rings;
        const QPainterPath ring = rounded(rect.adjusted(-d, -d, d, d), radius + d);
        p.fillPath(hole.isEmpty() ? ring : ring.subtracted(hole), color(tint, share * (rings + 1 - i) / sum));
    }
}

// A bar of `length` in the middle of the pill, on whole pixels across it so that 3 pt stay sharp at 100 %.
QRectF barRect(const HandlePose& h, double length, double dpr) {
    constexpr double width = HandleLook::kBarWidth;
    const double gap = std::round((h.depth - width) / 2 * dpr) / dpr;
    const QPointF c = h.rest.center();
    switch (h.edge) {
        case Edge::Left: return {h.rest.left() + gap, c.y() - length / 2, width, length};
        case Edge::Right: return {h.rest.right() - gap - width, c.y() - length / 2, width, length};
        case Edge::Top: return {c.x() - length / 2, h.rest.top() + gap, length, width};
        case Edge::Bottom: break;
    }
    return {c.x() - length / 2, h.rest.bottom() - gap - width, length, width};
}

}  // namespace

Bar Bar::mixed(const Bar& to, double t) const {
    t = std::clamp(t, 0.0, 1.0);
    return {filled + (to.filled - filled) * t, track.mix(to.track, t), fill.mix(to.fill, t), glow + (to.glow - glow) * t};
}

Bar HandleLook::bar(const Reading& reading) const {
    const auto tokens = orb::Tokens::forDark(dark);
    if (!reading.heat) return {kBarWidth, highContrast ? tokens.secondaryText : tokens.secondaryText.opacity(0.35), tokens.heat(0).withAlpha(0), 0};
    const double heat = std::clamp(*reading.heat, 0.0, 1.0);
    // In half points; a dot at least while the window is active.
    const double filled = std::max(kBarWidth, std::round(kBarLength * heat * 2) / 2);
    return {filled, highContrast ? tokens.secondaryText.opacity(0.5) : tokens.unlitSegment, tokens.heat(heat),
            reading.glows && !highContrast ? (dark ? 0.9 : 0.55) : 0.0};
}

QPainterPath pillPath(const HandlePose& pose) { return rounded(pillRect(pose), kCorner); }

void paintHandle(QPainter& p, const HandlePose& pose, const HandleLook& look, const Bar& bar) {
    const auto tokens = orb::Tokens::forDark(look.dark);
    const QRectF rect = pillRect(pose);
    const QPainterPath pill = rounded(rect, kCorner);
    // The part of the pill this side of the edge, from top to bottom.
    const double top = pose.edge == Edge::Top ? pose.rest.top() : rect.top();
    const double bottom = pose.edge == Edge::Bottom ? pose.rest.bottom() : rect.bottom();
    p.save();
    p.setRenderHint(QPainter::Antialiasing);
    p.setPen(Qt::NoPen);

    // Shadow: 1 pt down, only around the pill so that it never darkens the glass.
    if (look.composited) paintHalo(p, rect.translated(0, 1), kCorner, 6, tokens.shadow, 0.5, pill);
    const double bodyOpacity = look.highContrast || !look.composited ? 1 : look.dark ? 0.88 : 0.94;
    QLinearGradient body(QPointF(0, top), QPointF(0, bottom));
    body.setColorAt(0, color(tokens.bodyTop, bodyOpacity));
    body.setColorAt(1, color(tokens.bodyBottom, bodyOpacity));
    p.fillPath(pill, body);

    p.setBrush(Qt::NoBrush);
    if (look.highContrast) {
        p.setPen(QPen(color(look.dark ? orb::Rgba::white(0.42f) : orb::Rgba::black(0.45f)), 1));
        p.drawPath(rounded(rect.adjusted(0.5, 0.5, -0.5, -0.5), kCorner - 0.5));
    } else {
        // Rim: a highlight that fades out downwards, inside a hairline.
        QLinearGradient rim(QPointF(0, top), QPointF(0, bottom));
        rim.setColorAt(0, color(tokens.rimTop));
        rim.setColorAt(1, color(tokens.rimTop, 0));
        p.setPen(QPen(QBrush(rim), 1));
        p.drawPath(rounded(rect.adjusted(0.5, 0.5, -0.5, -0.5), kCorner - 0.5));
        p.setPen(QPen(color(tokens.outerStroke), 0.5));
        p.drawPath(rounded(rect.adjusted(0.25, 0.25, -0.25, -0.25), kCorner - 0.25));
    }

    p.setPen(Qt::NoPen);
    const double dpr = p.device() ? p.device()->devicePixelRatioF() : 1;
    constexpr double radius = HandleLook::kBarWidth / 2;
    p.fillPath(rounded(barRect(pose, HandleLook::kBarLength, dpr), radius), color(bar.track));
    const QRectF filled = barRect(pose, bar.filled, dpr);
    if (bar.glow > 0 && look.composited) paintHalo(p, filled, radius, 7, bar.fill, 0.6 * bar.glow);
    p.fillPath(rounded(filled, radius), color(bar.fill));
    p.restore();
}

}  // namespace tuck
