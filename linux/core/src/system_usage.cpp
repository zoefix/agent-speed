#include "agentspeed/system_usage.hpp"

#include <algorithm>
#include <charconv>
#include <vector>

namespace agentspeed::system_usage {

namespace {

constexpr std::uint64_t kGibibyte = std::uint64_t{1} << 30;

bool isSpace(char c) { return c == ' ' || c == '\t' || c == '\r' || c == '\f' || c == '\v'; }

std::vector<std::string_view> words(std::string_view line) {
    std::vector<std::string_view> out;
    std::size_t i = 0;
    while (i < line.size()) {
        while (i < line.size() && isSpace(line[i])) ++i;
        const auto start = i;
        while (i < line.size() && !isSpace(line[i])) ++i;
        if (i > start) out.push_back(line.substr(start, i - start));
    }
    return out;
}

std::optional<std::uint64_t> number(std::string_view word) {
    std::uint64_t value = 0;
    const auto* end = word.data() + word.size();
    const auto [ptr, ec] = std::from_chars(word.data(), end, value);
    if (ec != std::errc() || ptr != end) return std::nullopt;
    return value;
}

// `bytes ÷ 2^30 × scale`, rounded half-up without losing a byte.
std::uint64_t scaledGibibytes(std::uint64_t bytes, std::uint64_t scale) {
    const std::uint64_t whole = bytes / kGibibyte, rest = bytes % kGibibyte;
    return whole * scale + (rest * scale * 2 + kGibibyte) / (kGibibyte * 2);
}

}  // namespace

std::uint64_t CpuTicks::idle() const { return fields[3] + fields[4]; }

std::uint64_t CpuTicks::total() const {
    std::uint64_t sum = 0;
    for (std::size_t i = 0; i < 8; ++i) sum += fields[i];
    return sum;
}

std::optional<CpuTicks> parseCpuLine(std::string_view text) {
    const auto line = text.substr(0, text.find('\n'));
    const auto parts = words(line);
    if (parts.size() < 5 || parts[0] != "cpu") return std::nullopt;
    CpuTicks ticks;
    for (std::size_t i = 1; i < parts.size(); ++i) {
        const auto value = number(parts[i]);
        if (!value) return std::nullopt;
        if (i - 1 < CpuTicks::kFields) ticks.fields[i - 1] = *value;
    }
    ticks.count = std::min(parts.size() - 1, CpuTicks::kFields);
    return ticks;
}

std::optional<int> cpuPercent(const CpuTicks& previous, const CpuTicks& current) {
    const auto shared = std::min(previous.count, current.count);
    for (std::size_t i = 0; i < shared; ++i) {
        if (current.fields[i] < previous.fields[i]) return std::nullopt;
    }
    if (current.total() <= previous.total()) return std::nullopt;
    const auto total = current.total() - previous.total();
    // Idle can only shrink when the line lost fields: everything counts as busy then, as the reference does.
    const auto idle = current.idle() >= previous.idle() ? current.idle() - previous.idle() : 0;
    const auto busy = current.idle() >= previous.idle() ? (total > idle ? total - idle : 0) : total;
    return percent(busy, total);
}

std::optional<int> percent(std::uint64_t part, std::uint64_t whole) {
    if (whole == 0) return std::nullopt;
    if (part >= whole) return 100;
    // Room for × 200 below; only sums beyond 2^56 lose their lowest bits.
    while (whole > UINT64_MAX / 256) {
        part >>= 1;
        whole >>= 1;
    }
    return static_cast<int>((part * 200 + whole) / (whole * 2));
}

std::optional<Memory> memory(std::uint64_t used, std::uint64_t total) {
    if (total == 0 || used > total) return std::nullopt;
    return Memory{used, total, *percent(used, total)};
}

std::optional<Memory> parseMeminfo(std::string_view text) {
    std::optional<std::uint64_t> total, available;
    while (!text.empty()) {
        const auto end = text.find('\n');
        const auto line = text.substr(0, end);
        text = end == std::string_view::npos ? std::string_view() : text.substr(end + 1);
        const auto colon = line.find(':');
        if (colon == std::string_view::npos) continue;
        auto name = line.substr(0, colon);
        while (!name.empty() && isSpace(name.front())) name.remove_prefix(1);
        while (!name.empty() && isSpace(name.back())) name.remove_suffix(1);
        if (name != "MemTotal" && name != "MemAvailable") continue;
        const auto parts = words(line.substr(colon + 1));
        if (parts.empty()) continue;
        auto value = number(parts[0]);
        if (!value) continue;
        if (parts.size() > 1 && parts[1] == "kB") {
            if (*value > UINT64_MAX / 1024) continue;
            *value *= 1024;
        }
        (name == "MemTotal" ? total : available) = value;
    }
    if (!total || !available || *available > *total) return std::nullopt;
    return memory(*total - *available, *total);
}

std::string formatPercent(std::optional<int> value) {
    return value ? std::to_string(*value) + "%" : std::string(kDash);
}

std::string formatGigabytes(std::uint64_t bytes) {
    const auto tenths = scaledGibibytes(bytes, 10);
    if (tenths >= 1000) return std::to_string(scaledGibibytes(bytes, 1));
    return std::to_string(tenths / 10) + "." + std::to_string(tenths % 10);
}

std::string formatAmount(const Memory& memory) {
    return formatGigabytes(memory.usedBytes) + " / " + formatGigabytes(memory.totalBytes) + " GB";
}

}  // namespace agentspeed::system_usage
