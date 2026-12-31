#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#include "agentspeed/dedupe.hpp"
#include "agentspeed/model.hpp"
#include "agentspeed/quota/codex_line.hpp"
#include "agentspeed/quota/estimate/tokens.hpp"

namespace agentspeed {
class TimeZone;
namespace pricing {
class PriceBook;
class PriceTable;
}
}  // namespace agentspeed

// METRICS 8: daily history — per local day and source aggregates, built from per-file contributions.
namespace agentspeed::history {

std::uint64_t fnv1a(std::string_view text);

struct DayKey {
    std::string day;
    SourceKind source = SourceKind::Codex;
    auto operator<=>(const DayKey&) const = default;
};

// METRICS 9.10: the raw facts of an unpriced response.
struct UnpricedFact {
    std::string model;
    std::optional<std::string> provider;
    bool fast = false;
    bool noDate = false;
    static UnpricedFact of(const std::optional<std::string>& model, const std::optional<std::string>& provider, bool fast);
    bool operator<(const UnpricedFact& other) const;
    bool operator==(const UnpricedFact&) const = default;
};

struct ModelTotals {
    std::int64_t requests = 0, output = 0, measuredOutput = 0, measuredMs = 0;
    std::optional<std::int64_t> costMicroUsd, unpricedRequests;
};

// EXECUTION-MODES Local aggregates and history: a model's usage under one attributed mode of one kind (effort and the
// derived speed included). Every response adds once per kind it has a known value of; the unknown bucket is the rest.
struct ModeKey {
    std::string model;
    ModeKind kind = ModeKind::ServiceTier;
    std::string mode, evidence;
    std::optional<std::string> provider;
    auto operator<=>(const ModeKey&) const = default;
};
struct ModeTotals {
    std::int64_t requests = 0, output = 0, measuredOutput = 0, measuredMs = 0;
};

struct DayAggregate {
    std::int64_t requests = 0, input = 0, cachedInput = 0, cacheWriteInput = 0, output = 0, reasoning = 0;
    std::int64_t measuredOutput = 0, measuredMs = 0, unfinalized = 0;
    int agents = 0;
    // Null for days kept from a store without cost data.
    std::optional<std::int64_t> costMicroUsd, unpricedRequests;
    std::map<std::string, ModelTotals> models;
    std::map<UnpricedFact, std::int64_t> unpriced;
    std::map<ModeKey, ModeTotals> modes;

