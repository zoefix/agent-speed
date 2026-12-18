#pragma once

#include <QColor>
#include <QPainterPath>
#include <QRectF>
#include <QSizeF>

// SHARE 6: the card's fixed geometry and inks (designed at 540 × 675 pt, exported at 2×).
namespace share {

inline constexpr double kCardWidth = 540;
inline constexpr double kCardHeight = 675;
inline constexpr double kExportScale = 2;
inline constexpr double kInset = 18;
inline constexpr double kMargin = 44;
inline constexpr double kColumnWidth = 236;
inline const QColor kDefaultAccent = QColor(0x8B, 0x93, 0xFF);
inline const QColor kOthersTint = QColor(0x8A, 0x8F, 0x9E);

// Text is always white at α ≥ 0.5 on the dark backdrop (≥ 4.5 : 1).
QColor inkPrimary();
QColor inkSecondary();
QColor inkTertiary();
QColor hairline();

// `color` mixed toward `other` in OKLab, as the macOS card mixes its accents.
QColor mixOKLab(const QColor& color, const QColor& other, double t);
QColor withAlpha(const QColor& color, double alpha);

// A rounded rectangle with continuous (squircle) corners, as SwiftUI draws `.continuous`.
QPainterPath continuousRect(const QRectF& rect, double radius);

}  // namespace share
