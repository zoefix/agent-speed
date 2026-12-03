#include <gtest/gtest.h>

#include <deque>

#include "strings.hpp"
#include "system/system_usage_preview.hpp"
#include "system/system_usage_service.hpp"

// DESIGN 15 Dashboard and METRICS 12.1 as the dashboard gets them: on-demand reads, the words in every state.
namespace {

namespace su = agentspeed::system_usage;

constexpr std::uint64_t kTotal = std::uint64_t{32} << 30;

su::CpuTicks ticks(std::uint64_t busy, std::uint64_t idle) {
    su::CpuTicks t;
    t.fields[0] = busy;
    t.fields[3] = idle;
    t.count = 10;
    return t;
}

struct Script {
    std::deque<std::optional<su::CpuTicks>> cpu;
    std::deque<std::optional<su::Memory>> memory;
    int reads = 0;
};

struct ScriptedReader : su::Reader {
    explicit ScriptedReader(Script& source) : script(source) {}
    Script& script;
    std::optional<su::CpuTicks> cpuTicks() override {
        ++script.reads;
        if (script.cpu.empty()) return std::nullopt;
        auto next = script.cpu.front();
        script.cpu.pop_front();
        return next;
    }
    std::optional<su::Memory> memory() override {
        if (script.memory.empty()) return std::nullopt;
        auto next = script.memory.front();
        script.memory.pop_front();
        return next;
    }
    std::optional<int> logicalProcessors() override { return 16; }
};

struct Fixture {
    Strings strings;
    Script script;
    std::int64_t now = 1'000'000;
    SystemUsageService service;
    Fixture()
        : service(strings, std::make_unique<ScriptedReader>(script), [this] { return now; }) {
        strings.setChoice(QStringLiteral("zh-Hant"));
    }
};

}  // namespace

// Nothing is read until the dashboard opens; it reads at once (memory shows, CPU from the second read); closing drops
// everything.
TEST(SystemUsageDashboard, ReadsOnlyWhileActive) {
    Fixture f;
    f.script.cpu = {ticks(0, 0), ticks(14, 86)};
    f.script.memory = {su::memory(kTotal / 100 * 52, kTotal), su::memory(kTotal / 100 * 52, kTotal)};
    EXPECT_EQ(f.script.reads, 0);
    EXPECT_EQ(f.service.cpuText(), QStringLiteral("–"));
    EXPECT_EQ(f.service.amountText(), QStringLiteral("–"));
    f.service.setActive(true);
    EXPECT_TRUE(f.service.active());
    EXPECT_EQ(f.script.reads, 1);
    EXPECT_EQ(f.service.cpu(), -1);
    EXPECT_EQ(f.service.memory(), 52);
    EXPECT_EQ(f.service.memoryText(), QStringLiteral("52%"));
    EXPECT_EQ(f.service.amountText(), QStringLiteral("16.6 / 32.0 GB"));
    EXPECT_EQ(f.service.logicalText(), QStringLiteral("16 個邏輯處理器"));
    EXPECT_EQ(f.service.cpuSpoken(), QStringLiteral("CPU 未知"));
    f.now += 1000;
    f.service.tick();
    EXPECT_EQ(f.service.cpu(), 14);
    EXPECT_EQ(f.service.cpuSpoken(), QStringLiteral("CPU 使用率 14%，16 個邏輯處理器"));
    EXPECT_EQ(f.service.memorySpoken(), QStringLiteral("記憶體使用率 52%，已用 16.6 GB，共 32.0 GB"));
    EXPECT_EQ(f.service.cpuChartSpoken(), QStringLiteral("過去一分鐘的 CPU 使用率：最高 14%，平均 14%"));
    const auto samples = f.service.samples();
    ASSERT_EQ(samples.size(), 2);
    EXPECT_EQ(samples[0].toList()[1].toInt(), -1);
    EXPECT_EQ(samples[1].toList()[1].toInt(), 14);
    EXPECT_EQ(samples[1].toList()[0].toDouble(), 1'001'000.0);
    f.service.setActive(false);
    EXPECT_FALSE(f.service.active());
    EXPECT_TRUE(f.service.samples().isEmpty());
    EXPECT_EQ(f.service.memory(), -1);
    EXPECT_EQ(f.service.memorySpoken(), QStringLiteral("記憶體 未知"));
    EXPECT_EQ(f.service.cpuChartSpoken(), QStringLiteral("過去一分鐘的 CPU 使用率：最高 未知，平均 未知"));
}

// A failed read is unknown for that second, never 0.
TEST(SystemUsageDashboard, FailedReadIsADash) {
    Fixture f;
    f.script.cpu = {ticks(0, 0)};
    f.service.setActive(true);
    EXPECT_EQ(f.service.memoryText(), QStringLiteral("–"));
    EXPECT_EQ(f.service.amountText(), QStringLiteral("–"));
    f.now += 1000;
    f.service.tick();
    EXPECT_EQ(f.service.cpuText(), QStringLiteral("–"));
    EXPECT_EQ(f.service.samples().size(), 2);
}

// The words follow the language.
TEST(SystemUsageDashboard, WordsFollowTheLanguage) {
    Fixture f;
    f.script.cpu = {ticks(0, 0), ticks(5, 95)};
    f.script.memory = {su::memory(kTotal / 2, kTotal), su::memory(kTotal / 2, kTotal)};
    f.service.setActive(true);
    f.now += 1000;
    f.service.tick();
    f.strings.setChoice(QStringLiteral("en"));
    EXPECT_EQ(f.service.cpuSpoken(), QStringLiteral("CPU 5%, 16 logical processors"));
    EXPECT_EQ(f.service.memorySpoken(), QStringLiteral("memory 50%, 16.0 GB of 32.0 GB in use"));
    EXPECT_EQ(f.service.logicalText(), QStringLiteral("16 logical processors"));
}

// The screenshot aid shows a fixed minute and never reads.
TEST(SystemUsageDashboard, PreviewNeverReads) {
    Fixture f;
    f.service.showPreview(system_usage_preview::scenario(QStringLiteral("busy"), 1'700'000'000'500), 0.5);
    f.service.setActive(true);
    EXPECT_EQ(f.script.reads, 0);
    EXPECT_EQ(f.service.samples().size(), 61);
    EXPECT_EQ(f.service.samples().back().toList()[0].toDouble(), 1'700'000'000'000.0);
    EXPECT_EQ(f.service.previewPointer(), 0.5);
    const auto failed = system_usage_preview::scenario(QStringLiteral("failed"), 0);
    EXPECT_FALSE(failed.history[51].cpu.has_value());
    EXPECT_FALSE(failed.history[51].memory.has_value());
    const auto saturated = system_usage_preview::scenario(QStringLiteral("saturated"), 0);
    EXPECT_GE(*saturated.cpu, 90);
    EXPECT_GE(saturated.memory->percent, 90);
}
