#pragma once

#include <array>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

// This computer's CPU load and physical memory in use (METRICS 12, spec/tools/system_usage.py): the Linux counters,
// the percents and their text. Pure functions over the kernel's text; system_usage_sampler.hpp reads and samples.
namespace agentspeed::system_usage {

// The ticks of the first `/proc/stat` line, `cpu  user nice system idle iowait irq softirq steal guest guest_nice`,
// summed over all processors; a missing trailing field is 0.
struct CpuTicks {
    static constexpr std::size_t kFields = 10;
    std::array<std::uint64_t, kFields> fields{};
    std::size_t count = 0;  // the fields the line had

    // idle + iowait.
    std::uint64_t idle() const;
    // user … steal: guest and guest_nice are already inside user and nice.
    std::uint64_t total() const;
};

// The `cpu` line of `/proc/stat` text (its first line); nullopt when it is not one.
std::optional<CpuTicks> parseCpuLine(std::string_view text);

// METRICS 12.2: the busy share of the interval between two reads; nullopt when no time passed or a field went back.
std::optional<int> cpuPercent(const CpuTicks& previous, const CpuTicks& current);

// METRICS 12.3: physical memory in use and in total.
struct Memory {
    std::uint64_t usedBytes = 0;
    std::uint64_t totalBytes = 0;
    int percent = 0;
    bool operator==(const Memory&) const = default;
};

// Memory in use of `total`; nullopt for a total of 0 or more in use than installed.
std::optional<Memory> memory(std::uint64_t used, std::uint64_t total);

// `/proc/meminfo` text: used = MemTotal − MemAvailable (kB = 1024 B); nullopt without either.
std::optional<Memory> parseMeminfo(std::string_view text);

// part ÷ whole × 100, clamped to 0–100 and rounded half-up; nullopt when whole is 0.
std::optional<int> percent(std::uint64_t part, std::uint64_t whole);

// METRICS 12.4.
inline constexpr std::string_view kDash = "–";
// `14%`; unknown `–`.
std::string formatPercent(std::optional<int> value);
// Binary GB with one decimal, half-up, or a whole number once the one-decimal value reaches 100: `16.6`, `118`.
std::string formatGigabytes(std::uint64_t bytes);
// `16.6 / 31.9 GB`, used then total.
std::string formatAmount(const Memory& memory);

}  // namespace agentspeed::system_usage
