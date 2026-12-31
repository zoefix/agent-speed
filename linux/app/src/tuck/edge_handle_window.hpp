#pragma once

#include <QElapsedTimer>
#include <QRasterWindow>
#include <QRegion>
#include <QTimer>
#include <functional>

#include "tuck/edge_handle_look.hpp"

namespace tuck {

// The window of an edge handle (DESIGN 2, *Tuck into the edge*), with the flags of the orbs' windows. Translucent around
// the pill, it lets the pointer through but in the handle's target, or, while the window it stands for is out, on the way
// between the two. It repaints for the short tween of a new reading and while it grows, else never. To assistive apps it
// is a button (HandleAccessible).
class HandleWindow : public QRasterWindow {
    Q_OBJECT
public:
    HandleWindow();

    // Global points: the handle at rest, its target, the way from there to the window it stands for, and the area it
    // stays in.
    struct Areas {
        Edge edge = Edge::Right;
        QRectF handle, target;
        QRegion corridor;
        QRectF usable;
    };
    void place(const Areas& areas);
    void setOnTop(bool on);
    void setLook(bool dark, bool highContrast);
    void setReading(const Reading& reading, bool animated);
    const Reading& reading() const { return reading_; }
    void setGrown(bool grown, bool animated);
    // The pointer counts in the whole corridor, not only in the target.
    void setWide(bool wide);
    // Comes up in its place, unseen, on the virtual desktop of `owner`, the window it stands for, and directly above it.
    void appear(QWindow& owner);
    // 0: unseen, though the pointer still finds it.
    void showAt(double opacity);
    bool isSeen() const;

    // Accessibility: its name, asked for when it is read, and its press action.
    std::function<QString()> label;
    void expand() { emit expandRequested(); }
    QRect handleRect() const { return areas_.handle.toRect(); }
    QAccessibleInterface* accessibleRoot() const override;

signals:
    void hovered(bool on);
    void pressed();
    // Pressed by an assistive app or a finger, without a pointer that could stay on the window.
    void expandRequested();

protected:
    void paintEvent(QPaintEvent* event) override;
    bool event(QEvent* event) override;
    void mousePressEvent(QMouseEvent* event) override;
    void closeEvent(QCloseEvent* event) override;

private:
    HandlePose pose() const;
    void layOut();
    void applyShape();
    void setHovered(bool on);
    void animate();
    void step();

    Areas areas_;
    bool wide_ = true;
    bool isStale_ = false;
    HandleLook look_;
    Reading reading_;
    Bar bar_, barFrom_, barTo_;
    double depth_ = kDepth, depthFrom_ = kDepth, depthTo_ = kDepth;
    // Since the bar or the depth started to change; invalid while it does not.
    QElapsedTimer barClock_, growClock_;
    QTimer frames_;
    bool hovered_ = false;
};

}  // namespace tuck
