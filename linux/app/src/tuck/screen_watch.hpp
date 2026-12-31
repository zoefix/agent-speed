#pragma once

#include <QObject>
#include <QTimer>

class QScreen;

namespace tuck {

// Tells, half a second after the last of them, that displays came or went or changed their size, their scale or the area
// their panels leave, so that windows docked at an edge can follow it.
class ScreenWatch : public QObject {
    Q_OBJECT
public:
    explicit ScreenWatch(QObject* parent = nullptr);

signals:
    void changed();

private:
    void watch(QScreen* screen);
    QTimer settling_;
};

}  // namespace tuck
