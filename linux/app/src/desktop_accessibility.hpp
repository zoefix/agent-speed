#pragma once

#include <QDBusVariant>
#include <QMap>
#include <QObject>
#include <QString>
#include <QVariantMap>

// What the desktop asks of motion and contrast (DESIGN 7), as its settings portal tells: the standard keys
// `reduced-motion` and `contrast`, else GNOME's and KDE's own settings, which the portal passes on. Neither is asked for
// without a portal or until it has answered.
class DesktopAccessibility : public QObject {
    Q_OBJECT
public:
    // Keys and values by namespace.
    using Settings = QMap<QString, QVariantMap>;
    struct Wishes {
        bool reducedMotion = false, highContrast = false;
        bool operator==(const Wishes&) const = default;
    };
    static Wishes wishes(const Settings& settings);

    static DesktopAccessibility& shared();
    bool reducedMotion() const { return wishes_.reducedMotion; }
    bool highContrast() const { return wishes_.highContrast; }

signals:
    void changed();

private slots:
    void settingChanged(const QString& space, const QString& key, const QDBusVariant& value);

private:
    DesktopAccessibility();
    void take();

    Settings settings_;
    Wishes wishes_;
};
