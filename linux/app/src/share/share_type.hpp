#pragma once

#include <QBrush>
#include <QFont>
#include <QPointF>
#include <QString>
#include <QStringList>

class QPainter;
class QPaintDevice;

// The card's type (SHARE 6): the system sans (Inter when installed, the closest match to the macOS card's SF Pro) with
// the language's Noto Sans CJK behind it, tabular digits where numbers line up. Lines are laid out with SF Pro's
// vertical metrics on every platform, so every block sits where the macOS card puts it.
namespace share {

struct TextStyle {
    double size = 12;
    QFont::Weight weight = QFont::Normal;
    double tracking = 0;
    bool tabular = false;
    bool mono = false;
};

// A line's box as the macOS card sets it: SF Pro Text's metrics below 20 pt, SF Pro Display's from 20 pt, and the
// taller box of PingFang for a line that starts with CJK.
struct LineBox {
    double ascent = 0, height = 0;
};
LineBox lineBox(double size, const QString& text = QString());
// The first letter or digit is Han, kana or Hangul.
bool isCjkLed(const QString& text);

class Type {
public:
    // `device` sets the point-to-pixel ratio; sizes are in the painter's logical units (card points).
    Type(const QString& language, const QPaintDevice* device);

    QFont font(const TextStyle& style, double scale = 1) const;
    // The width as drawn, with the gap macOS sets where Latin letters or digits meet CJK (`1.87 億`).
    double width(const QString& text, const TextStyle& style, double scale = 1) const;
    // One line with its baseline at `baseline`, filled with `brush` (a color or a gradient).
    void draw(QPainter& p, const TextStyle& style, const QString& text, QPointF baseline, const QBrush& brush) const;
    QString elided(const QString& text, const TextStyle& style, double width, Qt::TextElideMode mode) const;
    const QString& language() const { return language_; }
    const QPaintDevice* device() const { return device_; }

private:
    QString language_;
    const QPaintDevice* device_;
    double dpi_ = 72;
    QStringList sans_, display_, mono_;
};


}  // namespace share
