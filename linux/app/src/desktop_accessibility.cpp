#include "desktop_accessibility.hpp"

#include <QDBusArgument>
#include <QDBusConnection>
#include <QDBusMessage>
#include <QDBusMetaType>
#include <QDBusPendingCallWatcher>
#include <QDBusPendingReply>
#include <QStringList>
#include <optional>

namespace {

const QString kService = QStringLiteral("org.freedesktop.portal.Desktop");
const QString kPath = QStringLiteral("/org/freedesktop/portal/desktop");
const QString kInterface = QStringLiteral("org.freedesktop.portal.Settings");

const QString kAppearance = QStringLiteral("org.freedesktop.appearance");
const QString kGnomeInterface = QStringLiteral("org.gnome.desktop.interface");
const QString kGnomeAccessibility = QStringLiteral("org.gnome.desktop.a11y.interface");
const QString kKde = QStringLiteral("org.kde.kdeglobals.KDE");

// 0: no preference, 1: the wish; any other number counts as 0, anything else as missing.
std::optional<bool> standardWish(const QVariant& value) {
    bool isNumber = false;
    const auto number = value.toUInt(&isNumber);
    if (!isNumber) return std::nullopt;
    return number == 1;
}

bool is(const QVariant& value, bool wanted) { return value.typeId() == QMetaType::Bool && value.toBool() == wanted; }

}  // namespace

DesktopAccessibility::Wishes DesktopAccessibility::wishes(const Settings& settings) {
    const auto at = [&](const QString& space, const char* key) { return settings.value(space).value(QLatin1String(key)); };
    Wishes w;
    if (const auto standard = standardWish(at(kAppearance, "reduced-motion"))) {
        w.reducedMotion = *standard;
    } else {
        // KDE scales every animation by a factor, written as text; 0 switches them off.
        bool isNumber = false;
        const double factor = at(kKde, "AnimationDurationFactor").toDouble(&isNumber);
        w.reducedMotion = is(at(kGnomeInterface, "enable-animations"), false) || (isNumber && factor <= 0);
    }
    w.highContrast = standardWish(at(kAppearance, "contrast")).value_or(false) || is(at(kGnomeAccessibility, "high-contrast"), true);
    return w;
}

DesktopAccessibility& DesktopAccessibility::shared() {
    static auto* desktop = new DesktopAccessibility;
    return *desktop;
}

DesktopAccessibility::DesktopAccessibility() {
    auto bus = QDBusConnection::sessionBus();
    if (!bus.isConnected()) return;
    qDBusRegisterMetaType<Settings>();
    bus.connect(kService, kPath, kInterface, QStringLiteral("SettingChanged"), this, SLOT(settingChanged(QString, QString, QDBusVariant)));
    auto ask = QDBusMessage::createMethodCall(kService, kPath, kInterface, QStringLiteral("ReadAll"));
    ask << QStringList{kAppearance, kGnomeInterface, kGnomeAccessibility, kKde};
    auto* watcher = new QDBusPendingCallWatcher(bus.asyncCall(ask, 5000), this);
    connect(watcher, &QDBusPendingCallWatcher::finished, this, [this](QDBusPendingCallWatcher* w) {
        const QDBusPendingReply<Settings> reply = *w;
        if (reply.isValid()) {
            settings_ = reply.value();
            take();
        }
        w->deleteLater();
    });
}

void DesktopAccessibility::settingChanged(const QString& space, const QString& key, const QDBusVariant& value) {
    if (space != kAppearance && space != kGnomeInterface && space != kGnomeAccessibility && space != kKde) return;
    settings_[space].insert(key, value.variant());
    take();
}

void DesktopAccessibility::take() {
    const Wishes next = wishes(settings_);
    if (next == wishes_) return;
    wishes_ = next;
    emit changed();
}
