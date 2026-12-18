#include "share/share_type.hpp"

#include <QFontDatabase>
#include <QFontMetricsF>
#include <QPaintDevice>
#include <QPainter>
#include <QPen>

namespace share {

namespace {

QStringList cjkFamilies(const QString& language) {
    const QString first = language == QLatin1String("zh-Hant") ? QStringLiteral("TC")
                          : language == QLatin1String("ja")    ? QStringLiteral("JP")
                                                               : QStringLiteral("SC");
    QStringList out;
    for (const auto& region : {first, QStringLiteral("TC"), QStringLiteral("SC"), QStringLiteral("JP")}) {
        for (const auto& family : {QStringLiteral("Noto Sans CJK %1"), QStringLiteral("Source Han Sans %1"), QStringLiteral("Noto Sans %1")}) {
            const auto name = family.arg(region);
            if (!out.contains(name)) out << name;
        }
    }
    return out;
}

QStringList installed(const QStringList& wanted) {
    QStringList out;
    for (const auto& family : wanted) {
        if (QFontDatabase::hasFamily(family)) out << family;
    }
    return out;
}

// The gap macOS sets between Latin letters or digits and CJK, in em.
constexpr double kCjkGap = 0.125;

bool isCjk(char32_t c) {
    return (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xAC00 && c <= 0xD7AF) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFF00 && c <= 0xFFEF) ||
           (c >= 0x20000 && c <= 0x3FFFF);
}

}  // namespace

bool isCjkLed(const QString& text) {
    for (const char32_t c : text.toUcs4()) {
        if (isCjk(c)) return true;
        if (QChar::isLetterOrNumber(c)) return false;
    }
    return false;
}

LineBox lineBox(double size, const QString& text) {
    // SF Pro Text: ascender 1950, descender 494 of 2048; SF Pro Display: 1977 and 420.
    const bool display = size >= 20;
    const double ascent = size * (display ? 1977.0 : 1950.0) / 2048.0;
    const double height = size * (display ? 2397.0 : 2444.0) / 2048.0;
    if (!isCjkLed(text)) return {ascent, height};
    const double tall = size * 1.25;
    return {ascent + (tall - height) / 2, tall};
}

Type::Type(const QString& language, const QPaintDevice* device) : language_(language), device_(device) {
    if (device_ && device_->logicalDpiY() > 0) dpi_ = device_->logicalDpiY();
    const QString system = QFontDatabase::systemFont(QFontDatabase::GeneralFont).family();
    const QString fixed = QFontDatabase::systemFont(QFontDatabase::FixedFont).family();
    const auto cjk = installed(cjkFamilies(language));
    sans_ = installed({QStringLiteral("Inter"), QStringLiteral("SF Pro Text")}) << system << cjk;
    display_ = installed({QStringLiteral("Inter Display"), QStringLiteral("Inter"), QStringLiteral("SF Pro Display")}) << system << cjk;
    mono_ = installed({QStringLiteral("SF Mono"), QStringLiteral("JetBrains Mono"), QStringLiteral("DejaVu Sans Mono")}) << fixed << cjk;
}

QFont Type::font(const TextStyle& style, double scale) const {
    QFont font;
    font.setFamilies(style.mono ? mono_ : style.size >= 20 ? display_ : sans_);
    font.setStyleHint(style.mono ? QFont::Monospace : QFont::SansSerif);
    font.setPointSizeF(style.size * scale * 72.0 / dpi_);
    font.setWeight(style.weight);
    font.setHintingPreference(QFont::PreferNoHinting);
    font.setStyleStrategy(QFont::PreferAntialias);
    if (style.tracking != 0) font.setLetterSpacing(QFont::AbsoluteSpacing, style.tracking * scale);
#if QT_VERSION >= QT_VERSION_CHECK(6, 7, 0)
    if (style.tabular) font.setFeature(QFont::Tag("tnum"), 1);
#endif
    return font;
}

// Pieces of a line split where a Latin letter or digit meets CJK (no space between), each with the gap before it.
static QList<std::pair<QString, double>> pieces(const QString& text, double size) {
    QList<std::pair<QString, double>> out;
    QString piece;
    double gap = 0;
    int last = 0;  // the last letter's kind: 1 Latin or digit, 2 CJK; 0 at the start and after a space
    for (const char32_t c : text.toUcs4()) {
        const int kind = isCjk(c) ? 2 : QChar::isLetterOrNumber(c) ? 1 : 0;
        if (kind != 0 && last != 0 && kind != last) {
            out.push_back({piece, gap});
            piece.clear();
            gap = size * kCjkGap;
        }
        piece += QString::fromUcs4(&c, 1);
        if (QChar::isSpace(c)) last = 0;
        else if (kind != 0) last = kind;
    }
    out.push_back({piece, gap});
    return out;
}

double Type::width(const QString& text, const TextStyle& style, double scale) const {
    const QFontMetricsF metrics(font(style, scale), device_);
    double width = 0;
    for (const auto& [piece, gap] : pieces(text, style.size * scale)) width += gap + metrics.horizontalAdvance(piece);
    return width;
}

void Type::draw(QPainter& p, const TextStyle& style, const QString& text, QPointF baseline, const QBrush& brush) const {
    if (text.isEmpty()) return;
    const QFont f = font(style);
    const QFontMetricsF metrics(f, device_);
    p.setFont(f);
    p.setPen(QPen(brush, 0));
    for (const auto& [piece, gap] : pieces(text, style.size)) {
        baseline.rx() += gap;
        p.drawText(baseline, piece);
        baseline.rx() += metrics.horizontalAdvance(piece);
    }
}

QString Type::elided(const QString& text, const TextStyle& style, double width, Qt::TextElideMode mode) const {
    return QFontMetricsF(font(style), device_).elidedText(text, mode, width);
}


}  // namespace share
