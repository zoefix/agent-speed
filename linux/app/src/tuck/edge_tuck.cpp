#include "tuck/edge_tuck.hpp"

#include <QAccessible>
#include <QElapsedTimer>
#include <QGuiApplication>
#include <QScreen>
#include <QWindow>
#include <algorithm>
#include <cmath>
#include <vector>

#include "desktop_accessibility.hpp"
#include "orb/x11.hpp"
#include "tuck/edge_handle_window.hpp"

namespace tuck {

namespace {

constexpr int kFrameMs = 16;
// The live bar changes at most this often.
constexpr double kReadingInterval = 0.5;

double now() {
    static const QElapsedTimer clock = [] {
        QElapsedTimer started;
        started.start();
        return started;
    }();
    return static_cast<double>(clock.nsecsElapsed()) / 1e9;
}

int milliseconds(double seconds) { return std::max(1, static_cast<int>(std::ceil(seconds * 1000))); }

// The tucks whose handles are up. Orbs and boards do not keep clear of each other on Linux, so two may want one place.
std::vector<const EdgeTuck*>& handlesUp() {
    static std::vector<const EdgeTuck*> tucks;
    return tucks;
}

}  // namespace

std::optional<Place> restingPlace(std::optional<Edge> chosen, QPointF center, double half) {
    if (!EdgeTuck::available()) return std::nullopt;
    const QScreen* screen = QGuiApplication::screenAt(center.toPoint());
    if (!screen) return std::nullopt;
    const QRectF usable = screen->availableGeometry();
    const auto edge = dockedEdge(chosen, center, half, usable);
    if (!edge) return std::nullopt;
    return Place{*edge, QRectF(center.x() - half, center.y() - half, 2 * half, 2 * half), usable};
}

bool EdgeTuck::available() {
    static const bool wayland = QGuiApplication::platformName().startsWith(QLatin1String("wayland"));
    return !wayland;
}

EdgeTuck::EdgeTuck(QWindow& window, Owner& owner) : window_(window), owner_(owner) {
    for (auto* timer : {&next_, &pendingReading_}) {
        timer->setSingleShot(true);
        timer->setTimerType(Qt::PreciseTimer);
    }
    QObject::connect(&next_, &QTimer::timeout, [this] { owner_.refreshTuck(); });
    QObject::connect(&pendingReading_, &QTimer::timeout, [this] { readingChanged(); });
}

EdgeTuck::~EdgeTuck() { std::erase(handlesUp(), this); }

void EdgeTuck::update(const Situation& situation) {
    situation_ = situation;
    if (updating_) {
        // Something the update below did reached the owner; it goes round again with this.
        stale_ = true;
        return;
    }
    updating_ = true;
    do {
        stale_ = false;
        follow();
    } while (stale_);
    updating_ = false;
    schedule();
}

void EdgeTuck::follow() {
    if (situation_.place && place_ != situation_.place) {
        place_ = situation_.place;
        if (core_.handleUp()) {
            placeHandle();
            draw(core_.progress(), core_.crossfades());
        }
    }
    // A window that is not on the screen has nothing to fold, whatever its settings say.
    const bool shown = situation_.shown && (window_.isVisible() || core_.away());
    const bool reducedMotion = place_ && DesktopAccessibility::shared().reducedMotion();
    core_.update({shown, situation_.place.has_value(), situation_.busy, situation_.onWindow, onHandle_, reducedMotion}, now());
    if (core_.handleUp()) handle_->setWide(!core_.away());
    if (!core_.held()) focus_.reset();
}

void EdgeTuck::schedule() {
    if (core_.moving()) next_.start(kFrameMs);
    else if (const auto at = core_.wake()) next_.start(milliseconds(*at - now()));
    else next_.stop();
}

void EdgeTuck::dress(bool alwaysOnTop, double opacity, bool dark) {
    alwaysOnTop_ = alwaysOnTop;
    opacity_ = opacity;
    dark_ = dark;
    if (handle_) dressHandle();
    if (core_.handleUp()) draw(core_.progress(), core_.crossfades());
}

void EdgeTuck::readingChanged() {
    if (!core_.handleUp()) return;
    const Reading reading = owner_.handleReading();
    if (reading == handle_->reading()) {
        pendingReading_.stop();
        return;
    }
    if (const double wait = readAt_ + kReadingInterval - now(); wait > 0.01) {
        if (!pendingReading_.isActive()) pendingReading_.start(milliseconds(wait));
        return;
    }
    readAt_ = now();
    handle_->setReading(reading, !DesktopAccessibility::shared().reducedMotion());
}

// ---- the stage

void EdgeTuck::showHandle() {
    if (!handle_) makeHandle();
    placeHandle();
    handlesUp().push_back(this);
    handle_->setWide(true);
    handle_->setReading(owner_.handleReading(), false);
    readAt_ = now();
    handle_->appear(window_);
}

void EdgeTuck::hideHandle() {
    std::erase(handlesUp(), this);
    pendingReading_.stop();
    handle_->hide();
    handle_->setGrown(false, false);
    onHandle_ = false;
}

void EdgeTuck::growHandle(bool grown) { handle_->setGrown(grown, !DesktopAccessibility::shared().reducedMotion()); }

void EdgeTuck::leaveScreen() { owner_.leaveForHandle(); }

void EdgeTuck::returnToScreen() {
    // The window manager forgot the virtual desktop of a window that left the screen; the handle is still on it.
    if (const auto desktop = orb::x11::desktop(handle_.get())) orb::x11::setDesktop(&window_, *desktop);
    owner_.returnFromHandle();
}

void EdgeTuck::draw(double progress, bool crossfade) {
    if (!place_) return;
    const Frame frame = frameAt(progress, place_->body, handleRect_, crossfade);
    if (handle_) handle_->showAt(opacity_ * frame.handleShare);
    owner_.drawTucking(*place_, frame);
}

void EdgeTuck::tuckedChanged() { owner_.tuckChanged(); }

// ---- the handle

void EdgeTuck::makeHandle() {
    handle_ = std::make_unique<HandleWindow>();
    handle_->label = [this] { return owner_.handleLabel(); };
    QObject::connect(handle_.get(), &HandleWindow::hovered, [this](bool on) {
        onHandle_ = on;
        owner_.handlePointed();
        owner_.refreshTuck();
    });
    QObject::connect(handle_.get(), &HandleWindow::pressed, [this] {
        core_.open();
        owner_.refreshTuck();
    });
    QObject::connect(handle_.get(), &HandleWindow::expandRequested, [this] { expand(); });
    QObject::connect(&DesktopAccessibility::shared(), &DesktopAccessibility::changed, handle_.get(), [this] { dressHandle(); });
    dressHandle();
}

void EdgeTuck::dressHandle() {
    handle_->setOnTop(alwaysOnTop_);
    handle_->setLook(dark_, DesktopAccessibility::shared().highContrast());
}

void EdgeTuck::placeHandle() {
    std::vector<QRectF> taken;
    for (const auto* other : handlesUp()) {
        if (other != this) taken.push_back(other->target_);
    }
    const QPointF center = place_->body.center();
    handleRect_ = handleAt(place_->edge, center, place_->usable, taken);
    target_ = targetOf(place_->edge, handleRect_, place_->usable);
    handle_->place({place_->edge, handleRect_, target_, corridorOf(target_, center, owner_.pointerRegion()), place_->usable});
}

// For someone who may not point at the window: it comes out, is offered as the place to go on from, and stays until the
// user turns to another window.
void EdgeTuck::expand() {
    if (!core_.tucked()) return;
    core_.hold();
    focus_ = std::make_unique<orb::x11::ActiveWindowWatch>([this] {
        // Later, for this ends the watch it comes from.
        QTimer::singleShot(0, handle_.get(), [this] {
            core_.release();
            owner_.refreshTuck();
        });
    });
    owner_.refreshTuck();
    QAccessibleEvent event(&window_, QAccessible::Focus);
    QAccessible::updateAccessibility(&event);
}

}  // namespace tuck
