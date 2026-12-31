#pragma once

#include <QObject>
#include <QPointer>
#include <QQuickView>
#include <QTimer>
#include <QVariantMap>
#include <map>
#include <memory>

#include "board/board_tuck.hpp"
#include "orb/idle_fade.hpp"
#include "tuck/screen_watch.hpp"

class BoardStore;
class QQmlEngine;
class Strings;

// DESIGN 2c Interaction and window: one frameless, transparent, non-activating window per visible board, keep-above
// and click-through as its settings say, dragged anywhere and snapped to a 12 pt margin near a screen edge, faded when
// idle like an orb (the square and its bloom together, as one window), and tucked into the edge by its BoardTuck.
class BoardWindows : public QObject {
    Q_OBJECT
public:
    // The margin around the board's rounded square, where its bloom fades out (DESIGN 2c Perimeter: 40 pt).
    static constexpr int kMargin = 40;
    BoardWindows(BoardStore& store, QQmlEngine& engine, const Strings& strings, QObject* parent = nullptr);
    ~BoardWindows() override;
    void apply(const QVariantMap& views);
    // Development aid: a board's window, for snapshots.
    QQuickWindow* window(const QString& id) const;

    Q_INVOKABLE void startMove(const QString& id);
    Q_INVOKABLE void openMenu(const QString& id);
    // The pointer is on the board's square (a drag included): a faded board comes back at once.
    Q_INVOKABLE void setHovered(const QString& id, bool hovered);
    // Its context menu or its score card opened or closed.
    Q_INVOKABLE void setMenuOpen(const QString& id, bool open);
    Q_INVOKABLE void setCardOpen(const QString& id, bool open);

signals:
    void dashboardRequested();
    void settingsRequested();

private:
    struct Board {
        std::unique_ptr<QQuickView> view;
        QTimer settle;
        QString style, size;
        bool alwaysOnTop = true, clickThrough = false;
        double opacity = 1;
        bool fadeWhenIdle = false, idle = true, hovered = false;
        IdleFade fade;
        std::unique_ptr<IdleFadeMotion> motion;
        std::unique_ptr<BoardTuck> tuck;
    };
    void sync();
    void settle(const QString& id);
    void showCurrent(const QString& id);
    void updateFade(Board& board);
    static void applyOpacity(Board& board);
    static int side(const QString& size);
    QPoint defaultPosition(int index, int side) const;

    BoardStore& store_;
    QQmlEngine& engine_;
    const Strings& strings_;
    tuck::ScreenWatch screens_;
    std::map<QString, std::unique_ptr<Board>> boards_;
    QVariantMap views_;
};
