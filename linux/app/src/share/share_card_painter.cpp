#include "share/share_card_painter.hpp"

#include <QLinearGradient>
#include <QPainter>
#include <QPainterPath>
#include <QTextLayout>
#include <algorithm>
#include <array>
#include <numeric>

#include "share/share_backdrop.hpp"
#include "share/share_style.hpp"
#include "share/share_type.hpp"

namespace share {

namespace {

constexpr double kTop = 40;
constexpr double kColumnBottomPadding = 76;
constexpr double kHeroGap = 22;
constexpr double kRowGap = 8;
constexpr double kBarWidth = kColumnWidth - 78;
constexpr double kChampionIndent = 2.5 + 12;

const TextStyle kEyebrow{10.5, QFont::DemiBold, 1.4};
const TextStyle kPill{12, QFont::Bold};
const TextStyle kRange{12, QFont::Medium, 0, true};
const TextStyle kFigure{78, QFont::Bold, -2.6, true};
const TextStyle kUnit{28, QFont::DemiBold};
const TextStyle kExact{11.5, QFont::Medium, 0, true};
const TextStyle kCost{14.5, QFont::DemiBold, 0, true};
const TextStyle kChampionName{14.5, QFont::DemiBold};
const TextStyle kTitle{24, QFont::ExtraBold, 0.2};
const TextStyle kMotto{12.5, QFont::Normal};
const TextStyle kRowName{12.5, QFont::Medium};
const TextStyle kRowValue{12.5, QFont::DemiBold, 0, true};
const TextStyle kRowDetail{10, QFont::Medium, 0, true};
const TextStyle kStatValue{15.5, QFont::DemiBold, 0, true};
const TextStyle kStatLabel{10, QFont::Medium};
const TextStyle kEmpty{26, QFont::DemiBold};
const TextStyle kCaption{8.5, QFont::Medium};
const TextStyle kFooter{10.5, QFont::Medium};
const TextStyle kAddress{10.5, QFont::Medium, 0, false, true};

TextStyle scaled(TextStyle style, double scale) {
    style.size *= scale;
    style.tracking *= scale;
    return style;
}

double line(const TextStyle& style, const QString& text = QString()) { return lineBox(style.size, text).height; }
double baseline(double top, const TextStyle& style, const QString& text = QString()) { return top + lineBox(style.size, text).ascent; }
double lines(const TextStyle& style, const QStringList& texts, double spacing = 0) {
    double h = 0;
    for (const auto& t : texts) h += line(style, t);
    return h + spacing * static_cast<double>(std::max<qsizetype>(texts.size() - 1, 0));
}

// The scale a one-line text takes to fit `width` (SwiftUI's minimumScaleFactor), at least `minimum`.
double fitScale(const Type& type, const QString& text, const TextStyle& style, double width, double minimum) {
    const double natural = type.width(text, style);
    return natural <= width || natural <= 0 ? 1 : std::max(minimum, width / natural);
}

// A one-line text that fits `width`: shrunk down to `minimum`, then cut short.
struct Fitted {
    QString text;
    TextStyle style;
    double width = 0;
};
Fitted fit(const Type& type, const QString& text, const TextStyle& style, double width, double minimum = 1,
           Qt::TextElideMode mode = Qt::ElideRight) {
    const auto s = scaled(style, fitScale(type, text, style, width, minimum));
    const QString shown = type.width(text, s) > width ? type.elided(text, s, width, mode) : text;
    return {shown, s, type.width(shown, s)};
}

// A text wrapped onto at most `maxLines` lines of `width`: shrunk down to `minimum` first, then the last line cut short.
struct Wrapped {
    QStringList lines;
    TextStyle style;
    double width = 0;
};
Wrapped wrap(const Type& type, const QString& text, const TextStyle& style, double width, int maxLines, double minimum) {
    const auto layOut = [&](const TextStyle& s, QStringList& lines, double& widest) {
        QTextLayout layout(text, type.font(s), type.device());
        QTextOption option;
        option.setWrapMode(QTextOption::WrapAtWordBoundaryOrAnywhere);
        layout.setTextOption(option);
        layout.beginLayout();
        lines.clear();
        widest = 0;
        for (QTextLine l = layout.createLine(); l.isValid(); l = layout.createLine()) {
            l.setLineWidth(width);
            lines << text.mid(l.textStart(), l.textLength());
            widest = std::max(widest, l.naturalTextWidth());
        }
        layout.endLayout();
    };
    Wrapped out;
    for (double s = 1; s >= minimum - 1e-9; s -= 0.01) {
        out.style = scaled(style, s);
        layOut(out.style, out.lines, out.width);
        if (out.lines.size() <= maxLines) break;
    }
    if (out.lines.size() > maxLines) {
        QString rest = out.lines.mid(maxLines - 1).join(QString());
        out.lines = out.lines.mid(0, maxLines - 1);
        out.lines << type.elided(rest, out.style, width, Qt::ElideRight);
        out.width = 0;
        for (const auto& l : out.lines) out.width = std::max(out.width, type.width(l.trimmed(), out.style));
    }
    for (auto& l : out.lines) l = l.trimmed();
    return out;
}

void capsule(QPainter& p, const QRectF& rect, const QBrush& brush) {
    p.setPen(Qt::NoPen);
    p.setBrush(brush);
    const double r = std::min(rect.width(), rect.height()) / 2;
    p.drawRoundedRect(rect, r, r);
}

void dot(QPainter& p, QPointF center, double diameter, const QColor& color) {
    p.setPen(Qt::NoPen);
    p.setBrush(color);
    p.drawEllipse(center, diameter / 2, diameter / 2);
}

// The champion's dot glows in its own color (a 4 pt shadow at 80 %).
void glowingDot(QPainter& p, QPointF center, const QColor& color) {
    QRadialGradient halo(center, 8.5);
    halo.setColorAt(0, withAlpha(color, 0.75));
    halo.setColorAt(0.3, withAlpha(color, 0.55));
    halo.setColorAt(0.5, withAlpha(color, 0.2));
    halo.setColorAt(0.75, withAlpha(color, 0.05));
    halo.setColorAt(1, withAlpha(color, 0));
    p.setPen(Qt::NoPen);
    p.setBrush(halo);
    p.drawEllipse(center, 8.5, 8.5);
    dot(p, center, 7, color);
}

// Every block of the column, measured once, then placed.
struct Column {
    const Type& type;
    const CardContent& c;
    QColor accent;

