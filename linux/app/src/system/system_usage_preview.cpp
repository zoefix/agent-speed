#include "system/system_usage_preview.hpp"

#include <QDateTime>
#include <algorithm>
#include <cmath>

#include "system/system_usage_service.hpp"

namespace su = agentspeed::system_usage;

namespace system_usage_preview {

namespace {

constexpr std::uint64_t kTotal = std::uint64_t{32} << 30;
constexpr int kProcessors = 16;

double smoothstep(double from, double to, double t) {
    const double x = std::clamp((t - from) / (to - from), 0.0, 1.0);
    return x * x * (3 - 2 * x);
}

int percentOf(double value) { return std::clamp(static_cast<int>(std::lround(value)), 0, 100); }

su::Memory memoryAt(int percent) { return *su::memory(kTotal / 100 * static_cast<std::uint64_t>(percent), kTotal); }

template <typename Values>
su::Snapshot minute(std::int64_t nowMs, int count, Values values) {
    su::Snapshot snapshot;
    const std::int64_t end = nowMs / 1000 * 1000;
    for (int i = 0; i < count; ++i) {
        const auto [cpu, memory] = values(i, static_cast<double>(i));
        snapshot.history.push_back({end - (count - 1 - i) * 1000, cpu, memory});
    }
    const auto& last = snapshot.history.back();
    snapshot.cpu = last.cpu;
    if (last.memory) snapshot.memory = memoryAt(*last.memory);
    snapshot.logicalProcessors = kProcessors;
    return snapshot;
}

using Pair = std::pair<std::optional<int>, std::optional<int>>;

su::Snapshot busy(std::int64_t nowMs, bool failing) {
    return minute(nowMs, 61, [failing](int i, double t) -> Pair {
        const double build = 66 * smoothstep(18, 23, t) * (1 - smoothstep(40, 45, t));
        const double wobble = 4 * std::sin(t / 1.7) + 3 * std::sin(t / 4.3 + 1) + (i % 9 == 4 ? 14 : 0);
        const int memory = percentOf(51 + 6 * smoothstep(22, 42, t) - 2 * smoothstep(46, 58, t) + std::sin(t / 3) * 0.6);
        if (failing && i == 51) return {std::nullopt, std::nullopt};
        return {i == 0 ? std::nullopt : std::optional<int>(percentOf(11 + build + wobble)), memory};
    });
}

}  // namespace

su::Snapshot scenario(const QString& name, std::int64_t nowMs) {
    if (name == QLatin1String("busy")) return busy(nowMs, false);
    if (name == QLatin1String("failed")) return busy(nowMs, true);
    if (name == QLatin1String("started")) {
        return minute(nowMs, 12, [](int i, double t) -> Pair {
            return {i == 0 ? std::nullopt : std::optional<int>(percentOf(14 + 6 * std::sin(t / 1.3))), 52 + (i > 7 ? 1 : 0)};
        });
    }
    if (name == QLatin1String("saturated")) {
        return minute(nowMs, 61, [](int i, double t) -> Pair {
            const int cpu = percentOf(62 + 34 * smoothstep(8, 20, t) + 3 * std::sin(t / 2.1));
            return {i == 0 ? std::nullopt : std::optional<int>(cpu), percentOf(88 + 5 * smoothstep(10, 50, t))};
        });
    }
    return {};
}

void applyFromEnvironment(SystemUsageService& service) {
    const auto name = qEnvironmentVariable("AGENT_SPEED_SYSTEM_PREVIEW");
    if (name.isEmpty()) return;
    bool ok = false;
    const double pointer = qEnvironmentVariable("AGENT_SPEED_SYSTEM_POINTER").toDouble(&ok);
    service.showPreview(scenario(name, QDateTime::currentMSecsSinceEpoch()), ok ? std::clamp(pointer, 0.0, 1.0) : -1);
}

}  // namespace system_usage_preview
