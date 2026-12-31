#include "board/board_windows.hpp"

#include <QElapsedTimer>
#include <QGuiApplication>
#include <QQmlEngine>
#include <QQuickItem>
#include <QScreen>
#include <cmath>
#include <set>

#include "board/board_store.hpp"

BoardWindows::BoardWindows(BoardStore& store, QQmlEngine& engine, const Strings& strings, QObject* parent)
    : QObject(parent), store_(store), engine_(engine), strings_(strings) {
    connect(&store_, &BoardStore::changed, this, &BoardWindows::sync);
    sync();
}

BoardWindows::~BoardWindows() = default;

namespace {
double now() {
    static const QElapsedTimer clock = [] {
        QElapsedTimer started;
        started.start();
        return started;
    }();
    return static_cast<double>(clock.nsecsElapsed()) / 1e9;
}
}  // namespace

int BoardWindows::side(const QString& size) { return size == QLatin1String("S") ? 280 : size == QLatin1String("L") ? 420 : 340; }

QPoint BoardWindows::defaultPosition(int index, int edge) const {
    const auto* screen = QGuiApplication::primaryScreen();
    const auto area = screen ? screen->availableGeometry() : QRect(0, 0, 1280, 800);
    return {area.right() - 12 - edge - index * (edge + 24), area.top() + 12 + 48};
}

QQuickWindow* BoardWindows::window(const QString& id) const {
    const auto it = boards_.find(id);
    return it == boards_.end() ? nullptr : it->second->view.get();
}

void BoardWindows::sync() {
    std::set<QString> wanted;
    int index = 0;
    for (const auto& entry : store_.boards()) {
        const auto spec = entry.toMap();
        const auto id = spec.value(QStringLiteral("id")).toString();
        if (!spec.value(QStringLiteral("visible")).toBool()) {
            ++index;
            continue;
        }
        wanted.insert(id);
        auto& slot = boards_[id];
        const auto size = spec.value(QStringLiteral("size")).toString();
        const int edge = side(size);
        if (!slot) {
            slot = std::make_unique<Board>();
            slot->motion = std::make_unique<IdleFadeMotion>([board = slot.get()] { applyOpacity(*board); });
            slot->view = std::make_unique<QQuickView>(&engine_, nullptr);
            auto* view = slot->view.get();
            view->setColor(Qt::transparent);
            view->setResizeMode(QQuickView::SizeRootObjectToView);
            view->setTitle(QStringLiteral("Agent Speed"));
            view->setInitialProperties({{QStringLiteral("boardId"), id}, {QStringLiteral("spec"), spec}, {QStringLiteral("view"), views_.value(id, QVariantMap())}});
            view->loadFromModule(QStringLiteral("AgentSpeed"), QStringLiteral("Board"));
            if (view->status() == QQuickView::Error) {
                for (const auto& e : view->errors()) qWarning() << e.toString();
            }
            slot->tuck = std::make_unique<BoardTuck>(*view, kMargin, strings_);
            slot->tuck->setEdge(store_.tuckEdge(id));
            connect(slot->tuck.get(), &BoardTuck::shareChanged, this, [board = slot.get()] { applyOpacity(*board); });
            connect(slot->tuck.get(), &BoardTuck::pointedChanged, this, [this, board = slot.get()] { updateFade(*board); });
            connect(slot->tuck.get(), &BoardTuck::returning, this, [this, id] { showCurrent(id); });
            connect(slot->tuck.get(), &BoardTuck::dropped, this, [this, id] { settle(id); });
            connect(&screens_, &tuck::ScreenWatch::changed, slot->tuck.get(), &BoardTuck::followScreens);
            slot->settle.setSingleShot(true);
            slot->settle.setInterval(350);
            connect(&slot->settle, &QTimer::timeout, this, [this, id] { settle(id); });
            const auto moved = [this, id] {
                if (auto it = boards_.find(id); it != boards_.end()) it->second->settle.start();
            };
            connect(view, &QWindow::xChanged, this, moved);
            connect(view, &QWindow::yChanged, this, moved);
            const auto square = store_.position(id).value_or(defaultPosition(index, edge));
            view->setGeometry(square.x() - kMargin, square.y() - kMargin, edge + 2 * kMargin, edge + 2 * kMargin);
            slot->size = size;
        }
        auto* view = slot->view.get();
        const bool onTop = spec.value(QStringLiteral("alwaysOnTop")).toBool();
        const bool through = spec.value(QStringLiteral("clickThrough")).toBool();
        Qt::WindowFlags flags = Qt::FramelessWindowHint | Qt::Tool | Qt::NoDropShadowWindowHint | Qt::WindowDoesNotAcceptFocus;
        if (onTop) flags |= Qt::WindowStaysOnTopHint;
        if (through) flags |= Qt::WindowTransparentForInput;
        if (view->flags() != flags) view->setFlags(flags);
        if (slot->size != size) {
            const auto center = view->geometry().center();
            const auto docked = slot->tuck->resized(edge);
            view->resize(edge + 2 * kMargin, edge + 2 * kMargin);
            view->setPosition(docked ? *docked - QPoint(kMargin, kMargin) : center - QPoint(view->width() / 2, view->height() / 2));
            slot->size = size;
        }
        slot->opacity = spec.value(QStringLiteral("opacity")).toDouble();
        slot->fadeWhenIdle = spec.value(QStringLiteral("fadeWhenIdle")).toBool();
        if (through) slot->hovered = false;
        applyOpacity(*slot);
        updateFade(*slot);
        if (auto* root = view->rootObject()) root->setProperty("spec", spec);
        if (!view->isVisible() && !slot->tuck->away()) view->show();
        slot->tuck->configure(spec);
        ++index;
    }
    for (auto it = boards_.begin(); it != boards_.end();) it = wanted.contains(it->first) ? std::next(it) : boards_.erase(it);
}

