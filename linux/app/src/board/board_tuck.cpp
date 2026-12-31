#include "board/board_tuck.hpp"

#include <QGuiApplication>
#include <QMouseEvent>
#include <QQuickItem>
#include <QQuickView>
#include <QScreen>
#include <QStringList>
#include <QTimer>
#include <cmath>

#include "appearance.hpp"
#include "heat.hpp"
#include "orb/x11.hpp"
#include "strings.hpp"

BoardTuck::BoardTuck(QQuickView& view, int margin, const Strings& strings)
    : view_(view), margin_(margin), strings_(strings), tuck_(view, *this) {
    clock_.start();
    view_.installEventFilter(this);
    connect(&Appearance::instance(), &Appearance::changed, this, &BoardTuck::dress);
}

void BoardTuck::configure(const QVariantMap& spec) {
    spec_ = spec;
    on_ = spec.value(QStringLiteral("tuckAtEdge")).toBool() && tuck::EdgeTuck::available();
    clickThrough_ = spec.value(QStringLiteral("clickThrough")).toBool();
    fitInput();
    dress();
    refreshTuck();
}

void BoardTuck::setLive(const QVariantMap& view) {
    if (view.isEmpty()) return;
    speed_ = view.value(QStringLiteral("liveText")).toString();
    gauge_.setRedline(view.value(QStringLiteral("redline")).toDouble());
    gauge_.update(view.value(QStringLiteral("live")).toDouble(), static_cast<double>(clock_.nsecsElapsed()) / 1e9);
    tuck_.readingChanged();
}

void BoardTuck::setMenuOpen(bool open) {
    menuOpen_ = open;
    fitInput();
    refreshTuck();
}

void BoardTuck::setCardOpen(bool open) {
    cardOpen_ = open;
    refreshTuck();
}

// ---- its place

int BoardTuck::side() const { return view_.width() - 2 * margin_; }

QPointF BoardTuck::center() const { return QPointF(view_.position()) + QPointF(view_.width() / 2.0, view_.height() / 2.0); }

QRectF BoardTuck::usableArea() const { return view_.screen()->availableGeometry(); }

void BoardTuck::rested(QPoint released, QPoint resting) {
    const double half = side() / 2.0;
    const QPointF middle(half, half);
    const QRectF usable = usableArea();
    const QPointF at = QPointF(resting) + middle;
    // Where nothing had to snap, the edge chosen before stays as long as the board is docked there.
    if (released != resting) edge_ = tuck::chosenEdge(QPointF(released) + middle, at, half, usable);
    else if (edge_ && tuck::dockedEdge(edge_, at, half, usable) != edge_) edge_.reset();
    if (!tuck::dockedEdge(edge_, at, half, usable)) restedOn_.reset();
    refreshTuck();
}

std::optional<QPoint> BoardTuck::resized(int newSide) const {
    if (!on_) return std::nullopt;
    const double before = side() / 2.0, after = newSide / 2.0;
    const QPointF at = tuck::redocked(center(), before, usableArea(), after, usableArea());
    return (at - QPointF(after, after)).toPoint();
}

void BoardTuck::followScreens() {
    if (!on_ || !restedOn_ || drag_) return;
    const QPointF at = center();
    const QScreen* screen = QGuiApplication::screenAt(at.toPoint());
    if (!screen) screen = QGuiApplication::primaryScreen();
    if (!screen) return;
    const QRectF usable = screen->availableGeometry();
    if (usable != *restedOn_) {
        const double half = side() / 2.0;
        const QPointF to = tuck::redocked(at, half, *restedOn_, half, usable);
        view_.setPosition((to - QPointF(view_.width() / 2.0, view_.height() / 2.0)).toPoint());
    }
    refreshTuck();
}

// ---- the pointer and the drag

bool BoardTuck::eventFilter(QObject* object, QEvent* event) {
    switch (event->type()) {
        case QEvent::Enter: setInside(true); break;
        case QEvent::Leave: setInside(false); break;
        case QEvent::MouseButtonPress: {
            const auto* press = static_cast<QMouseEvent*>(event);
            if (press->button() == Qt::LeftButton) press_ = press->globalPosition();
            break;
        }
        case QEvent::MouseMove: {
            const auto* move = static_cast<QMouseEvent*>(event);
            setInside(true);
            if (!drag_) break;
            if (move->buttons() & Qt::LeftButton) dragTo(move->globalPosition());
            else endDrag(move->position());  // its release never came
            break;
        }
        case QEvent::MouseButtonRelease: {
            const auto* release = static_cast<QMouseEvent*>(event);
            if (release->button() != Qt::LeftButton) break;
            press_.reset();
            if (drag_) endDrag(release->position());
            break;
        }
        default: break;
    }
    return QObject::eventFilter(object, event);
}

