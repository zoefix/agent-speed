#pragma once

#include <QElapsedTimer>
#include <QObject>
#include <QPoint>
#include <QPointF>
#include <QString>
#include <QVariantMap>
#include <optional>

#include "orb/gauge.hpp"
#include "tuck/edge_tuck.hpp"

class QQuickView;
class Strings;

// A board's side of tucking into the edge (DESIGN 2, 2c): where its square rests, what keeps it out, the pointer, its
// picture on the way into the handle and out, and the handle's live bar and name. While its switch is on the app moves
// the board in a drag itself, as it moves an orb: a window manager would not tell where the board was let go.
class BoardTuck : public QObject, private tuck::Owner {
    Q_OBJECT
public:
    // `margin`: the room of the board's window around its square.
    BoardTuck(QQuickView& view, int margin, const Strings& strings);

    // The board's settings, once its window is on the screen.
    void configure(const QVariantMap& spec);
    // Its live values, one map of BoardViews.
    void setLive(const QVariantMap& view);
    // Its context menu or its score card is open: meanwhile it stays out.
    void setMenuOpen(bool open);
    void setCardOpen(bool open);

    // The edge the last drag chose, stored with the board's position.
    std::optional<tuck::Edge> edge() const { return edge_; }
    void setEdge(std::optional<tuck::Edge> edge) { edge_ = edge; }
    // The square came to rest: its top-left corner where it was let go, and where it snapped to.
    void rested(QPoint released, QPoint resting);
    // Where the square's corner goes with another side, so that the board stays docked; none while it does not tuck.
    std::optional<QPoint> resized(int newSide) const;

    // Starts the app's own drag from the press under way; false: the window manager moves the board.
    bool beginDrag();
    bool dragging() const { return drag_.has_value(); }

    // In its handle: off the screen.
    bool away() const { return tuck_.away(); }
    // The pointer is at the handle or between it and the board.
    bool pointed() const { return tuck_.pointed(); }
    // What the way into the handle leaves of the window's opacity.
    double share() const { return share_; }

public slots:
    // A display changed: a docked board keeps to its edge, or finds it on the main display when its own is gone.
    void followScreens();

signals:
    void shareChanged();
    void pointedChanged();
    // The app's own drag ended somewhere else than it began.
    void dropped();
    // The board comes back on the screen: its content is due.
    void returning();

protected:
    bool eventFilter(QObject* object, QEvent* event) override;

private:
    void refreshTuck() override;
    void drawTucking(const tuck::Place& place, const tuck::Frame& frame) override;
    void leaveForHandle() override;
    void returnFromHandle() override;
    void tuckChanged() override {}
    void handlePointed() override { emit pointedChanged(); }
    QRegion pointerRegion() const override;
    tuck::Reading handleReading() const override;
    QString handleLabel() const override;

    int side() const;
    QPointF center() const;
    QRectF usableArea() const;
    void setInside(bool inside);
    void dragTo(QPointF global);
    void endDrag(QPointF local);
    void fitInput();
    void dress();

    struct Drag {
        QPointF press;
        QPoint from;
        bool moved;
    };

    QQuickView& view_;
    const int margin_;
    const Strings& strings_;
    QVariantMap spec_;
    bool on_ = false, clickThrough_ = false;
    bool menuOpen_ = false, cardOpen_ = false;
    bool inside_ = false;
    // The pointer reaches the square only, not the whole window.
    bool isFitted_ = false;
    std::optional<QPointF> press_;
    std::optional<Drag> drag_;
    std::optional<tuck::Edge> edge_;
    // The usable area it last rested docked in.
    std::optional<QRectF> restedOn_;
    double share_ = 1;
    QElapsedTimer clock_;
    orb::Gauge gauge_;
    QString speed_ = QStringLiteral("0");
    tuck::EdgeTuck tuck_;
};