    QVector<CardContent::Row> rows{};
    // Hero
    double figureScale = 1;
    Fitted exact{}, cost{};
    // Champion
    Fitted championName{};
    Wrapped title{}, motto{};

    double headerHeight() const { return std::max(line(kPill, c.kind) + 8, line(kRange, c.range)); }
    double figureLine(double scale) const { return line(kFigure) * scale; }
    double heroHeight(double scale) const {
        double h = line(kEyebrow, c.heroEyebrow) + 2 + figureLine(scale) + line(exact.style, exact.text);
        if (!c.cost.isEmpty()) h += 10 + line(cost.style, cost.text);
        return h;
    }
    double championHeight() const {
        if (!c.champion) return 0;
        double h = line(kEyebrow, c.champion->eyebrow) + 7 + line(kChampionName, championName.text);
        if (c.champion->title) h += 8 + lines(title.style, title.lines) + 6 + lines(kMotto, motto.lines, 2);
        return h;
    }
    double rowHeight(const CardContent::Row& row) const {
        return kRowGap + std::max(line(kRowName, row.name), line(kRowValue, row.value)) + 5 + 12;
    }
    double rowsHeight() const {
        double h = line(kEyebrow, c.rowsTitle);
        for (const auto& row : rows) h += rowHeight(row);
        return h;
    }
    double statsHeight() const {
        double h = 0;
        for (const auto& stat : c.stats) h = std::max(h, line(kStatValue, stat.value) + 3 + line(kStatLabel, stat.label));
        return h;
    }

    void measure() {
        exact = fit(type, c.exact, kExact, kColumnWidth, 0.8);
        cost = fit(type, c.cost, kCost, kColumnWidth, 0.8);
        if (c.champion) {
            const double width = kColumnWidth - kChampionIndent;
            championName = fit(type, c.champion->name, kChampionName, width - 7 - 7);
            if (c.champion->title) {
                title = wrap(type, QString::fromStdString(c.champion->title->title), kTitle, width, 2, 0.7);
                motto = wrap(type, QString::fromStdString(c.champion->title->motto), kMotto, width, 2, 1);
            }
        }
        // The figure fits the column's width first.
        const double gap = c.heroUnit.isEmpty() ? 0 : 5;
        const double text = type.width(c.heroNumber, kFigure) + (c.heroUnit.isEmpty() ? 0 : type.width(c.heroUnit, kUnit));
        figureScale = text + gap > kColumnWidth ? std::max(0.55, (kColumnWidth - gap) / text) : 1;
    }

