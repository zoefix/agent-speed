#pragma once

#include <QImage>
#include <QPointer>
#include <QQuickPaintedItem>

class ShareController;

// The share window's preview (SHARE 7): the card exactly as it will be exported, painted at the item's scale with
// rounded corners and a soft shadow inside a `shadowMargin` border.
class ShareCardItem : public QQuickPaintedItem {
    Q_OBJECT
    Q_PROPERTY(QObject* controller READ controller WRITE setController NOTIFY controllerChanged)
    Q_PROPERTY(double shadowMargin READ shadowMargin WRITE setShadowMargin NOTIFY shadowMarginChanged)

public:
    explicit ShareCardItem(QQuickItem* parent = nullptr);

    QObject* controller() const;
    void setController(QObject* controller);
    double shadowMargin() const { return shadowMargin_; }
    void setShadowMargin(double margin);
    void paint(QPainter* painter) override;

signals:
    void controllerChanged();
    void shadowMarginChanged();

private:
    QPointer<ShareController> controller_;
    double shadowMargin_ = 40;
    QImage shadow_;
    QSize shadowSize_;
};
