#pragma once

#include <QColor>
#include <QImage>
#include <QRectF>

class QPainter;

// SHARE 6, the card's ground: deep ink, the character's color glowing behind her, a faint 270° LED sweep (the orb's
// dial) and fine grain, which also keeps the gradients from banding once a chat app recompresses the image; the glass
// panel; the figure on its floor; the app icon of the footer. All in card points.
namespace share {

void paintBackdrop(QPainter& p, const QColor& accent, const QColor& tint, bool hasCharacter);
void paintPanel(QPainter& p);
// `scale`: device pixels per card point, for the shadow's resolution.
void paintFigure(QPainter& p, const QImage& figure, double scale);
void paintAppIcon(QPainter& p, const QRectF& rect);
// A silhouette's alpha blurred (σ in pixels, about three box blurs), in black at `alpha`, with `pad` pixels around it.
QImage shadowImage(const QImage& silhouette, double sigma, int pad, double alpha);

}  // namespace share
