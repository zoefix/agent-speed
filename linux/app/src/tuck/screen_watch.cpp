#include "tuck/screen_watch.hpp"

#include <QGuiApplication>
#include <QScreen>

namespace tuck {

ScreenWatch::ScreenWatch(QObject* parent) : QObject(parent) {
    settling_.setSingleShot(true);
    settling_.setInterval(500);
    connect(&settling_, &QTimer::timeout, this, &ScreenWatch::changed);
    for (auto* screen : QGuiApplication::screens()) watch(screen);
    connect(qApp, &QGuiApplication::screenAdded, this, [this](QScreen* screen) {
        watch(screen);
        settling_.start();
    });
    connect(qApp, &QGuiApplication::screenRemoved, this, [this] { settling_.start(); });
}

void ScreenWatch::watch(QScreen* screen) {
    // A new scale changes the geometry in points too.
    connect(screen, &QScreen::geometryChanged, this, [this] { settling_.start(); });
    connect(screen, &QScreen::availableGeometryChanged, this, [this] { settling_.start(); });
}

}  // namespace tuck
