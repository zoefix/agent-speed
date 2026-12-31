#pragma once

#include <QRectF>
#include <QRegion>
#include <QString>
#include <QTimer>
#include <memory>
#include <optional>

#include "tuck/edge_handle_look.hpp"
#include "tuck/edge_tuck_core.hpp"
#include "tuck/edge_tuck_geometry.hpp"

class QWindow;
namespace orb::x11 {
class ActiveWindowWatch;
}

namespace tuck {

class HandleWindow;

// Where a window tucks, in global points.
struct Place {
    Edge edge = Edge::Right;
    QRectF body;    // the window's disc box or square at rest
    QRectF usable;  // its display without the panels
    bool operator==(const Place&) const = default;
};
// The place of a window that rests at `center`; none where it is not docked or its place is unknown.
std::optional<Place> restingPlace(std::optional<Edge> chosen, QPointF center, double half);

// The orb or board an EdgeTuck tucks away.
class Owner {
public:
    virtual ~Owner() = default;
    // Asks for EdgeTuck::update() with the situation as it is now: a delay is over, a frame is due, or the pointer came
    // to the handle or left it.
    virtual void refreshTuck() = 0;
    // Draws the window as `frame` says between its place and the handle.
    virtual void drawTucking(const Place& place, const Frame& frame) = 0;
    // In its handle the window leaves the screen; it comes back where it rests.
    virtual void leaveForHandle() = 0;
    virtual void returnFromHandle() = 0;
    // The window started to fold, or to come out (EdgeTuck::tucked()).
    virtual void tuckChanged() = 0;
    // The pointer at the handle is as good as on the window (EdgeTuck::pointed()).
    virtual void handlePointed() = 0;
    // Where the window takes the pointer itself, in global points; there it stays free of its handle.
    virtual QRegion pointerRegion() const = 0;
    virtual Reading handleReading() const = 0;
    virtual QString handleLabel() const = 0;
};

// Tucks a window that rests docked at a screen edge into a slim handle there, and brings it back (DESIGN 2, *Tuck into
// the edge*). The owner tells its situation; what to do about it is Core's, and this class does it with the real window
// and its HandleWindow. Nothing runs while nothing changes.
class EdgeTuck : private Stage {
public:
    // Whether the window system lets an app place its windows. Under Wayland (without XWayland) it does not: there no
    // switch is offered, and a stored one does nothing.
    static bool available();

    EdgeTuck(QWindow& window, Owner& owner);
    ~EdgeTuck() override;

    struct Situation {
        std::optional<Place> place;  // none while the window must not tuck
        bool shown = false;          // out on the desktop or in its handle, not hidden
        bool busy = false;
        bool onWindow = false;  // the pointer is on the window or what belongs to it
    };
    void update(const Situation& situation);
    // The handle has its window's level and opacity, in the look of its appearance.
    void dress(bool alwaysOnTop, double opacity, bool dark);
    // The window's live value changed.
    void readingChanged();

    bool tucked() const { return core_.tucked(); }
    bool away() const { return core_.away(); }
    // The pointer is on the handle or between it and the window.
    bool pointed() const { return onHandle_; }

private:
    void showHandle() override;
    void hideHandle() override;
    void growHandle(bool grown) override;
    void leaveScreen() override;
    void returnToScreen() override;
    void draw(double progress, bool crossfade) override;
    void tuckedChanged() override;

    void follow();
    void schedule();
    void makeHandle();
    void placeHandle();
    void dressHandle();
    void expand();

    QWindow& window_;
    Owner& owner_;
    Core core_{*this};
    Situation situation_;
    bool updating_ = false, stale_ = false;
    // Where it went in; kept until it is out again.
    std::optional<Place> place_;
    QRectF handleRect_, target_;
    std::unique_ptr<HandleWindow> handle_;
    bool onHandle_ = false;
    bool alwaysOnTop_ = true, dark_ = true;
    double opacity_ = 1;
    double readAt_ = 0;
    // The next frame or the end of a delay, and a reading that waits for its turn.
    QTimer next_, pendingReading_;
    std::unique_ptr<orb::x11::ActiveWindowWatch> focus_;
};

}  // namespace tuck
