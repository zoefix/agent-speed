#pragma once

#include <QAbstractNativeEventFilter>
#include <QPointF>
#include <QRectF>
#include <cstdint>
#include <functional>
#include <optional>

class QRegion;
class QWindow;

// X11 window properties Qt does not expose; every function does nothing outside xcb.
namespace orb::x11 {

bool available();
// Clicks land only inside the disc (logical center and radius within the window); elsewhere they reach the desktop.
void setInputDisc(QWindow* window, QPointF center, double radius);
// Clicks land only inside the rectangle (logical, within the window).
void setInputRect(QWindow* window, QRectF rect);
// Clicks land only inside the region (logical, within the window).
void setInputRegion(QWindow* window, const QRegion& region);
// KWin blurs the desktop behind the disc (_KDE_NET_WM_BLUR_BEHIND_REGION).
void setBlurDisc(QWindow* window, QPointF center, double radius);
bool blurSupported();
// Keeps the orb out of the task manager and the pager.
void skipTaskbar(QWindow* window);
// Puts a window that is on the screen directly above another one, so that what covers that one covers both.
void stackAbove(QWindow* window, QWindow* other);
// Something blends translucent windows with what is behind them (a compositing manager); true outside xcb.
bool composited();
// The virtual desktop a window is on (0xFFFFFFFF: every one), and the one a window asks for before it is shown.
std::optional<std::uint32_t> desktop(QWindow* window);
void setDesktop(QWindow* window, std::uint32_t number);

// Calls `turned` once the user turned to another window than the one active now.
class ActiveWindowWatch : public QAbstractNativeEventFilter {
public:
    explicit ActiveWindowWatch(std::function<void()> turned);
    bool nativeEventFilter(const QByteArray& type, void* message, qintptr* result) override;

private:
    std::function<void()> turned_;
    std::uint32_t active_ = 0;
};

}  // namespace orb::x11
