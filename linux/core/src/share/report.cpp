#include "agentspeed/share/report.hpp"

#include <algorithm>
#include <limits>
#include <map>
#include <set>

#include "agentspeed/character/store.hpp"

namespace agentspeed::share {

namespace {

// A sum that sticks at the bounds instead of overflowing.
void add(std::int64_t& sum, std::int64_t value) {
    std::int64_t out = 0;
    if (__builtin_add_overflow(sum, value, &out)) {
        out = value > 0 ? std::numeric_limits<std::int64_t>::max() : std::numeric_limits<std::int64_t>::min();
    }
    sum = out;
}

std::string trimmed(std::string_view s) {
    const auto space = [](char c) { return c == ' ' || c == '\t' || c == '\n' || c == '\r'; };
    while (!s.empty() && space(s.front())) s.remove_prefix(1);
    while (!s.empty() && space(s.back())) s.remove_suffix(1);
    return std::string(s);
}

}  // namespace

bool hasUsage(const history::DailyUsage& day) {
    return day.totals.requests > 0 || day.totals.output > 0 || day.totals.input > 0;
}

std::optional<double> Report::averageSpeed() const {
    if (measuredMs <= 0) return std::nullopt;
    return static_cast<double>(measuredOutput) / (static_cast<double>(measuredMs) / 1000);
}

std::optional<SourceKind> Report::champion() const {
    if (source) return isEmpty() ? std::nullopt : source;
    const AgentUsage* best = nullptr;
    for (const auto& agent : agents) {
        if (!best || std::pair(best->costMicroUsd, best->tokens) < std::pair(agent.costMicroUsd, agent.tokens)) best = &agent;
    }
    return best ? std::optional(best->source) : std::nullopt;
}

Report build(const std::vector<history::DailyUsage>& usage, const Period& period, std::optional<SourceKind> source,
             std::int64_t today, const pricing::PriceTable* prices) {
    Report report;
    report.period = period;
    report.source = source;
    const auto counted = period.counted(today);
    if (!counted) return report;
    std::map<SourceKind, AgentUsage> agents;
    std::map<SourceKind, std::set<std::int64_t>> agentDays;
    std::map<std::string, ModelUsage> models;
    std::set<std::int64_t> days;
    for (const auto& record : usage) {
        if (source && record.key.source != *source) continue;
        if (!hasUsage(record)) continue;
        const auto day = parseDay(record.key.day);
        if (!day || *day < counted->start || *day > counted->end) continue;
        const auto& t = record.totals;
        std::int64_t tokens = t.input;
        add(tokens, t.output);
        const std::int64_t cost = t.costMicroUsd.value_or(0);
        add(report.tokens, tokens);
        add(report.input, t.input);
        add(report.output, t.output);
        add(report.requests, t.requests);
        add(report.costMicroUsd, cost);
        add(report.measuredOutput, t.measuredOutput);
        add(report.measuredMs, t.measuredMs);
        days.insert(*day);
        report.firstDay = std::min(report.firstDay.value_or(*day), *day);
        report.lastDay = std::max(report.lastDay.value_or(*day), *day);

        auto& agent = agents[record.key.source];
        agent.source = record.key.source;
        add(agent.tokens, tokens);
        add(agent.output, t.output);
        add(agent.requests, t.requests);
        add(agent.costMicroUsd, cost);
        agentDays[record.key.source].insert(*day);

        for (const auto& [raw, totals] : t.models) {
            if (totals.output <= 0 && totals.requests <= 0) continue;
            const auto key = trimmed(raw);
            auto it = models.find(key);
            if (it == models.end()) {
                const auto resolved = character::vendors::resolve(key.empty() ? std::nullopt : std::optional(key), record.key.source, prices);
                it = models.emplace(key, ModelUsage{key, resolved.name.value_or(key), resolved.vendor}).first;
            }
            add(it->second.output, totals.output);
            add(it->second.requests, totals.requests);
            add(it->second.costMicroUsd, totals.costMicroUsd.value_or(0));
        }
    }
    report.activeDays = static_cast<int>(days.size());
    for (auto& [kind, agent] : agents) {
        agent.activeDays = static_cast<int>(agentDays[kind].size());
        report.agents.push_back(agent);
    }
    std::sort(report.agents.begin(), report.agents.end(), [](const AgentUsage& a, const AgentUsage& b) {
        if (a.tokens != b.tokens) return a.tokens > b.tokens;
        if (a.costMicroUsd != b.costMicroUsd) return a.costMicroUsd > b.costMicroUsd;
        return sourceId(a.source) < sourceId(b.source);
    });
    for (auto& [key, model] : models) report.models.push_back(std::move(model));
    std::sort(report.models.begin(), report.models.end(), [](const ModelUsage& a, const ModelUsage& b) {
        if (a.costMicroUsd != b.costMicroUsd) return a.costMicroUsd > b.costMicroUsd;
        if (a.output != b.output) return a.output > b.output;
        return a.model < b.model;
    });
    std::map<std::string, VendorUsage> vendors;
    for (const auto& model : report.models) {
        if (!model.vendor) continue;
        auto& entry = vendors[*model.vendor];
        entry.vendor = *model.vendor;
        add(entry.costMicroUsd, model.costMicroUsd);
        add(entry.output, model.output);
    }
    for (auto& [name, vendor] : vendors) report.vendors.push_back(std::move(vendor));
    std::sort(report.vendors.begin(), report.vendors.end(), [](const VendorUsage& a, const VendorUsage& b) {
        if (a.costMicroUsd != b.costMicroUsd) return a.costMicroUsd > b.costMicroUsd;
        if (a.output != b.output) return a.output > b.output;
        return a.vendor < b.vendor;
    });
    return report;
}

std::optional<std::int64_t> firstDay(const std::vector<history::DailyUsage>& usage, std::optional<SourceKind> source) {
    std::optional<std::int64_t> first;
    for (const auto& record : usage) {
        if ((source && record.key.source != *source) || !hasUsage(record)) continue;
        if (const auto day = parseDay(record.key.day)) first = std::min(first.value_or(*day), *day);
    }
    return first;
}

}  // namespace agentspeed::share
