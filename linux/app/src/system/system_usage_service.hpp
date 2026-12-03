#pragma once

#include <QObject>
#include <QString>
#include <QTimer>
#include <QVariantList>
#include <cstdint>
#include <functional>
#include <memory>

#include "agentspeed/system_usage_sampler.hpp"

class Strings;

// METRICS 12.1, DESIGN 15 Dashboard: reads this computer's CPU and memory at once and then once a second while the
// dashboard is open, and gives QML the values, the last minute and their words. Stopped, nothing is read and the
// samples are dropped. Each read is two small /proc files, cheap enough for the main thread.
class SystemUsageService : public QObject {
    Q_OBJECT
    // -1 while unknown.
    Q_PROPERTY(int cpu READ cpu NOTIFY changed)
    Q_PROPERTY(int memory READ memory NOTIFY changed)
    Q_PROPERTY(QString cpuText READ cpuText NOTIFY changed)
    Q_PROPERTY(QString memoryText READ memoryText NOTIFY changed)
    Q_PROPERTY(QString logicalText READ logicalText NOTIFY changed)
    Q_PROPERTY(QString amountText READ amountText NOTIFY changed)
    // The last 60 s, oldest first: [time in ms, CPU percent, memory percent], -1 for an unknown value.
    Q_PROPERTY(QVariantList samples READ samples NOTIFY changed)
    Q_PROPERTY(QString cpuSpoken READ cpuSpoken NOTIFY changed)
    Q_PROPERTY(QString memorySpoken READ memorySpoken NOTIFY changed)
    Q_PROPERTY(QString cpuChartSpoken READ cpuChartSpoken NOTIFY changed)
    Q_PROPERTY(QString memoryChartSpoken READ memoryChartSpoken NOTIFY changed)
    // Development aid: a pointer over the charts at this fraction of their width (-1: none).
    Q_PROPERTY(double previewPointer READ previewPointer CONSTANT)

public:
    using Clock = std::function<std::int64_t()>;

    explicit SystemUsageService(const Strings& strings, std::unique_ptr<agentspeed::system_usage::Reader> reader = nullptr,
                                Clock clock = {}, QObject* parent = nullptr);

    // True while something shows the values (the dashboard is open).
    void setActive(bool active);
    bool active() const { return active_; }
    // Development aid: shows a fixed snapshot and never reads.
    void showPreview(agentspeed::system_usage::Snapshot snapshot, double pointer);
    // One read, as the timer does it.
    void tick();

    const agentspeed::system_usage::Snapshot& snapshot() const { return shown_; }
    int cpu() const { return shown_.cpu.value_or(-1); }
    int memory() const { return shown_.memory ? shown_.memory->percent : -1; }
    QString cpuText() const;
    QString memoryText() const;
    QString logicalText() const;
    QString amountText() const;
    QVariantList samples() const { return samples_; }
    QString cpuSpoken() const;
    QString memorySpoken() const;
    QString cpuChartSpoken() const;
    QString memoryChartSpoken() const;
    double previewPointer() const { return previewPointer_; }

signals:
    void changed();

private:
    void publish(const agentspeed::system_usage::Snapshot& snapshot);
    QString spoken(std::optional<int> percent) const;
    QString chartSpoken(const QString& key, bool memorySeries) const;

    const Strings& strings_;
    std::unique_ptr<agentspeed::system_usage::Reader> reader_;
    Clock clock_;
    agentspeed::system_usage::Sampler sampler_;
    agentspeed::system_usage::Snapshot shown_;
    QVariantList samples_;
    QTimer timer_;
    bool active_ = false;
    bool preview_ = false;
    double previewPointer_ = -1;
};
