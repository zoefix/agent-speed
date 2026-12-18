#include "share/share_style.hpp"

#include <algorithm>
#include <array>
#include <cmath>

namespace share {

namespace {

double toLinear(double c) { return c <= 0.04045 ? c / 12.92 : std::pow((c + 0.055) / 1.055, 2.4); }
double toGamma(double c) { return c <= 0.0031308 ? 12.92 * c : 1.055 * std::pow(c, 1 / 2.4) - 0.055; }

std::array<double, 3> toLab(const QColor& c) {
    const double r = toLinear(c.redF()), g = toLinear(c.greenF()), b = toLinear(c.blueF());
    const double l = std::cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
    const double m = std::cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
    const double s = std::cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
    return {0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s, 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s};
}

QColor fromLab(const std::array<double, 3>& lab, double alpha) {
    const double l = std::pow(lab[0] + 0.3963377774 * lab[1] + 0.2158037573 * lab[2], 3);
    const double m = std::pow(lab[0] - 0.1055613458 * lab[1] - 0.0638541728 * lab[2], 3);
    const double s = std::pow(lab[0] - 0.0894841775 * lab[1] - 1.2914855480 * lab[2], 3);
    const auto channel = [](double v) { return std::clamp(toGamma(v), 0.0, 1.0); };
    return QColor::fromRgbF(static_cast<float>(channel(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s)),
                            static_cast<float>(channel(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s)),
                            static_cast<float>(channel(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s)),
                            static_cast<float>(std::clamp(alpha, 0.0, 1.0)));
}

}  // namespace

QColor inkPrimary() { return QColor::fromRgbF(0.965f, 0.965f, 0.965f); }
QColor inkSecondary() { return QColor::fromRgbF(0.965f, 0.965f, 0.965f, 0.66f); }
QColor inkTertiary() { return QColor::fromRgbF(0.965f, 0.965f, 0.965f, 0.5f); }
QColor hairline() { return QColor::fromRgbF(1, 1, 1, 0.09f); }

QColor mixOKLab(const QColor& color, const QColor& other, double t) {
    t = std::clamp(t, 0.0, 1.0);
    const auto a = toLab(color), b = toLab(other);
    return fromLab({a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t},
                   color.alphaF() + (other.alphaF() - color.alphaF()) * t);
}

QColor withAlpha(const QColor& color, double alpha) {
    QColor out = color;
    out.setAlphaF(static_cast<float>(std::clamp(alpha, 0.0, 1.0)));
    return out;
}

QPainterPath continuousRect(const QRectF& rect, double radius) {
    // The corner of iOS 7 and later (PaintCode's measurement of UIBezierPath's continuous corners).
    const double r = std::min(radius, std::min(rect.width(), rect.height()) / 2 / 1.52866483);
    const double l = rect.left(), t = rect.top(), ri = rect.right(), b = rect.bottom();
    const auto tl = [&](double x, double y) { return QPointF(l + x * r, t + y * r); };
    const auto tr = [&](double x, double y) { return QPointF(ri - x * r, t + y * r); };
    const auto br = [&](double x, double y) { return QPointF(ri - x * r, b - y * r); };
    const auto bl = [&](double x, double y) { return QPointF(l + x * r, b - y * r); };
    QPainterPath p;
    p.moveTo(tl(1.52866483, 0));
    p.lineTo(tr(1.52866471, 0));
    p.cubicTo(tr(1.08849323, 0), tr(0.86840689, 0), tr(0.66993427, 0.06549600));
    p.lineTo(tr(0.63149399, 0.07491100));
    p.cubicTo(tr(0.37282392, 0.16905899), tr(0.16906013, 0.37282401), tr(0.07491176, 0.63149399));
    p.cubicTo(tr(0, 0.86840701), tr(0, 1.08849299), tr(0, 1.52866483));
    p.lineTo(br(0, 1.52866471));
    p.cubicTo(br(0, 1.08849323), br(0, 0.86840689), br(0.06549569, 0.66993493));
    p.lineTo(br(0.07491111, 0.63149399));
    p.cubicTo(br(0.16905883, 0.37282392), br(0.37282392, 0.16905883), br(0.63149399, 0.07491111));
    p.cubicTo(br(0.86840689, 0), br(1.08849323, 0), br(1.52866471, 0));
    p.lineTo(bl(1.52866483, 0));
    p.cubicTo(bl(1.08849299, 0), bl(0.86840701, 0), bl(0.66993397, 0.06549569));
    p.lineTo(bl(0.63149399, 0.07491111));
    p.cubicTo(bl(0.37282401, 0.16905883), bl(0.16906001, 0.37282392), bl(0.07491100, 0.63149399));
    p.cubicTo(bl(0, 0.86840689), bl(0, 1.08849323), bl(0, 1.52866471));
    p.lineTo(tl(0, 1.52866483));
    p.cubicTo(tl(0, 1.08849299), tl(0, 0.86840701), tl(0.06549600, 0.66993397));
    p.lineTo(tl(0.07491100, 0.63149399));
    p.cubicTo(tl(0.16906001, 0.37282401), tl(0.37282401, 0.16906001), tl(0.63149399, 0.07491100));
    p.cubicTo(tl(0.86840701, 0), tl(1.08849299, 0), tl(1.52866483, 0));
    p.closeSubpath();
    return p;
}

}  // namespace share
