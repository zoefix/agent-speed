#pragma once

#include <QAccessibleObject>

namespace tuck {

class HandleWindow;

// DESIGN 7: an edge handle is a button named `a11y.tuck.handle` (its window's name and speed). Pressing it brings the
// window out and keeps it there until the focus leaves. Reached through QAccessible's factory for HandleWindow.
class HandleAccessible : public QAccessibleObject, public QAccessibleActionInterface {
public:
    explicit HandleAccessible(HandleWindow* window);

    QWindow* window() const override;
    QAccessibleInterface* parent() const override;
    int childCount() const override { return 0; }
    QAccessibleInterface* child(int) const override { return nullptr; }
    int indexOfChild(const QAccessibleInterface*) const override { return -1; }
    QAccessible::Role role() const override { return QAccessible::Button; }
    QString text(QAccessible::Text t) const override;
    QRect rect() const override;
    QAccessible::State state() const override;
    void* interface_cast(QAccessible::InterfaceType type) override;

    QStringList actionNames() const override { return {pressAction()}; }
    void doAction(const QString& name) override;
    QStringList keyBindingsForAction(const QString&) const override { return {}; }

    static QAccessibleInterface* factory(const QString& className, QObject* object);

private:
    HandleWindow* handle() const;
};

}  // namespace tuck
