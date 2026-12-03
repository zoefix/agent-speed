#include <gtest/gtest.h>
#include <unistd.h>

#include <deque>
#include <filesystem>
#include <fstream>

#include "agentspeed/system_usage.hpp"
#include "agentspeed/system_usage_sampler.hpp"
#include "fixture_support.hpp"

using namespace agentspeed::system_usage;

namespace {

fixtures::JsonFile cases() { return fixtures::JsonFile(fixtures::fixtureDir() / "system-usage-cases.json"); }

std::uint64_t u64(const agentspeed::json::Value& v) { return std::stoull(std::string(v.raw())); }

std::optional<int> parsedCpu(const std::string& previous, const std::string& current) {
    const auto a = parseCpuLine(previous), b = parseCpuLine(current);
    if (!a || !b) return std::nullopt;
    return cpuPercent(*a, *b);
}

CpuTicks ticks(std::uint64_t busy, std::uint64_t idle) {
    CpuTicks t;
    t.fields[0] = busy;
    t.fields[3] = idle;
    t.count = 10;
    return t;
}

// Reads what the test queues; an empty queue is a failed read.
struct FakeReader : Reader {
    std::deque<std::optional<CpuTicks>> cpu;
    std::deque<std::optional<Memory>> mem;
    std::optional<int> processors = 16;
    int processorReads = 0;

    std::optional<CpuTicks> cpuTicks() override {
        if (cpu.empty()) return std::nullopt;
        auto next = cpu.front();
        cpu.pop_front();
        return next;
    }
    std::optional<Memory> memory() override {
        if (mem.empty()) return std::nullopt;
        auto next = mem.front();
        mem.pop_front();
        return next;
    }
    std::optional<int> logicalProcessors() override {
        ++processorReads;
        return processors;
    }
};

// Memory of a 32 GB computer at about this percent.
Memory usage(int percent) {
    const std::uint64_t total = std::uint64_t{32} << 30;
    return *memory(total / 100 * static_cast<std::uint64_t>(percent), total);
}

}  // namespace

// METRICS 12.2: the fixture's Linux CPU cases through the `/proc/stat` parser.
TEST(SystemUsage, LinuxCpuCases) {
    const auto file = cases();
    ASSERT_TRUE(file.ok);
    int count = 0;
    for (const auto& c : file.root()["cpu"].elements()) {
        if (!c["platform"].equals("linux")) continue;
        ++count;
        SCOPED_TRACE(*c["name"].string());
        const auto got = parsedCpu(*c["previous"].string(), *c["current"].string());
        if (c["expected"].isNull()) {
            EXPECT_FALSE(got.has_value());
        } else {
            ASSERT_TRUE(got.has_value());
            EXPECT_EQ(*got, *c["expected"].truncated());
        }
    }
    EXPECT_EQ(count, 10);
}

// METRICS 12.3: the fixture's Linux memory cases through the `/proc/meminfo` parser.
TEST(SystemUsage, LinuxMemoryCases) {
    const auto file = cases();
    ASSERT_TRUE(file.ok);
    int count = 0;
    for (const auto& c : file.root()["memory"].elements()) {
        if (!c["platform"].equals("linux")) continue;
        ++count;
        SCOPED_TRACE(*c["name"].string());
        const auto got = parseMeminfo(*c["meminfo"].string());
        const auto want = c["expected"];
        if (want.isNull()) {
            EXPECT_FALSE(got.has_value());
            continue;
        }
        ASSERT_TRUE(got.has_value());
        EXPECT_EQ(got->usedBytes, u64(want["usedBytes"]));
        EXPECT_EQ(got->totalBytes, u64(want["totalBytes"]));
        EXPECT_EQ(got->percent, *want["percent"].truncated());
    }
    EXPECT_EQ(count, 2);
}

// METRICS 12.4: every format case.
TEST(SystemUsage, FormatCases) {
    const auto file = cases();
    ASSERT_TRUE(file.ok);
    int count = 0;
    for (const auto& c : file.root()["format"].elements()) {
        ++count;
        SCOPED_TRACE(*c["name"].string());
        std::string got;
        if (c["kind"].equals("percent")) {
            got = formatPercent(c["percent"].isNull() ? std::nullopt : std::optional<int>(*c["percent"].truncated()));
        } else {
            got = formatAmount(Memory{u64(c["usedBytes"]), u64(c["totalBytes"]), 0});
        }
        EXPECT_EQ(got, *c["expected"].string());
    }
    EXPECT_EQ(count, 11);
}

