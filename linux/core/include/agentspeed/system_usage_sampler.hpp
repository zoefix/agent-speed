#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/system_usage.hpp"

// METRICS 12.1 without the timer: the reads, the 60 s history, the gap and failure rules.
namespace agentspeed::system_usage {

// One read of the history; nullopt is an unknown value, a break in the chart's line.
struct Sample {
    std::int64_t timeMs = 0;
    std::optional<int> cpu;
    std::optional<int> memory;
    bool operator==(const Sample&) const = default;
};

// What the dashboard shows: the latest read and the samples of the last 60 s, oldest first.
struct Snapshot {
    std::optional<int> cpu;
    std::optional<Memory> memory;
    std::optional<int> logicalProcessors;  // nullopt before the first read
    std::vector<Sample> history;
    bool operator==(const Snapshot&) const = default;
};

// The kernel's machine-wide counters; nullopt is a failed read.
class Reader {
public:
    virtual ~Reader() = default;
    virtual std::optional<CpuTicks> cpuTicks() = 0;
    virtual std::optional<Memory> memory() = 0;
    virtual std::optional<int> logicalProcessors() = 0;
};

// `/proc/stat`, `/proc/meminfo` (under `root`) and `sysconf(_SC_NPROCESSORS_ONLN)`.
class ProcReader final : public Reader {
public:
    explicit ProcReader(std::string root = "/proc") : root_(std::move(root)) {}
    std::optional<CpuTicks> cpuTicks() override;
    std::optional<Memory> memory() override;
    std::optional<int> logicalProcessors() override;

private:
    std::string root_;
};

// The first read is the CPU baseline, each later one the busy share since the previous good read; a read more than
// 3 s after the previous one (sleep, a suspended process) or before it starts over; a failed read is unknown for that
// second and keeps the baseline; the history keeps the last 60 s.
class Sampler {
public:
    static constexpr std::int64_t kWindowMs = 60'000;
    static constexpr std::int64_t kMaxGapMs = 3'000;

    const Snapshot& read(Reader& reader, std::int64_t nowMs);
    // Stopped: everything is dropped, so the next start begins empty.
    void reset() { *this = Sampler(); }
    const Snapshot& snapshot() const { return snapshot_; }

private:
    Snapshot snapshot_;
    std::optional<CpuTicks> baseline_;
    std::optional<std::int64_t> lastRead_;
};

// The window's peak and average (rounded half-up) of the known values, for the charts' spoken labels.
struct Summary {
    int peak = 0;
    int average = 0;
};
std::optional<Summary> summarize(const std::vector<std::optional<int>>& values);

}  // namespace agentspeed::system_usage