// Snap: released within 24 pt of a screen edge, the board's square sits 12 pt from it.
void BoardWindows::settle(const QString& id) {
    const auto it = boards_.find(id);
    if (it == boards_.end() || it->second->tuck->dragging()) return;
    auto* w = it->second->view.get();
    const QPoint released = w->position() + QPoint(kMargin, kMargin);
    QPoint square = released;
    const int edgeSide = w->width() - 2 * kMargin;
    if (const auto* screen = w->screen()) {
        const auto area = screen->availableGeometry();
        if (square.x() - area.left() < 24) square.setX(area.left() + 12);
        if (area.right() - (square.x() + edgeSide) < 24) square.setX(area.right() - 12 - edgeSide);
        if (square.y() - area.top() < 24) square.setY(area.top() + 12);
        if (area.bottom() - (square.y() + edgeSide) < 24) square.setY(area.bottom() - 12 - edgeSide);
    }
    if (square != released) w->setPosition(square - QPoint(kMargin, kMargin));
    it->second->tuck->rested(released, square);
    store_.setPosition(id, square, it->second->tuck->edge());
}

void BoardWindows::apply(const QVariantMap& views) {
    views_ = views;
    for (const auto& [id, board] : boards_) {
        const auto view = views.value(id).toMap();
        // In its edge handle a board lays out nothing (DESIGN 2, *Tuck into the edge*).
        if (auto* root = board->view->rootObject(); root && !board->tuck->away()) root->setProperty("view", view);
        // The board's tier: idle while its title is the idle label (DESIGN 1, below 0.5 tok/s for 3 s).
        if (!view.isEmpty()) board->idle = view.value(QStringLiteral("titleLevel")).toInt() == 0;
        board->tuck->setLive(view);
        updateFade(*board);
    }
}

// Out of its edge handle a board shows its current state; what happened meanwhile is over.
void BoardWindows::showCurrent(const QString& id) {
    const auto it = boards_.find(id);
    auto* root = it == boards_.end() ? nullptr : it->second->view->rootObject();
    if (!root) return;
    auto view = views_.value(id).toMap();
    view.insert(QStringLiteral("newPeak"), false);
    view.insert(QStringLiteral("events"), QVariantList());
    root->setProperty("lastLive", -1);
    root->setProperty("view", view);
}

void BoardWindows::startMove(const QString& id) {
    setHovered(id, true);
    const auto it = boards_.find(id);
    if (it != boards_.end() && !it->second->tuck->beginDrag()) it->second->view->startSystemMove();
}

void BoardWindows::setMenuOpen(const QString& id, bool open) {
    if (const auto it = boards_.find(id); it != boards_.end()) it->second->tuck->setMenuOpen(open);
}

void BoardWindows::setCardOpen(const QString& id, bool open) {
    if (const auto it = boards_.find(id); it != boards_.end()) it->second->tuck->setCardOpen(open);
}

void BoardWindows::setHovered(const QString& id, bool hovered) {
    const auto it = boards_.find(id);
    if (it == boards_.end() || it->second->hovered == hovered) return;
    it->second->hovered = hovered;
    updateFade(*it->second);
}

// DESIGN 2c Fade when idle: the orbs' rule on the board's own idle state; the window's opacity carries it. The pointer at
// its edge handle counts as on the board.
void BoardWindows::updateFade(Board& board) {
    const bool engaged = board.hovered || board.tuck->pointed();
    if (board.fade.update(board.fadeWhenIdle, board.idle, engaged, now())) board.motion->setFaded(board.fade.faded());
}

void BoardWindows::applyOpacity(Board& board) {
    if (!board.view) return;
    const double opacity = board.opacity * board.motion->factor() * (board.tuck ? board.tuck->share() : 1);
    if (std::abs(board.view->opacity() - opacity) > 0.0005) board.view->setOpacity(opacity);
}

void BoardWindows::openMenu(const QString& id) { Q_UNUSED(id); }
