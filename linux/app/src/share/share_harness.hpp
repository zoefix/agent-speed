#pragma once

#include <QObject>
#include <QString>
#include <QTimer>
#include <deque>
#include <functional>

class QQuickWindow;
class ShareController;
class Strings;

// Development aid (`--share-snapshots=<folder>`): every kind of share card exported exactly as the window exports it,
// in each language (`AGENT_SPEED_SHARE_LANGUAGES`, default all four), from the sample history of 500 days, with the
// characters installed (or in AGENT_SPEED_CHARACTERS); then one card per vendor (the sample Codex days relabelled) and
// the share window itself, light and dark. Quits when done. As macOS ShareCardHarness.
class ShareHarness : public QObject {
    Q_OBJECT
public:
    ShareHarness(ShareController& controller, Strings& strings, std::function<QQuickWindow*()> openWindow, QString folder,
                 QObject* parent = nullptr);
    void start();

private:
    void next();
    void write(const QString& name);

    ShareController& controller_;
    Strings& strings_;
    std::function<QQuickWindow*()> openWindow_;
    QString folder_;
    std::deque<std::function<int()>> steps_;
    QTimer timer_;
    int waited_ = 0;
};
