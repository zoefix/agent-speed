#include "share/share_backdrop.hpp"

#include <QHash>
#include <QLinearGradient>
#include <QPainter>
#include <QPainterPath>
#include <QRadialGradient>
#include <algorithm>
#include <cmath>
#include <vector>

#include "share/share_style.hpp"

namespace share {

namespace {

constexpr QPointF kFigureCenter(400, 300);
constexpr double kFloor = 590;
constexpr double kFigureMaxHeight = 452;
constexpr double kFigureMaxWidth = 220;
constexpr double kFigureRightEdge = 514;

void glow(QPainter& p, const QColor& color, double opacity, double diameter, QPointF center, double squash = 1) {
    QRadialGradient gradient(QPointF(0, 0), diameter / 2);
    gradient.setColorAt(0, withAlpha(color, opacity));
    gradient.setColorAt(0.5, withAlpha(color, opacity * 0.35));
    gradient.setColorAt(1, withAlpha(color, 0));
    p.save();
    p.translate(center);
    p.scale(1, squash);
    p.setPen(Qt::NoPen);
    p.setBrush(gradient);
    p.drawEllipse(QPointF(0, 0), diameter / 2, diameter / 2);
    p.restore();
}

// 36 ticks on a 270° sweep, lit from faint to bright in the accent, like the orb's LED gauge at speed.
void dial(QPainter& p, const QColor& accent, QPointF center, double radius) {
    constexpr int count = 36;
    for (int index = 0; index < count; ++index) {
        const double progress = static_cast<double>(index) / (count - 1);
        const double angle = (135 + 270 * progress) * M_PI / 180;
        const QPointF direction(std::cos(angle), std::sin(angle));
        const bool lit = progress < 0.8;
        QPen pen(lit ? withAlpha(accent, 0.08 + 0.42 * progress) : QColor::fromRgbF(1, 1, 1, 0.06f), 3.2);
        pen.setCapStyle(Qt::RoundCap);
        p.setPen(pen);
        p.drawLine(center + direction * (radius - 13), center + direction * radius);
    }
    p.setPen(QPen(QColor::fromRgbF(1, 1, 1, 0.035f), 1));
    p.setBrush(Qt::NoBrush);
    p.drawEllipse(center, radius - 24, radius - 24);
}

// Fine film grain from a fixed seed, so every export of the same card is identical.
void grain(QPainter& p) {
    std::uint64_t state = 0x9E3779B97F4A7C15ULL;
    const auto next = [&state] {
        state = state * 6364136223846793005ULL + 1442695040888963407ULL;
        return static_cast<double>(state >> 11) / static_cast<double>(1ULL << 53);
    };
    p.setPen(Qt::NoPen);
    for (int i = 0; i < 5200; ++i) {
        const double x = next() * kCardWidth;
        const double y = next() * kCardHeight;
        p.setBrush(QColor::fromRgbF(1, 1, 1, static_cast<float>(0.018 + next() * 0.035)));
        p.drawEllipse(QRectF(x, y, 0.7, 0.7));
    }
}

// Three box blurs that together approximate a Gaussian of `sigma` pixels (W. Jarosz), over one alpha plane.
std::vector<int> boxSizes(double sigma, int n) {
    const double ideal = std::sqrt(12 * sigma * sigma / n + 1);
    int lower = static_cast<int>(std::floor(ideal));
    if (lower % 2 == 0) --lower;
    const int upper = lower + 2;
    const double m = std::round((12 * sigma * sigma - n * lower * lower - 4 * n * lower - 3 * n) / (-4 * lower - 4));
    std::vector<int> sizes;
    for (int i = 0; i < n; ++i) sizes.push_back(i < m ? lower : upper);
    return sizes;
}

void boxPass(std::vector<float>& from, std::vector<float>& to, int width, int height, int radius, bool horizontal) {
    const int lines = horizontal ? height : width, length = horizontal ? width : height;
    const auto at = [&](int line, int i) { return horizontal ? line * width + i : i * width + line; };
    const float scale = 1.0f / static_cast<float>(radius * 2 + 1);
    for (int line = 0; line < lines; ++line) {
        float sum = 0;
        for (int i = -radius; i <= radius; ++i) {
            if (i >= 0 && i < length) sum += from[static_cast<std::size_t>(at(line, i))];
        }
        for (int i = 0; i < length; ++i) {
            to[static_cast<std::size_t>(at(line, i))] = sum * scale;
            const int out = i - radius, in = i + radius + 1;
            if (out >= 0) sum -= from[static_cast<std::size_t>(at(line, out))];
            if (in < length) sum += from[static_cast<std::size_t>(at(line, in))];
        }
    }
}

struct ScaledFigure {
    QImage scaled, shadow;
    int pad = 0;
};

}  // namespace

QImage shadowImage(const QImage& figure, double sigma, int pad, double alpha) {
    const int width = figure.width() + 2 * pad, height = figure.height() + 2 * pad;
    std::vector<float> plane(static_cast<std::size_t>(width) * static_cast<std::size_t>(height), 0), spare(plane.size(), 0);
    const QImage source = figure.convertToFormat(QImage::Format_ARGB32_Premultiplied);
    for (int y = 0; y < source.height(); ++y) {
        const auto* line = reinterpret_cast<const QRgb*>(source.constScanLine(y));
        for (int x = 0; x < source.width(); ++x) {
            plane[static_cast<std::size_t>((y + pad) * width + x + pad)] = static_cast<float>(qAlpha(line[x])) / 255.0f;
        }
    }
    for (const int size : boxSizes(sigma, 3)) {
        const int radius = (size - 1) / 2;
        boxPass(plane, spare, width, height, radius, true);
        boxPass(spare, plane, width, height, radius, false);
    }
    QImage out(width, height, QImage::Format_ARGB32_Premultiplied);
    for (int y = 0; y < height; ++y) {
        auto* line = reinterpret_cast<QRgb*>(out.scanLine(y));
        for (int x = 0; x < width; ++x) {
            const int a = std::clamp(static_cast<int>(std::lround(plane[static_cast<std::size_t>(y * width + x)] * alpha * 255)), 0, 255);
            line[x] = qRgba(0, 0, 0, a);
        }
    }
    return out;
}

void paintBackdrop(QPainter& p, const QColor& accent, const QColor& tint, bool hasCharacter) {
    p.save();
    p.setClipRect(QRectF(0, 0, kCardWidth, kCardHeight), Qt::IntersectClip);
    QLinearGradient ground(0, 0, 0, kCardHeight);
    ground.setColorAt(0, QColor::fromRgbF(0.055f, 0.06f, 0.09f));
    ground.setColorAt(1, QColor::fromRgbF(0.024f, 0.027f, 0.043f));
    p.fillRect(QRectF(0, 0, kCardWidth, kCardHeight), ground);
    glow(p, tint, 0.2, 520, QPointF(30, 10));
    glow(p, accent, hasCharacter ? 0.5 : 0.36, 640, kFigureCenter);
    glow(p, accent, 0.32, 300, QPointF(400, 600), 0.16);
    dial(p, accent, QPointF(kFigureCenter.x() + 10, 262), 150);
    grain(p);
    p.restore();
}

void paintPanel(QPainter& p) {
    const QRectF rect(kInset, kInset, kCardWidth - 2 * kInset, kCardHeight - 2 * kInset);
    QLinearGradient fill(rect.topLeft(), rect.bottomRight());
    fill.setColorAt(0, QColor::fromRgbF(1, 1, 1, 0.05f));
    fill.setColorAt(0.5, QColor::fromRgbF(1, 1, 1, 0.012f));
    fill.setColorAt(1, QColor::fromRgbF(1, 1, 1, 0.03f));
    p.save();
    p.setPen(Qt::NoPen);
    p.setBrush(fill);
    p.drawPath(continuousRect(rect, 28));
    QLinearGradient border(rect.topLeft(), rect.bottomRight());
    border.setColorAt(0, QColor::fromRgbF(1, 1, 1, 0.2f));
    border.setColorAt(0.5, QColor::fromRgbF(1, 1, 1, 0.04f));
    border.setColorAt(1, QColor::fromRgbF(1, 1, 1, 0.1f));
    p.setBrush(Qt::NoBrush);
    p.setPen(QPen(QBrush(border), 1));
    p.drawPath(continuousRect(rect.adjusted(0.5, 0.5, -0.5, -0.5), 27.5));
    p.restore();
}

void paintFigure(QPainter& p, const QImage& figure, double scale) {
    if (figure.isNull() || figure.height() <= 0) return;
    const double aspect = static_cast<double>(figure.width()) / static_cast<double>(std::max(figure.height(), 1));
    const double height = std::min(kFigureMaxHeight, kFigureMaxWidth / std::max(aspect, 0.01));
    const double width = height * aspect;
    const double centerX = std::min(kFigureCenter.x(), kFigureRightEdge - width / 2);
    const QRectF rect(centerX - width / 2, kFloor - height, width, height);
    // The scaled figure and its shadow, rendered once per image and size (the preview's and the export's).
    static QHash<QString, ScaledFigure> cache;
    const QSize pixels(std::max(1, static_cast<int>(std::lround(width * scale))), std::max(1, static_cast<int>(std::lround(height * scale))));
    const QString key = QStringLiteral("%1/%2x%3").arg(figure.cacheKey()).arg(pixels.width()).arg(pixels.height());
    auto it = cache.find(key);
    if (it == cache.end()) {
        if (cache.size() >= 6) cache.clear();
        ScaledFigure entry;
        entry.scaled = figure.scaled(pixels, Qt::IgnoreAspectRatio, Qt::SmoothTransformation);
        const double sigma = 9 * scale;
        entry.pad = static_cast<int>(std::ceil(sigma * 3));
        entry.shadow = shadowImage(entry.scaled, sigma, entry.pad, 0.45);
        it = cache.insert(key, entry);
    }
    p.save();
    p.setRenderHint(QPainter::SmoothPixmapTransform);
    const double pad = it->pad / scale;
    p.drawImage(rect.adjusted(-pad, -pad, pad, pad).translated(0, 10), it->shadow);
    p.drawImage(rect, it->scaled);
    p.restore();
}

void paintAppIcon(QPainter& p, const QRectF& rect) {
    // linux/app/packaging/agent-speed.svg, drawn on its 128-unit grid.
    p.save();
    p.translate(rect.topLeft());
    p.scale(rect.width() / 128, rect.height() / 128);
    QLinearGradient ground(0, 6, 0, 122);
    ground.setColorAt(0, QColor(0x1F, 0x27, 0x33));
    ground.setColorAt(1, QColor(0x0D, 0x11, 0x17));
    p.setPen(Qt::NoPen);
    p.setBrush(ground);
    p.drawRoundedRect(QRectF(6, 6, 116, 116), 28, 28);
    QLinearGradient arc(26, 0, 102, 0);
    arc.setColorAt(0, QColor(0x2D, 0xD4, 0xBF));
    arc.setColorAt(0.55, QColor(0xA7, 0x8B, 0xFA));
    arc.setColorAt(1, QColor(0xF4, 0xB1, 0x3E));
    QPen pen(QBrush(arc), 10);
    pen.setCapStyle(Qt::RoundCap);
    p.setPen(pen);
    p.setBrush(Qt::NoBrush);
    // The arc from (30, 86) to (98, 86), radius 38, over the top.
    const double rise = std::sqrt(38.0 * 38.0 - 34.0 * 34.0);
    const QPointF center(64, 86 - rise);
    const double start = std::atan2(-rise, -34.0) * 180 / M_PI;
    const double end = std::atan2(-rise, 34.0) * 180 / M_PI;
    QPainterPath path(QPointF(30, 86));
    path.arcTo(QRectF(center.x() - 38, center.y() - 38, 76, 76), start, -(360 + start - end));
    p.drawPath(path);
    p.setPen(Qt::NoPen);
    p.setBrush(Qt::white);
    p.drawEllipse(QPointF(98, 86), 5, 5);
    p.restore();
}

}  // namespace share
