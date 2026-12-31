#include "tuck/edge_handle_accessible.hpp"

#include <QGuiApplication>

#include "tuck/edge_handle_window.hpp"

namespace tuck {

HandleAccessible::HandleAccessible(HandleWindow* window) : QAccessibleObject(window) {}

HandleWindow* HandleAccessible::handle() const { return static_cast<HandleWindow*>(object()); }

QWindow* HandleAccessible::window() const { return handle(); }

QAccessibleInterface* HandleAccessible::parent() const { return QAccessible::queryAccessibleInterface(qApp); }

QString HandleAccessible::text(QAccessible::Text t) const { return t == QAccessible::Name && handle()->label ? handle()->label() : QString(); }

QRect HandleAccessible::rect() const { return handle()->handleRect(); }

QAccessible::State HandleAccessible::state() const {
    QAccessible::State s;
    s.invisible = !handle()->isSeen();
    return s;
}

void* HandleAccessible::interface_cast(QAccessible::InterfaceType type) {
    if (type == QAccessible::ActionInterface) return static_cast<QAccessibleActionInterface*>(this);
    return QAccessibleObject::interface_cast(type);
}

void HandleAccessible::doAction(const QString& name) {
    if (name == pressAction()) handle()->expand();
}

QAccessibleInterface* HandleAccessible::factory(const QString&, QObject* object) {
    if (auto* window = qobject_cast<HandleWindow*>(object)) return new HandleAccessible(window);
    return nullptr;
}

}  // namespace tuck
