#include "agentspeed/share/sample_history.hpp"

#include <algorithm>
#include <optional>
#include <string>

#include "agentspeed/price_book.hpp"
#include "agentspeed/pricing.hpp"
#include "agentspeed/share/period.hpp"

namespace agentspeed::share {

namespace {

struct SplitMix {
    std::uint64_t state;

    double unit() {
        state += 0x9E3779B97F4A7C15ULL;
        std::uint64_t z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
        z ^= z >> 31;
        return static_cast<double>(z >> 11) / static_cast<double>(1ULL << 53);
    }
};

struct Profile {
    SourceKind source;
    double base, speed;
    std::vector<std::string> models;
    std::optional<std::int64_t> recentDays;
};

struct SampleModel {
    std::string model;
    std::int64_t requests, output, measuredMs;
};

std::int64_t toInt(double value) { return static_cast<std::int64_t>(value); }

}  // namespace

std::vector<history::DailyUsage> sampleHistory(std::int64_t today, int count) {
    SplitMix generator{42};
    const std::vector<Profile> profiles = {
        {SourceKind::Codex, 180'000, 42, {"gpt-6.1-sol", "gpt-6.1-sol-mini"}, std::nullopt},
        {SourceKind::ClaudeCode, 140'000, 70, {"claude-opus-5-5", "claude-sonnet-5-5"}, std::nullopt},
        {SourceKind::ClaudeDesktop, 260'000, 88, {"claude-opus-5-5"}, std::nullopt},
        {SourceKind::Deepseek, 90'000, 150, {"deepseek-flash", "deepseek-pro"}, std::nullopt},
        {SourceKind::OpenCode, 60'000, 75, {"claude-opus-5-5"}, 20},
        {SourceKind::Gemini, 40'000, 120, {"gemini-3-pro"}, 0},
        {SourceKind::Omp, 70'000, 95, {"claude-opus-5-5", "gpt-5.5"}, 45},
        {SourceKind::Antigravity, 50'000, 135, {"gemini-3.1-pro", "gemini-3.1-flash"}, 30},
        {SourceKind::WorkBuddy, 55'000, 80, {"glm-5.3", "deepseek-v4-pro"}, 25},
        {SourceKind::WorkBuddyAi, 35'000, 110, {"gpt-5.5", "kimi-k3"}, 12},
    };
    const auto prices = pricing::PriceBook::bundled();
    std::vector<history::DailyUsage> result;
    for (std::int64_t offset = count - 1; offset >= 0; --offset) {
        const std::int64_t date = today - offset;
        const int day = weekday(date);
        const bool weekend = day == 1 || day == 7;
        for (const auto& profile : profiles) {
            if (profile.recentDays && offset > *profile.recentDays) continue;
            if (generator.unit() < (weekend ? 0.45 : 0.12)) continue;
            const double trend = 0.6 + 0.8 * static_cast<double>(count - offset) / static_cast<double>(count);
            const std::int64_t output = toInt(profile.base * trend * (0.4 + generator.unit() * 1.2));
            const std::int64_t requests = std::max<std::int64_t>(1, output / toInt(300 + generator.unit() * 500));
            const std::int64_t input = output * toInt(60 + generator.unit() * 90);
            const double daySpeed = profile.speed * (0.75 + generator.unit() * 0.5);
            const std::int64_t measuredMs = toInt(static_cast<double>(output) / daySpeed * 1000);
            const double split = 0.55 + generator.unit() * 0.4;
            const std::int64_t firstOutput = toInt(static_cast<double>(output) * split);
            const std::int64_t firstMs = toInt(static_cast<double>(measuredMs) * std::min(0.98, split * 1.04));
            std::vector<SampleModel> models;
            if (profile.models.size() == 1) {
                models.push_back({profile.models[0], requests, output, measuredMs});
            } else {
                const std::int64_t firstRequests = toInt(static_cast<double>(requests) * split);
                models.push_back({profile.models[0], firstRequests, firstOutput, firstMs});
                models.push_back({profile.models[1], requests - firstRequests, output - firstOutput, measuredMs - firstMs});
            }
            history::DailyUsage usage;
            usage.key = {dayText(date), profile.source};
            auto& totals = usage.totals;
            totals.requests = requests;
            totals.input = input;
            totals.cachedInput = toInt(static_cast<double>(input) * 0.9);
            totals.cacheWriteInput = input / 40;
            totals.output = output;
            totals.reasoning = output / 3;
            totals.measuredOutput = output;
            totals.measuredMs = measuredMs;
            std::int64_t dayCost = 0, unpriced = 0;
            for (const auto& model : models) {
                // A model's share of the day priced one request at a time (METRICS 9.3).
                const double share = output > 0 ? static_cast<double>(model.output) / static_cast<double>(output) : 0;
                const std::int64_t each = std::max<std::int64_t>(1, model.requests);
                TokenCounts tokens;
                tokens.input = toInt(static_cast<double>(totals.input) * share) / each;
                tokens.cachedInput = toInt(static_cast<double>(totals.cachedInput) * share) / each;
                tokens.cacheWriteInput = toInt(static_cast<double>(totals.cacheWriteInput) * share) / each;
                tokens.output = model.output / each;
                history::ModelTotals entry;
                entry.requests = model.requests;
                entry.output = model.output;
                entry.measuredOutput = model.output;
                entry.measuredMs = model.measuredMs;
                if (const auto cost = prices->cost(model.model, std::nullopt, tokens, std::nullopt, false)) {
                    entry.costMicroUsd = *cost * model.requests;
                    dayCost += *entry.costMicroUsd;
                } else {
                    entry.unpricedRequests = model.requests;
                    unpriced += model.requests;
                }
                totals.models[model.model] = entry;
            }
            totals.agents = 1 + static_cast<int>(generator.unit() * 6);
            if (offset < 30) usage.peak = daySpeed * (2 + generator.unit() * 3);
            // A quarter of the oldest days predate costs, as after an upgrade whose logs are gone.
            if (!(offset > count * 3 / 4 && generator.unit() < 0.25)) {
                totals.costMicroUsd = dayCost;
                totals.unpricedRequests = unpriced;
            }
            usage.priceVersion = prices->version();
            result.push_back(std::move(usage));
        }
    }
    return result;
}

}  // namespace agentspeed::share
