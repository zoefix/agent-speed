#include "tuck/edge_handle_window.hpp"

#include <QAccessible>
#include <QCloseEvent>
#include <QInputDevice>
#include <QMouseEvent>
#include <QPainter>
#include <QPolygon>
#include <QRegion>
#include <QSurfaceFormat>
#include <algorithm>
#include <cmath>

#include "orb/x11.hpp"
#include "tuck/edge_tuck_core.hpp"

namespace tuck {

namespace {

constexpr double kTween = 0.45;
constexpr int kTweenFrameMs = 33, kGrowFrameMs = 16;
// Unseen, but not quite clear, so that no compositor leaves the window out when it looks for the one under the pointer.
constexpr double kUnseen = 0.01;

// How far an ease-out over `seconds` is that started with `clock`; 1 once it is over or when none runs.
double eased(const QElapsedTimer& clock, double seconds) {
    if (!clock.isValid()) return 1;
    const double u = std::min(1.0, static_cast<double>(clock.nsecsElapsed()) / 1e9 / seconds);
    return 1 - std::pow(1 - u, 3);
}

}  // namespace

HandleWindow::HandleWindow() {
    QSurfaceFormat format;
    format.setAlphaBufferSize(8);
    setFormat(format);
    setTitle(QStringLiteral("Agent Speed"));
    setOnTop(true);
    bar_ = barTo_ = look_.bar(reading_);
    frames_.setTimerType(Qt::PreciseTimer);
    connect(&frames_, &QTimer::timeout, this, &HandleWindow::step);
}

void HandleWindow::setOnTop(bool on) {
    Qt::WindowFlags wanted = Qt::Tool | Qt::FramelessWindowHint | Qt::NoDropShadowWindowHint | Qt::WindowDoesNotAcceptFocus;
    if (on) wanted |= Qt::WindowStaysOnTopHint;
    if (wanted == flags()) return;
    setFlags(wanted);
    // The next time it is shown Qt would make the window anew for another level and lose what appear() sets on it.
    isStale_ = handle() != nullptr;
}

void HandleWindow::place(const Areas& areas) {
    areas_ = areas;
    layOut();
    if (isVisible()) applyShape();
}

// Large enough for the grown pill with its shadow and glow and for the way to the window, but never past the edge, where
// another display may begin.
void HandleWindow::layOut() {
    const double margin = look_.composited ? HandleLook::kMargin : 0;
    const double inwards = kGrownDepth - kDepth + margin;
    QRectF frame = areas_.handle;
    switch (areas_.edge) {
        case Edge::Left: frame.adjust(0, -margin, inwards, margin); break;
        case Edge::Right: frame.adjust(-inwards, -margin, 0, margin); break;
        case Edge::Top: frame.adjust(-margin, 0, margin, inwards); break;
        case Edge::Bottom: frame.adjust(-margin, -inwards, margin, 0); break;
    }
    if (look_.composited) frame |= QRectF(areas_.corridor.boundingRect());
    setGeometry((frame & areas_.usable).toRect());
    update();
}

void HandleWindow::appear(QWindow& owner) {
    look_.composited = orb::x11::composited();
    if (isStale_) destroy();
    isStale_ = false;
    layOut();
    create();
    applyShape();
    if (const auto desktop = orb::x11::desktop(&owner)) orb::x11::setDesktop(this, *desktop);
    showAt(0);
    show();
    // Once the window manager has taken it in. The owner outlives its handle.
    QTimer::singleShot(60, this, [this, &owner] {
        if (!isVisible()) return;
        applyShape();
        orb::x11::skipTaskbar(this);
        orb::x11::stackAbove(this, &owner);
    });
}

void HandleWindow::showAt(double opacity) { setOpacity(std::max(kUnseen, opacity)); }

bool HandleWindow::isSeen() const { return isVisible() && opacity() > kUnseen; }

void HandleWindow::setWide(bool wide) {
    if (wide == wide_) return;
    wide_ = wide;
    if (isVisible()) applyShape();
}

// Where nothing blends windows with what is behind them, the window is cut to the pill, and only there it has a pointer.
void HandleWindow::applyShape() {
    const QRect whole(0, 0, width(), height());
    const QRegion reach = wide_ ? areas_.corridor : QRegion(areas_.target.toAlignedRect());
    orb::x11::setInputRegion(this, reach.translated(-geometry().topLeft()) & whole);
    setMask(look_.composited ? QRegion() : QRegion(pillPath(pose()).toFillPolygon().toPolygon()) & whole);
}

HandlePose HandleWindow::pose() const { return {areas_.edge, areas_.handle.translated(-geometry().topLeft()), depth_}; }

void HandleWindow::setLook(bool dark, bool highContrast) {
    if (dark == look_.dark && highContrast == look_.highContrast) return;
    look_.dark = dark;
    look_.highContrast = highContrast;
    bar_ = barTo_ = look_.bar(reading_);
    barClock_.invalidate();
    update();
}

void HandleWindow::setReading(const Reading& reading, bool animated) {
    reading_ = reading;
    barFrom_ = bar_;
    barTo_ = look_.bar(reading_);
    if (animated) {
        barClock_.start();
        animate();
        return;
    }
    bar_ = barTo_;
    barClock_.invalidate();
    update();
}

void HandleWindow::setGrown(bool grown, bool animated) {
    const double depth = grown ? kGrownDepth : kDepth;
    if (depth == depthTo_ && (animated || depth == depth_)) return;
    depthFrom_ = depth_;
    depthTo_ = depth;
    // A window cut to its pill takes the new shape at once.
    if (animated && look_.composited) {
        growClock_.start();
        animate();
        return;
    }
    depth_ = depth;
    growClock_.invalidate();
    if (isVisible() && !look_.composited) applyShape();
    update();
}

void HandleWindow::animate() { frames_.start(growClock_.isValid() ? kGrowFrameMs : kTweenFrameMs); }

void HandleWindow::step() {
    const double grown = eased(growClock_, Core::kGrowTime), changed = eased(barClock_, kTween);
    depth_ = depthFrom_ + (depthTo_ - depthFrom_) * grown;
    if (grown >= 1) growClock_.invalidate();
    bar_ = barFrom_.mixed(barTo_, changed);
    if (changed >= 1) barClock_.invalidate();
    update();
    if (growClock_.isValid() || barClock_.isValid()) animate();
    else frames_.stop();
}

void HandleWindow::paintEvent(QPaintEvent*) {
    QPainter p(this);
    p.setCompositionMode(QPainter::CompositionMode_Source);
    p.fillRect(QRect(0, 0, width(), height()), Qt::transparent);
    p.setCompositionMode(QPainter::CompositionMode_SourceOver);
    paintHandle(p, pose(), look_, bar_);
}

// A move counts as an enter does: after a window manager moved a window of the app, Qt drops the enter events until the
// pointer moves over one of its windows.
bool HandleWindow::event(QEvent* event) {
    if (event->type() == QEvent::Enter || event->type() == QEvent::MouseMove) setHovered(true);
    else if (event->type() == QEvent::Leave || event->type() == QEvent::Hide) setHovered(false);
    return QRasterWindow::event(event);
}

void HandleWindow::setHovered(bool on) {
    if (on == hovered_) return;
    hovered_ = on;
    emit hovered(on);
}

void HandleWindow::mousePressEvent(QMouseEvent* event) {
    if (event->button() != Qt::LeftButton) return;
    if (event->deviceType() == QInputDevice::DeviceType::TouchScreen) emit expandRequested();
    else emit pressed();
}

// Closed by the window manager, the handle gives its window back instead of leaving it lost. The event stays accepted:
// a quitting app closes every window too, and is gone before the signal comes.
void HandleWindow::closeEvent(QCloseEvent*) {
    QTimer::singleShot(0, this, [this] { emit pressed(); });
}

QAccessibleInterface* HandleWindow::accessibleRoot() const { return QAccessible::queryAccessibleInterface(const_cast<HandleWindow*>(this)); }

}  // namespace tuck