TEST(SystemUsage, CpuLineIsTheFirstLineOfProcStat) {
    const auto t = parseCpuLine("cpu  10 1 5 80 4 0 0 0 0 0\ncpu0 5 0 2 40 2 0 0 0 0 0\nintr 1\n");
    ASSERT_TRUE(t.has_value());
    EXPECT_EQ(t->count, 10u);
    EXPECT_EQ(t->idle(), 84u);
    EXPECT_EQ(t->total(), 100u);
    EXPECT_FALSE(parseCpuLine("cpu  10 1 x 80").has_value());
    EXPECT_FALSE(parseCpuLine("cpu  10 1 -5 80").has_value());
    EXPECT_FALSE(parseCpuLine("cpu  10 1 5").has_value());
    EXPECT_FALSE(parseCpuLine("").has_value());
}

TEST(SystemUsage, MeminfoNeedsBothFieldsAndAvailableWithinTotal) {
    EXPECT_FALSE(parseMeminfo("MemAvailable: 100 kB\n").has_value());
    EXPECT_FALSE(parseMeminfo("MemTotal: 100 kB\nMemAvailable: 200 kB\n").has_value());
    EXPECT_FALSE(parseMeminfo("MemTotal: 0 kB\nMemAvailable: 0 kB\n").has_value());
    const auto m = parseMeminfo("MemTotal: 4 kB\nMemAvailable: 1 kB");
    ASSERT_TRUE(m.has_value());
    EXPECT_EQ(m->usedBytes, 3072u);
    EXPECT_EQ(m->percent, 75);
}

TEST(SystemUsage, PercentClampsAndRoundsHalfUp) {
    EXPECT_FALSE(percent(1, 0).has_value());
    EXPECT_EQ(percent(0, 10), 0);
    EXPECT_EQ(percent(1, 8), 13);
    EXPECT_EQ(percent(5, 4), 100);
    EXPECT_EQ(percent(UINT64_MAX / 2, UINT64_MAX), 50);
}