    // The kind pill and the range: one line at their natural width, even past the column.
    void paintHeader(QPainter& p) const {
        const double height = headerHeight();
        const double pillHeight = line(kPill, c.kind) + 8;
        const QRectF pill(kMargin, kTop + (height - pillHeight) / 2, type.width(c.kind, kPill) + 20, pillHeight);
        capsule(p, pill, withAlpha(accent, 0.17));
        p.setBrush(Qt::NoBrush);
        p.setPen(QPen(withAlpha(accent, 0.4), 0.75));
        const double r = pill.height() / 2 - 0.375;
        p.drawRoundedRect(pill.adjusted(0.375, 0.375, -0.375, -0.375), r, r);
        type.draw(p, kPill, c.kind, QPointF(kMargin + 10, baseline(pill.top() + 4, kPill, c.kind)), mixOKLab(accent, Qt::white, 0.55));
        const double rangeTop = kTop + (height - line(kRange, c.range)) / 2;
        type.draw(p, kRange, c.range, QPointF(pill.right() + 10, baseline(rangeTop, kRange, c.range)), inkSecondary());
    }

    double paintHero(QPainter& p, double top) const {
        type.draw(p, kEyebrow, c.heroEyebrow, QPointF(kMargin, baseline(top, kEyebrow, c.heroEyebrow)), inkTertiary());
        top += line(kEyebrow, c.heroEyebrow) + 2;
        const auto figure = scaled(kFigure, figureScale);
        const auto unit = scaled(kUnit, figureScale);
        const double base = baseline(top, figure);
        QLinearGradient sheen(0, top, 0, top + figureLine(figureScale));
        sheen.setColorAt(0, Qt::white);
        sheen.setColorAt(1, QColor::fromRgbF(0.8f, 0.8f, 0.8f));
        type.draw(p, figure, c.heroNumber, QPointF(kMargin, base), sheen);
        if (!c.heroUnit.isEmpty()) {
            type.draw(p, unit, c.heroUnit, QPointF(kMargin + type.width(c.heroNumber, figure) + 5, base), inkSecondary());
        }
        top += figureLine(figureScale);
        type.draw(p, exact.style, exact.text, QPointF(kMargin, baseline(top, exact.style, exact.text)), inkTertiary());
        top += line(exact.style, exact.text);
        if (!c.cost.isEmpty()) {
            top += 10;
            type.draw(p, cost.style, cost.text, QPointF(kMargin, baseline(top, cost.style, cost.text)), mixOKLab(accent, Qt::white, 0.6));
            top += line(cost.style, cost.text);
        }
        return top;
    }

    void paintChampion(QPainter& p, double top) const {
        if (!c.champion) return;
        const auto& champion = *c.champion;
        const double height = championHeight();
        QLinearGradient bar(0, top, 0, top + height);
        bar.setColorAt(0, accent);
        bar.setColorAt(1, withAlpha(accent, 0.05));
        capsule(p, QRectF(kMargin, top, 2.5, height), bar);
        const double x = kMargin + kChampionIndent;
        type.draw(p, kEyebrow, champion.eyebrow, QPointF(x, baseline(top, kEyebrow, champion.eyebrow)), inkTertiary());
        top += line(kEyebrow, champion.eyebrow) + 7;
        const double nameLine = line(kChampionName, championName.text);
        glowingDot(p, QPointF(x + 3.5, top + nameLine / 2), champion.tint);
        type.draw(p, championName.style, championName.text,
                 QPointF(x + 14, baseline(top, kChampionName, championName.text)), inkPrimary());
        top += nameLine;
        if (!champion.title) return;
        top += 8;
        QLinearGradient shine(x, 0, x + std::max(title.width, 1.0), 0);
        shine.setColorAt(0, mixOKLab(accent, Qt::white, 0.35));
        shine.setColorAt(1, Qt::white);
        for (const auto& l : title.lines) {
            type.draw(p, title.style, l, QPointF(x, baseline(top, title.style, l)), shine);
            top += line(title.style, l);
        }
        top += 6;
        for (const auto& l : motto.lines) {
            type.draw(p, kMotto, l, QPointF(x, baseline(top, kMotto, l)), inkSecondary());
            top += line(kMotto, l) + 2;
        }
    }

