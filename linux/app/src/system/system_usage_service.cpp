#include "system/system_usage_service.hpp"

#include <QDateTime>

#include "strings.hpp"

namespace su = agentspeed::system_usage;

namespace {

QString text(const std::string& value) { return QString::fromStdString(value); }

}  // namespace

SystemUsageService::SystemUsageService(const Strings& strings, std::unique_ptr<su::Reader> reader, Clock clock, QObject* parent)
    : QObject(parent),
      strings_(strings),
      reader_(reader ? std::move(reader) : std::make_unique<su::ProcReader>()),
      clock_(clock ? std::move(clock) : Clock([] { return QDateTime::currentMSecsSinceEpoch(); })) {
    timer_.setInterval(1000);
    connect(&timer_, &QTimer::timeout, this, &SystemUsageService::tick);
    connect(&strings, &Strings::changed, this, &SystemUsageService::changed);
}

void SystemUsageService::setActive(bool active) {
    if (preview_ || active == active_) return;
    active_ = active;
    if (active) {
        timer_.start();
        tick();
        return;
    }
    timer_.stop();
    sampler_.reset();
    publish({});
}

void SystemUsageService::showPreview(su::Snapshot snapshot, double pointer) {
    preview_ = true;
    timer_.stop();
    previewPointer_ = pointer;
    publish(snapshot);
}

void SystemUsageService::tick() {
    if (preview_) return;
    publish(sampler_.read(*reader_, clock_()));
}

void SystemUsageService::publish(const su::Snapshot& snapshot) {
    if (snapshot == shown_) return;
    shown_ = snapshot;
    samples_.clear();
    samples_.reserve(static_cast<qsizetype>(shown_.history.size()));
    for (const auto& sample : shown_.history) {
        samples_.append(QVariant(QVariantList{static_cast<double>(sample.timeMs), sample.cpu.value_or(-1), sample.memory.value_or(-1)}));
    }
    emit changed();
}

QString SystemUsageService::cpuText() const { return text(su::formatPercent(shown_.cpu)); }

QString SystemUsageService::memoryText() const {
    return text(su::formatPercent(shown_.memory ? std::optional<int>(shown_.memory->percent) : std::nullopt));
}

QString SystemUsageService::logicalText() const {
    if (!shown_.logicalProcessors) return text(std::string(su::kDash));
    return strings_.fmt(QStringLiteral("system.cpu.logical"), {*shown_.logicalProcessors});
}

QString SystemUsageService::amountText() const {
    if (!shown_.memory) return text(std::string(su::kDash));
    return strings_.fmt(QStringLiteral("system.memory.amount"),
                        {text(su::formatGigabytes(shown_.memory->usedBytes)), text(su::formatGigabytes(shown_.memory->totalBytes))});
}

QString SystemUsageService::spoken(std::optional<int> percent) const {
    return percent ? text(su::formatPercent(percent)) : strings_.t(QStringLiteral("system.unknown"));
}

QString SystemUsageService::cpuSpoken() const {
    if (!shown_.cpu || !shown_.logicalProcessors) {
        return strings_.t(QStringLiteral("system.cpu")) + QLatin1Char(' ') + spoken(shown_.cpu);
    }
    return strings_.fmt(QStringLiteral("a11y.system.cpu"), {spoken(shown_.cpu), *shown_.logicalProcessors});
}

QString SystemUsageService::memorySpoken() const {
    if (!shown_.memory) return strings_.t(QStringLiteral("system.memory")) + QLatin1Char(' ') + spoken(std::nullopt);
    return strings_.fmt(QStringLiteral("a11y.system.memory"),
                        {spoken(shown_.memory->percent), text(su::formatGigabytes(shown_.memory->usedBytes)),
                         text(su::formatGigabytes(shown_.memory->totalBytes))});
}

QString SystemUsageService::chartSpoken(const QString& key, bool memorySeries) const {
    std::vector<std::optional<int>> values;
    values.reserve(shown_.history.size());
    for (const auto& sample : shown_.history) values.push_back(memorySeries ? sample.memory : sample.cpu);
    const auto summary = su::summarize(values);
    return strings_.fmt(key, {spoken(summary ? std::optional<int>(summary->peak) : std::nullopt),
                              spoken(summary ? std::optional<int>(summary->average) : std::nullopt)});
}

QString SystemUsageService::cpuChartSpoken() const { return chartSpoken(QStringLiteral("system.a11y.cpuChart"), false); }

QString SystemUsageService::memoryChartSpoken() const { return chartSpoken(QStringLiteral("system.a11y.memoryChart"), true); }
