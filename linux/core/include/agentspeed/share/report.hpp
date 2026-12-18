#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

#include "agentspeed/history.hpp"
#include "agentspeed/model.hpp"
#include "agentspeed/share/period.hpp"

namespace agentspeed::pricing {
class PriceTable;
}

// SHARE 2, 3: what a share card counts, summed over every host from the stored daily usage (METRICS 8).
namespace agentspeed::share {

struct AgentUsage {
    SourceKind source = SourceKind::Codex;
    std::int64_t tokens = 0, output = 0, requests = 0, costMicroUsd = 0;
    int activeDays = 0;
    bool operator==(const AgentUsage&) const = default;
};

// History keeps output and cost per model, not input.
struct ModelUsage {
    std::string model;
    std::string name;
    std::optional<std::string> vendor;
    std::int64_t output = 0, requests = 0, costMicroUsd = 0;
    bool operator==(const ModelUsage&) const = default;
};

// A model vendor's share, for picking the card's character (SHARE 4).
struct VendorUsage {
    std::string vendor;
    std::int64_t costMicroUsd = 0, output = 0;
    bool operator==(const VendorUsage&) const = default;
};

struct Report {
    Period period;
    // The one agent a per-agent career card covers; nullopt for every agent.
    std::optional<SourceKind> source;
    std::int64_t tokens = 0, input = 0, output = 0, requests = 0, costMicroUsd = 0;
    // Days of the counted range with any usage.
    int activeDays = 0;
    std::optional<std::int64_t> firstDay, lastDay;
    std::int64_t measuredOutput = 0, measuredMs = 0;
    // Agents by tokens, most first.
    std::vector<AgentUsage> agents;
    // Models and vendors by cost then output, most first.
    std::vector<ModelUsage> models;
    std::vector<VendorUsage> vendors;

    bool isEmpty() const { return tokens == 0 && requests == 0; }
    std::optional<double> averageSpeed() const;
    // SHARE 3: the agent with the highest API-equivalent cost, then the most tokens; a per-agent card's is its agent.
    std::optional<SourceKind> champion() const;
    bool operator==(const Report&) const = default;
};

// A stored day counts when it has requests, output or input.
bool hasUsage(const history::DailyUsage& day);
// Sums `usage` over the counted days of `period` (every host), for one agent or all of them.
Report build(const std::vector<history::DailyUsage>& usage, const Period& period, std::optional<SourceKind> source,
             std::int64_t today, const pricing::PriceTable* prices);
// The first day any agent (or `source`) has usage.
std::optional<std::int64_t> firstDay(const std::vector<history::DailyUsage>& usage, std::optional<SourceKind> source = std::nullopt);

}  // namespace agentspeed::share
