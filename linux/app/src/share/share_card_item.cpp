#include "share/share_card_item.hpp"

#include <QPainter>
#include <QQuickWindow>
#include <algorithm>
#include <cmath>

#include "share/share_backdrop.hpp"
#include "share/share_card_painter.hpp"
#include "share/share_controller.hpp"
#include "share/share_style.hpp"

namespace {

// The preview's corner and shadow (black α 0.35, radius 24, 12 pt down), in view points.
constexpr double kCorner = 14;
constexpr double kShadowSigma = 12;
constexpr double kShadowDrop = 12;

}  // namespace

ShareCardItem::ShareCardItem(QQuickItem* parent) : QQuickPaintedItem(parent) {
    setAntialiasing(true);
    setOpaquePainting(false);
}

QObject* ShareCardItem::controller() const { return controller_; }

void ShareCardItem::setController(QObject* controller) {
    auto* next = qobject_cast<ShareController*>(controller);
    if (next == controller_) return;
    if (controller_) disconnect(controller_, nullptr, this, nullptr);
    controller_ = next;
    if (controller_) connect(controller_, &ShareController::cardChanged, this, [this] { update(); });
    emit controllerChanged();
    update();
}

void ShareCardItem::setShadowMargin(double margin) {
    if (qFuzzyCompare(margin, shadowMargin_)) return;
    shadowMargin_ = margin;
    emit shadowMarginChanged();
    update();
}

void ShareCardItem::paint(QPainter* painter) {
    if (!controller_) return;
    const QRectF card = QRectF(0, 0, width(), height()).adjusted(shadowMargin_, shadowMargin_, -shadowMargin_, -shadowMargin_);
    if (card.width() <= 1 || card.height() <= 1) return;
    const double scale = std::min(card.width() / share::kCardWidth, card.height() / share::kCardHeight);
    const QSizeF size(share::kCardWidth * scale, share::kCardHeight * scale);
    const QRectF placed(card.center().x() - size.width() / 2, card.center().y() - size.height() / 2, size.width(), size.height());
    const double ratio = window() ? window()->effectiveDevicePixelRatio() : 1;
    painter->setRenderHints(QPainter::Antialiasing | QPainter::SmoothPixmapTransform);

    // The shadow: the rounded card's silhouette, blurred once per size.
    const QSize pixels = (placed.size() * ratio).toSize();
    if (shadow_.isNull() || shadowSize_ != pixels) {
        QImage silhouette(pixels, QImage::Format_ARGB32_Premultiplied);
        silhouette.fill(Qt::transparent);
        QPainter mask(&silhouette);
        mask.setRenderHint(QPainter::Antialiasing);
        mask.fillPath(share::continuousRect(QRectF(QPointF(0, 0), QSizeF(pixels)), kCorner * ratio), Qt::black);
        mask.end();
        shadow_ = share::shadowImage(silhouette, kShadowSigma * ratio, static_cast<int>(std::ceil(kShadowSigma * ratio * 3)), 0.35);
        shadowSize_ = pixels;
    }
    const double pad = std::ceil(kShadowSigma * ratio * 3) / ratio;
    painter->drawImage(placed.adjusted(-pad, -pad, pad, pad).translated(0, kShadowDrop), shadow_);

    painter->save();
    painter->setClipPath(share::continuousRect(placed, kCorner));
    painter->translate(placed.topLeft());
    painter->scale(scale, scale);
    share::paintCard(*painter, controller_->content(), controller_->art(), scale * ratio);
    painter->restore();
}