    void add(const ParsedResponse& response, std::optional<std::int64_t> cost);
    void merge(const DayAggregate& other);
};

// EXECUTION-MODES: a day's usage per model and kind — the known modes and, for each kind, the unknown bucket filled
// from the ordinary model totals, so every kind adds up to the day. Ordered as the mode CSV writes them.
struct ModeRow {
    ModeKey key;
    ModeTotals totals;
};
std::vector<ModeRow> modeBreakdown(const DayAggregate& day);
// The mode CSV of EXECUTION-MODES over (day, source, aggregate) rows: UTF-8 with a BOM, CRLF line ends.
struct ModeCsvDay {
    std::string day;
    SourceKind source = SourceKind::Codex;
    const DayAggregate* totals = nullptr;
};
std::string modeCsv(const std::vector<ModeCsvDay>& days);

// The local calendar day of an instant; nullopt outside 0001-01-03 … 9999-12-29 (METRICS 8).
class DayLabeler {
public:
    explicit DayLabeler(std::shared_ptr<const TimeZone> zone) : zone_(std::move(zone)) {}
    std::optional<std::string> label(std::int64_t unixMs) const;

private:
    std::shared_ptr<const TimeZone> zone_;
};

using Contributions = std::map<DayKey, DayAggregate>;
Contributions contributionsOf(const std::vector<ParsedResponse>& responses, SourceKind source, const DayLabeler& labeler,
                              pricing::PriceBook& prices);

// QUOTAS 10.3: one final response of an analysed file that ended within 8 days of the analysis, as the quota
// estimate's ledger takes it.
struct EstimateResponse {
    SourceKind source = SourceKind::Codex;
    // The parser's agent id (one per Codex rollout).
    std::string agentId;
    // The price-table id or, when that is `unknown` or `local`, the logged model lowercased ("" without one).
    std::string model;
    std::optional<std::string> provider;
    std::optional<std::int64_t> startMs;
    std::int64_t endMs = 0;
    // Priced as contributionsOf prices it; nullopt when unpriced.
    std::optional<std::int64_t> costMicroUsd;
    // Input + output.
    std::int64_t tokens = 0;
    std::int64_t requests = 1;
    // A Claude model id in a Bedrock or Vertex form (METRICS 9.2 cloud step).
    bool cloudRoute = false;
    // QUOTAS 10.3 token counts; nullopt for a row stored before them (version 1: unmeasured).
    std::optional<quota::estimate::Counts> counts;
    // `model` is the price table's id, not the logged name.
    bool publicModel = false;
    bool operator==(const EstimateResponse&) const = default;
};
// A Codex `token_count` line whose `payload.rate_limits` has a window (QUOTAS 3), within 8 days.
struct EstimateLine {
    std::string agentId;
    std::int64_t ts = 0;
    // The rate_limits object as compact JSON text.
    std::string rateLimits;
    bool operator==(const EstimateLine&) const = default;
};
struct EstimateFile {
    // Files of another version are analysed again while recent. 2: token counts (QUOTAS 10.3); 3: the creator of a Codex
    // rollout (10.1).
    static constexpr int kVersion = 3;
    // 0: never analysed for the estimate.
    int version = 0;
    std::vector<EstimateResponse> responses;
    std::vector<EstimateLine> lines;
    // By agent id, those of rollouts that name one and still have a line here.
    std::map<std::string, quota::CodexCreator> creators;
    bool operator==(const EstimateFile&) const = default;
};
inline constexpr std::int64_t kEstimateKeepMs = 8LL * 24 * 3'600'000;

// The sources with a quota (QUOTAS 3–5, 9); only their spend is kept for the estimate.
bool isQuotaSource(SourceKind source);
// QUOTAS 10.3: one response in the estimate's form, priced at `cost`: the model id of `table` (else of `latest`, else
// the logged model lowercased, not public), the cloud route by `table`'s resolver and the token counts. The live
// engine's responses, this computer's and the hosts', take it too.
EstimateResponse estimateResponseOf(const ParsedResponse& response, SourceKind source, std::optional<std::int64_t> cost,
                                    const pricing::PriceTable& table, const pricing::PriceTable& latest);
// QUOTAS 10.3: the final responses that ended at or after `sinceMs`, of a quota source only, each priced as
// contributionsOf prices it.
std::vector<EstimateResponse> estimateResponsesOf(const std::vector<ParsedResponse>& responses, SourceKind source,
                                                  const DayLabeler& labeler, pricing::PriceBook& prices, std::int64_t sinceMs);

// One day and source of the history, as the UI and the fixtures read it.
struct DailyUsage {
    DayKey key;
    DayAggregate totals;
    std::optional<double> peak;
    std::optional<int> priceVersion;
    // `local`, or the remote host whose relay computed the row (REMOTE 8.3).
    std::string host = "local";
};

// The dedupe of a history analysis (METRICS 8): keys owned by files analysed before (settled, hashed) and the keys the
// files being analysed claim, per owner, until they are finished.
class KeyLedger : public Deduper {
public:
    bool tryClaim(const std::string& key, const std::string& agentId, std::string* owner = nullptr) override;
    std::optional<std::string> owner(const std::string& key) const override;
    bool ownedByOther(const std::string& key, const std::string& agentId) const override;

    void settle(const std::vector<std::uint64_t>& hashes);
    // The hashes the owner claimed, settled now.
    std::vector<std::uint64_t> finish(const std::string& owner);
    // Every owner's claims, settled now, by owner.
    std::map<std::string, std::vector<std::uint64_t>> finishAll();
    void abandon();

private:
    std::unordered_set<std::uint64_t> settled_;
    std::unordered_map<std::uint64_t, std::string> current_;
    std::vector<std::uint64_t> order_;
};

}  // namespace agentspeed::history