void BoardTuck::setInside(bool inside) {
    if (inside == inside_) return;
    inside_ = inside;
    refreshTuck();
}

bool BoardTuck::beginDrag() {
    // Without a press of the mouse a finger drags it, and only the window manager can follow that.
    if (!on_ || !press_) return false;
    drag_ = Drag{*press_, view_.position(), false};
    refreshTuck();
    return true;
}

void BoardTuck::dragTo(QPointF global) {
    const QPointF way = global - drag_->press;
    if (!drag_->moved && std::hypot(way.x(), way.y()) < 4) return;
    drag_->moved = true;
    view_.setPosition(drag_->from + way.toPoint());
}

void BoardTuck::endDrag(QPointF local) {
    const bool moved = drag_->moved;
    drag_.reset();
    press_.reset();
    // A pointer that left the square while the button was down is not announced any more.
    inside_ = QRectF(margin_, margin_, side(), side()).contains(local);
    if (moved) emit dropped();
    refreshTuck();
}

// While its switch is on, the pointer finds the board's square and not the glow around it, so that it can be on the
// handle beside the board; but an open menu may lie over both.
void BoardTuck::fitInput() {
    if (clickThrough_ || (!on_ && !isFitted_)) return;
    isFitted_ = on_;
    const QRectF whole(0, 0, view_.width(), view_.height());
    orb::x11::setInputRect(&view_, on_ && !menuOpen_ ? whole.adjusted(margin_, margin_, -margin_, -margin_) : whole);
}

// ---- its handle

void BoardTuck::refreshTuck() {
    std::optional<tuck::Place> place;
    // A click-through board takes no pointer, so none could keep it out once it came back.
    if (on_ && !clickThrough_ && !drag_) place = tuck::restingPlace(edge_, center(), side() / 2.0);
    if (place) restedOn_ = place->usable;
    tuck_.update({place, true, drag_ || menuOpen_ || cardOpen_ || view_.isActive(), inside_});
}

// The window stays where it is: its picture shrinks into the handle, which lies in the window's margin.
void BoardTuck::drawTucking(const tuck::Place& place, const tuck::Frame& frame) {
    share_ = frame.windowShare;
    emit shareChanged();
    auto* root = view_.rootObject();
    if (!root) return;
    const QRectF whole(0, 0, view_.width(), view_.height());
    const QRectF square = whole.adjusted(margin_, margin_, -margin_, -margin_);
    root->setProperty("picture", frame.drawn == place.body
                                     ? QRectF()
                                     : tuck::pictureIn(whole, square, frame.drawn.translated(square.topLeft() - place.body.topLeft())));
}

void BoardTuck::leaveForHandle() {
    inside_ = false;
    view_.hide();
    // Its animations would run on behind a window nobody sees.
    if (auto* root = view_.rootObject()) root->setVisible(false);
}

void BoardTuck::returnFromHandle() {
    emit returning();
    if (auto* root = view_.rootObject()) root->setVisible(true);
    const QPoint at = view_.position();
    view_.show();
    QTimer::singleShot(60, this, [this, at] {
        if (!view_.isVisible()) return;
        // Some window managers place a window anew when it is shown again.
        if (!drag_ && view_.position() != at) view_.setPosition(at);
        fitInput();
    });
}

// Just inside the square, so that rounding leaves no gap around it.
QRegion BoardTuck::pointerRegion() const {
    return QRect(view_.position() + QPoint(margin_, margin_), QSize(side(), side())).adjusted(1, 1, -1, -1);
}

tuck::Reading BoardTuck::handleReading() const {
    if (gauge_.tier() == orb::Tier::Idle) return {};
    return {heat::of(gauge_.value(), gauge_.redline()), gauge_.tier() >= orb::Tier::Overdrive};
}

// DESIGN 7: `boards.title` and the board's sources, and its speed.
QString BoardTuck::handleLabel() const {
    QStringList name{strings_.t(QStringLiteral("boards.title"))};
    const auto sources = spec_.value(QStringLiteral("sources"));
    if (sources.typeId() == QMetaType::QString) {
        name.push_back(strings_.t(QStringLiteral("orbs.sources.all")));
    } else {
        for (const auto& key : sources.toStringList()) name.push_back(strings_.t(QStringLiteral("source.") + key));
    }
    return strings_.fmt(QStringLiteral("a11y.tuck.handle"), {name.join(strings_.t(QStringLiteral("list.separator"))), speed_});
}

void BoardTuck::dress() {
    tuck_.dress(spec_.value(QStringLiteral("alwaysOnTop"), true).toBool(), spec_.value(QStringLiteral("opacity"), 1.0).toDouble(),
                Appearance::instance().dark());
}
