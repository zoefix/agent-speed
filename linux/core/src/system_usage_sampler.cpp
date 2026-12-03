#include "agentspeed/system_usage_sampler.hpp"

#include <unistd.h>

#include <algorithm>
#include <fstream>
#include <sstream>

namespace agentspeed::system_usage {

namespace {

std::optional<std::string> readFile(const std::string& path, bool firstLine) {
    std::ifstream in(path, std::ios::binary);
    if (!in) return std::nullopt;
    std::string text;
    if (firstLine) {
        if (!std::getline(in, text)) return std::nullopt;
        return text;
    }
    std::stringstream buffer;
    buffer << in.rdbuf();
    return buffer.str();
}

}  // namespace

std::optional<CpuTicks> ProcReader::cpuTicks() {
    const auto text = readFile(root_ + "/stat", true);
    return text ? parseCpuLine(*text) : std::nullopt;
}

std::optional<Memory> ProcReader::memory() {
    const auto text = readFile(root_ + "/meminfo", false);
    return text ? parseMeminfo(*text) : std::nullopt;
}

std::optional<int> ProcReader::logicalProcessors() {
    const long count = ::sysconf(_SC_NPROCESSORS_ONLN);
    return count > 0 ? std::optional<int>(static_cast<int>(count)) : std::nullopt;
}

const Snapshot& Sampler::read(Reader& reader, std::int64_t nowMs) {
    if (lastRead_ && (nowMs < *lastRead_ || nowMs - *lastRead_ > kMaxGapMs)) {
        baseline_.reset();
        snapshot_.history.clear();
    }
    lastRead_ = nowMs;
    std::optional<int> cpu;
    if (const auto ticks = reader.cpuTicks()) {
        if (baseline_) cpu = cpuPercent(*baseline_, *ticks);
        baseline_ = ticks;
    }
    snapshot_.cpu = cpu;
    snapshot_.memory = reader.memory();
    if (!snapshot_.logicalProcessors) snapshot_.logicalProcessors = reader.logicalProcessors();
    auto& history = snapshot_.history;
    history.push_back({nowMs, cpu, snapshot_.memory ? std::optional<int>(snapshot_.memory->percent) : std::nullopt});
    const auto start = nowMs - kWindowMs;
    history.erase(history.begin(),
                  std::find_if(history.begin(), history.end(), [start](const Sample& s) { return s.timeMs >= start; }));
    return snapshot_;
}

std::optional<Summary> summarize(const std::vector<std::optional<int>>& values) {
    std::int64_t sum = 0, count = 0;
    int peak = 0;
    for (const auto& value : values) {
        if (!value) continue;
        peak = count == 0 ? *value : std::max(peak, *value);
        sum += *value;
        ++count;
    }
    if (count == 0) return std::nullopt;
    return Summary{peak, static_cast<int>((sum * 2 + count) / (count * 2))};
}

}  // namespace agentspeed::system_usage