    void paintRows(QPainter& p, double top) const {
        type.draw(p, kEyebrow, c.rowsTitle, QPointF(kMargin, baseline(top, kEyebrow, c.rowsTitle)), inkTertiary());
        top += line(kEyebrow, c.rowsTitle);
        const bool details = std::any_of(rows.begin(), rows.end(), [](const auto& r) { return !r.detail.isEmpty(); });
        const double barWidth = details ? kBarWidth : kColumnWidth;
        const double right = kMargin + kColumnWidth;
        for (const auto& row : rows) {
            top += kRowGap;
            const double height = std::max(line(kRowName, row.name), line(kRowValue, row.value));
            const double valueWidth = type.width(row.value, kRowValue);
            dot(p, QPointF(kMargin + 3, top + height / 2), 6, row.tint);
            const double nameWidth = std::max(0.0, kColumnWidth - 6 - 7 - 7 - 8 - 7 - valueWidth);
            const double nameTop = top + (height - line(kRowName, row.name)) / 2;
            const double valueTop = top + (height - line(kRowValue, row.value)) / 2;
            type.draw(p, kRowName, type.elided(row.name, kRowName, nameWidth, Qt::ElideMiddle),
                     QPointF(kMargin + 13, baseline(nameTop, kRowName, row.name)), inkPrimary());
            type.draw(p, kRowValue, row.value, QPointF(right - valueWidth, baseline(valueTop, kRowValue, row.value)), inkPrimary());
            top += height + 5;
            const double barTop = top + 4.5;
            capsule(p, QRectF(kMargin, barTop, barWidth, 3), QColor::fromRgbF(1, 1, 1, 0.07f));
            const double filled = std::max(3.0, barWidth * row.fraction);
            QLinearGradient fill(kMargin, 0, kMargin + filled, 0);
            fill.setColorAt(0, row.tint);
            fill.setColorAt(1, withAlpha(row.tint, row.tint.alphaF() * 0.55));
            capsule(p, QRectF(kMargin, barTop, filled, 3), fill);
            if (!row.detail.isEmpty()) {
                const auto detail = fit(type, row.detail, kRowDetail, kColumnWidth - barWidth, 0.8);
                const double detailTop = top + (12 - line(detail.style, detail.text)) / 2;
                type.draw(p, detail.style, detail.text,
                         QPointF(right - detail.width, baseline(detailTop, detail.style, detail.text)), inkTertiary());
            }
            top += 12;
        }
    }