// METRICS 12.1: the first read is the CPU baseline, memory shows at once.
TEST(SystemUsageSampler, FirstReadIsTheBaseline) {
    FakeReader reader;
    reader.cpu = {ticks(100, 900), ticks(150, 950)};
    reader.mem = {usage(52), usage(53)};
    Sampler sampler;
    const auto first = sampler.read(reader, 10'000);
    EXPECT_FALSE(first.cpu.has_value());
    ASSERT_TRUE(first.memory.has_value());
    EXPECT_EQ(first.memory->percent, 52);
    EXPECT_EQ(first.logicalProcessors, 16);
    ASSERT_EQ(first.history.size(), 1u);
    EXPECT_EQ(first.history[0], (Sample{10'000, std::nullopt, 52}));
    const auto second = sampler.read(reader, 11'000);
    EXPECT_EQ(second.cpu, 50);
    EXPECT_EQ(second.history.back(), (Sample{11'000, 50, 53}));
    EXPECT_EQ(reader.processorReads, 1);
}

// A failed read is unknown for that second and keeps the previous good read as the baseline.
TEST(SystemUsageSampler, FailedReadIsUnknownAndKeepsTheBaseline) {
    FakeReader reader;
    reader.cpu = {ticks(0, 0), std::nullopt, ticks(30, 70)};
    reader.mem = {usage(40), std::nullopt, usage(41)};
    Sampler sampler;
    sampler.read(reader, 0);
    const auto failed = sampler.read(reader, 1'000);
    EXPECT_FALSE(failed.cpu.has_value());
    EXPECT_FALSE(failed.memory.has_value());
    EXPECT_EQ(failed.history.back(), (Sample{1'000, std::nullopt, std::nullopt}));
    const auto next = sampler.read(reader, 2'000);
    EXPECT_EQ(next.cpu, 30);
    EXPECT_EQ(next.memory->percent, 41);
    EXPECT_EQ(next.history.size(), 3u);
}

// A counter that went backwards is unknown; the read is the next baseline.
TEST(SystemUsageSampler, CounterGoingBackIsUnknown) {
    FakeReader reader;
    reader.cpu = {ticks(100, 100), ticks(90, 200), ticks(100, 290)};
    reader.mem = {usage(10), usage(10), usage(10)};
    Sampler sampler;
    sampler.read(reader, 0);
    EXPECT_FALSE(sampler.read(reader, 1'000).cpu.has_value());
    EXPECT_EQ(sampler.read(reader, 2'000).cpu, 10);
}

// A read more than 3 s after the previous one, or before it, starts over: no history, a new CPU baseline.
TEST(SystemUsageSampler, GapStartsOver) {
    FakeReader reader;
    for (int i = 0; i < 6; ++i) {
        reader.cpu.push_back(ticks(i * 50, i * 50));
        reader.mem.push_back(usage(20 + i));
    }
    Sampler sampler;
    sampler.read(reader, 0);
    EXPECT_EQ(sampler.read(reader, 3'000).cpu, 50);  // exactly 3 s is no gap
    EXPECT_EQ(sampler.snapshot().history.size(), 2u);
    const auto after = sampler.read(reader, 6'001);
    EXPECT_FALSE(after.cpu.has_value());
    ASSERT_EQ(after.history.size(), 1u);
    EXPECT_EQ(after.history[0].memory, 22);
    EXPECT_EQ(sampler.read(reader, 7'000).cpu, 50);
    const auto back = sampler.read(reader, 5'000);
    EXPECT_FALSE(back.cpu.has_value());
    EXPECT_EQ(back.history.size(), 1u);
}

// The history keeps the last 60 s.
TEST(SystemUsageSampler, HistoryKeepsTheLastMinute) {
    FakeReader reader;
    Sampler sampler;
    for (int i = 0; i <= 90; ++i) {
        reader.cpu.push_back(ticks(i * 10, i * 90));
        reader.mem.push_back(usage(30));
        sampler.read(reader, 1'000'000 + i * 1'000);
    }
    const auto& history = sampler.snapshot().history;
    ASSERT_EQ(history.size(), 61u);
    EXPECT_EQ(history.front().timeMs, 1'030'000);
    EXPECT_EQ(history.back().timeMs, 1'090'000);
    EXPECT_EQ(history.back().cpu, 10);
}

// Stopped: everything is dropped; the next start reads a new baseline and the processors again.
TEST(SystemUsageSampler, ResetDropsEverything) {
    FakeReader reader;
    reader.cpu = {ticks(0, 0), ticks(10, 10), ticks(20, 20)};
    reader.mem = {usage(10), usage(10), usage(10)};
    Sampler sampler;
    sampler.read(reader, 0);
    sampler.read(reader, 1'000);
    sampler.reset();
    EXPECT_EQ(sampler.snapshot(), Snapshot{});
    const auto restarted = sampler.read(reader, 2'000);
    EXPECT_FALSE(restarted.cpu.has_value());
    EXPECT_EQ(restarted.history.size(), 1u);
    EXPECT_EQ(reader.processorReads, 2);
}

TEST(SystemUsageSampler, SummaryOfKnownValues) {
    EXPECT_FALSE(summarize({}).has_value());
    EXPECT_FALSE(summarize({std::nullopt, std::nullopt}).has_value());
    const auto s = summarize({std::nullopt, 10, 46, std::nullopt, 15});
    ASSERT_TRUE(s.has_value());
    EXPECT_EQ(s->peak, 46);
    EXPECT_EQ(s->average, 24);  // 23.67
    EXPECT_EQ(summarize({1, 2})->average, 2);  // 1.5 rounds up
}

// The reader over a `/proc`-shaped folder; a missing file is a failed read.
TEST(SystemUsageSampler, ProcReaderReadsTheFiles) {
    const auto root = std::filesystem::temp_directory_path() / ("agentspeed-proc-" + std::to_string(::getpid()));
    std::filesystem::create_directories(root);
    ProcReader missing(root.string());
    EXPECT_FALSE(missing.cpuTicks().has_value());
    EXPECT_FALSE(missing.memory().has_value());
    std::ofstream(root / "stat") << "cpu  60 0 20 900 20 0 0 0 0 0\ncpu0 30 0 10 450 10 0 0 0 0 0\n";
    std::ofstream(root / "meminfo") << "MemTotal:       16384 kB\nMemFree:  100 kB\nMemAvailable:    4096 kB\n";
    ProcReader reader(root.string());
    const auto cpu = reader.cpuTicks();
    ASSERT_TRUE(cpu.has_value());
    EXPECT_EQ(cpu->total(), 1000u);
    const auto mem = reader.memory();
    ASSERT_TRUE(mem.has_value());
    EXPECT_EQ(mem->percent, 75);
    EXPECT_GT(reader.logicalProcessors().value_or(0), 0);
    std::filesystem::remove_all(root);
}

// This computer's own counters read and sample (Linux only).
TEST(SystemUsageSampler, RealProcReads) {
    ProcReader reader;
    ASSERT_TRUE(reader.cpuTicks().has_value());
    const auto mem = reader.memory();
    ASSERT_TRUE(mem.has_value());
    EXPECT_GT(mem->totalBytes, 0u);
    EXPECT_LE(mem->usedBytes, mem->totalBytes);
}