    void paintStats(QPainter& p, double top) const {
        double x = kMargin;
        for (int i = 0; i < c.stats.size(); ++i) {
            const auto& stat = c.stats[i];
            if (i > 0) {
                p.fillRect(QRectF(x + 12, top, 1, 30), hairline());
                x += 25;
            }
            type.draw(p, kStatValue, stat.value, QPointF(x, baseline(top, kStatValue, stat.value)), inkPrimary());
            const double labelTop = top + line(kStatValue, stat.value) + 3;
            type.draw(p, kStatLabel, stat.label, QPointF(x, baseline(labelTop, kStatLabel, stat.label)), inkTertiary());
            x += std::max(type.width(stat.value, kStatValue), type.width(stat.label, kStatLabel));
        }
    }
};

// Shares `slack` between spacers as SwiftUI does: equal parts, never below each one's minimum.
std::array<double, 3> spacers(double slack, const std::array<double, 3>& minimums) {
    const double total = std::accumulate(minimums.begin(), minimums.end(), 0.0);
    if (slack <= total) {
        // Overfull even with the figure at its smallest: the gaps give way evenly.
        const double k = total > 0 ? std::max(0.0, slack) / total : 0;
        return {minimums[0] * k, minimums[1] * k, minimums[2] * k};
    }
    double level = slack / 3;
    for (int pass = 0; pass < 3; ++pass) {
        double fixed = 0;
        int open = 0;
        for (const double m : minimums) {
            if (m > level) fixed += m;
            else ++open;
        }
        if (open == 0) break;
        level = (slack - fixed) / open;
    }
    return {std::max(minimums[0], level), std::max(minimums[1], level), std::max(minimums[2], level)};
}

// The provenance line, in the quiet voice of a photo credit; the character's name above it.
void paintFooter(QPainter& p, const Type& type, const CardContent& c, const QString& caption) {
    const double right = kCardWidth - kMargin, width = kCardWidth - 2 * kMargin;
    const double rowTop = kCardHeight - 34 - 17;
    const double rule = rowTop - 13 - 1;
    if (!caption.isEmpty()) {
        const auto fitted = fit(type, caption, kCaption, width, 0.7);
        const double top = rule - 9 - line(fitted.style, fitted.text);
        type.draw(p, fitted.style, fitted.text, QPointF(right - fitted.width, baseline(top, fitted.style, fitted.text)),
                 withAlpha(inkTertiary(), 0.5 * 0.85));
    }
    p.fillRect(QRectF(kMargin, rule, width, 1), hairline());
    paintAppIcon(p, QRectF(kMargin, rowTop, 17, 17));
    const double addressWidth = type.width(c.address, kAddress);
    const double room = width - 17 - 8 - 8 - 12 - 8 - addressWidth;
    const QString footer = type.elided(c.footer, kFooter, std::max(0.0, room), Qt::ElideRight);
    type.draw(p, kFooter, footer, QPointF(kMargin + 25, baseline(rowTop + (17 - line(kFooter, footer)) / 2, kFooter, footer)),
             inkSecondary());
    type.draw(p, kAddress, c.address, QPointF(right - addressWidth, baseline(rowTop + (17 - line(kAddress)) / 2, kAddress)),
             inkSecondary());
}

}  // namespace

void paintCard(QPainter& p, const CardContent& content, const CharacterArt* art, double scale) {
    p.save();
    p.setRenderHints(QPainter::Antialiasing | QPainter::TextAntialiasing | QPainter::SmoothPixmapTransform);
    const QColor accent = art ? art->accent : content.tint;
    const QColor tint = content.champion ? content.champion->tint : accent;
    paintBackdrop(p, accent, tint, art != nullptr);
    paintPanel(p);
    if (art) paintFigure(p, art->image, scale);

    const Type type(content.language, p.device());
    Column column{type, content, accent};
    column.measure();
    column.paintHeader(p);
    const double heroTop = kTop + column.headerHeight() + kHeroGap;
    if (content.isEmpty) {
        const auto empty = wrap(type, content.emptyText, kEmpty, kColumnWidth, 3, 1);
        double top = kTop + column.headerHeight() + 150;
        for (const auto& l : empty.lines) {
            type.draw(p, kEmpty, l, QPointF(kMargin, baseline(top, kEmpty, l)), inkPrimary());
            top += line(kEmpty, l);
        }
    } else {
        const double available = kCardHeight - kTop;
        const std::array<double, 3> minimums{18, 14, 14};
        const auto fixedWith = [&](double figureScale) {
            return column.headerHeight() + kHeroGap + column.heroHeight(figureScale) + column.championHeight() + column.rowsHeight() +
                   column.statsHeight() + kColumnBottomPadding;
        };
        const double minimum = std::accumulate(minimums.begin(), minimums.end(), 0.0);
        // A two-line title and motto leave room for fewer rows (four, three, then two); no text is squeezed smaller.
        for (const auto& set : content.rowSets) {
            column.rows = set;
            if (fixedWith(column.figureScale) + minimum <= available) break;
        }
        // Only a card too full even with two rows shrinks its big figure (down to 55 %) before the gaps give way.
        const double overflow = fixedWith(column.figureScale) + minimum - available;
        if (overflow > 0) {
            const double fitted = (column.figureLine(column.figureScale) - overflow) / line(kFigure);
            column.figureScale = std::max(0.55, std::min(column.figureScale, fitted));
        }
        const auto gaps = spacers(available - fixedWith(column.figureScale), minimums);
        double top = column.paintHero(p, heroTop);
        top += gaps[0];
        column.paintChampion(p, top);
        top += column.championHeight() + gaps[1];
        column.paintRows(p, top);
        top += column.rowsHeight() + gaps[2];
        column.paintStats(p, top);
    }

    // SHARE 4: the caption names the character alone, no artist, author or license.
    paintFooter(p, type, content, art ? art->name : QString());
    p.restore();
}

QImage renderCard(const CardContent& content, const CharacterArt* art, double scale) {
    QImage image(static_cast<int>(kCardWidth * scale), static_cast<int>(kCardHeight * scale), QImage::Format_ARGB32_Premultiplied);
    image.fill(QColor(0x0E, 0x0F, 0x17));
    {
        QPainter p(&image);
        p.scale(scale, scale);
        paintCard(p, content, art, scale);
    }
    return image.convertToFormat(QImage::Format_RGB32);
}

}  // namespace share
