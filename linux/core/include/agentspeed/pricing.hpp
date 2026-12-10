#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

#include "agentspeed/model.hpp"

// METRICS 9.1–9.3: the price table, model resolution and the integer cost of one response.
namespace agentspeed::pricing {

// Micro-USD per million tokens (= pico-USD per token), defaults of 9.1 applied.
struct PriceSet {
    std::int64_t input = 0, cachedInput = 0, cacheWrite = 0, cacheWrite1h = 0, output = 0;
};

struct PriceTier {
    std::int64_t above = 0;
    PriceSet prices;
};

struct TieredPrices {
    PriceSet prices;
    std::vector<PriceTier> tiers;
    // The price set for a response of `inputTokens` and the tier used (nullopt: the base prices).
    std::pair<PriceSet, std::optional<int>> select(std::int64_t inputTokens) const;
};

struct OffPeakRule {
    std::vector<std::pair<int, int>> peakWindows;  // [start, end) minutes of the UTC day
    std::set<int> peakWeekdays;
    std::set<std::string> offPeakDates;
    TieredPrices pricing;
    bool isOffPeak(std::int64_t ms) const;
};

struct ModelPricing {
    TieredPrices base;
    std::optional<OffPeakRule> offPeak;
};

struct PricePeriod {
    std::optional<std::int64_t> fromMs, toMs;
    ModelPricing pricing;
    bool covers(std::int64_t ms) const { return (!fromMs || *fromMs <= ms) && (!toMs || ms < *toMs); }
};

// The prices of a model or of one of its speed modes, with their periods (a speed mode's have no off-peak rule).
struct PriceSchedule {
    ModelPricing pricing;
    std::vector<PricePeriod> periods;
    // The period covering endMs, else the schedule's own prices, then their off-peak prices.
    const TieredPrices& at(std::optional<std::int64_t> endMs) const;
};

// A service tier a model may have prices of its own for (9.1).
enum class SpeedMode { Standard, Fast, Ultrafast };
std::string_view speedModeName(SpeedMode mode);

struct PriceModel {
    std::string id, provider, name, status;
    bool isFree = false;
    std::optional<PriceSchedule> standard;  // nullopt exactly when free
    std::optional<PriceSchedule> fast, ultrafast;
    std::vector<std::string> aliases;
    std::string source, checked;
    std::optional<std::string> note;
    // The prices of a speed mode, and those that apply at endMs; nullptr when the model has none in that mode.
    const PriceSchedule* schedule(SpeedMode mode) const;
    const TieredPrices* pricingFor(std::optional<std::int64_t> endMs, SpeedMode mode) const;
};

struct Normalization {
    std::vector<std::string> freeProviders, cloudSuffixes, bedrockRegions, bedrockVendors, freeSuffixes, variantSuffixes,
        fastSuffixes, ultrafastSuffixes;
    std::vector<std::pair<std::string, std::string>> rewrites;
    std::vector<std::string> dateSuffixPrefixes;
    std::vector<std::pair<std::string, std::vector<std::string>>> modifierSuffixes;
    std::vector<std::string> dotHyphenPrefixes;
};

struct UnknownRule {
    bool isPrefix = false;
    std::string value, reason;
};

enum class ResolutionKind { Priced, Free, Unknown };

struct Resolution {
    ResolutionKind kind = ResolutionKind::Unknown;
    // The entry the model names (METRICS 11.3): priced, free by an entry, or unknown for want of the prices of the
    // speed mode its id selects; -1 for none.
    int index = -1;
    SpeedMode mode = SpeedMode::Standard;
    std::optional<std::string> reason;
    // The mode a response is priced in: the one its id selects, else fast for a fast response.
    SpeedMode speedMode(bool fast) const { return mode == SpeedMode::Standard && fast ? SpeedMode::Fast : mode; }
};

enum class Miss { None, NoModel, NotInTable, Rule };

// What a walk through the candidate keys found: the resolution, the key that hit and, when it names no entry, why.
struct Outcome {
    Resolution resolution;
    std::optional<std::string> key;
    Miss miss = Miss::None;
    std::optional<std::string> rule;
};

class ModelResolver {
public:
    ModelResolver(const Normalization& normalize, const std::vector<PriceModel>& models, const std::vector<UnknownRule>& unknown);
    Resolution resolve(const std::optional<std::string>& model, const std::optional<std::string>& provider) const;
    Outcome walk(const std::optional<std::string>& model, const std::optional<std::string>& provider) const;
    bool isLocalProvider(const std::optional<std::string>& model, const std::optional<std::string>& provider) const;

    struct Candidate {
        const char* step;
        std::optional<std::string> key;  // nullopt: the free step
        SpeedMode mode;
    };
    std::vector<Candidate> candidates(const std::string& model) const;
    static std::string exactKey(const std::string& model);

private:
    std::optional<Outcome> lookup(const std::string& key, SpeedMode mode) const;

    const Normalization& normalize_;
    const std::vector<PriceModel>& models_;
    std::unordered_map<std::string, int> byKey_;
    std::unordered_map<std::string, std::string> unknownExact_;
    std::vector<std::pair<std::string, std::string>> unknownPrefixes_;
    mutable std::map<std::pair<std::optional<std::string>, std::optional<std::string>>, Resolution> cache_;
};

// Python string rules the resolver and validator share.
std::string strip(std::string_view text);
std::string lower(std::string_view text);
bool isTrimmedLowercase(std::string_view text);

struct Cost {
    std::int64_t pico = 0;
    std::optional<int> tier;
};
constexpr std::int64_t kMaxClassTokens = 100'000'000;
Cost picoUsd(const TokenCounts& tokens, const TieredPrices& pricing);
inline std::int64_t microUsd(std::int64_t pico) { return (pico + 500'000) / 1'000'000; }

enum class TableErrorKind { TooLarge, NotJson, UnsupportedSchema, Invalid };
struct TableError {
    TableErrorKind kind = TableErrorKind::Invalid;
    std::optional<std::int64_t> schema;
    std::vector<std::string> errors;
    std::string describe() const;
};

class PriceTable {
public:
    // Schemas 1 (before ultrafast prices) and 2 are read.
    static constexpr int kNewestSchema = 2;
    static constexpr std::size_t kMaxBytes = 1 << 20;

    // Parses and validates exactly like spec/tools/prices.py (NETWORK 3 checks 1–4).
    static std::shared_ptr<const PriceTable> load(std::string_view utf8, TableError* error = nullptr);

    int version() const { return version_; }
    int schema() const { return schema_; }
    // A higher version, or the same version in a higher schema (METRICS 9.1, NETWORK 3 step 5).
    bool supersedes(const PriceTable& other) const { return std::pair(version_, schema_) > std::pair(other.version_, other.schema_); }
    const std::string& updated() const { return updated_; }
    const std::vector<PriceModel>& models() const { return models_; }
    const std::map<std::string, std::pair<std::string, std::string>>& providers() const { return providers_; }
    const ModelResolver& resolver() const { return *resolver_; }
    const std::string& data() const { return data_; }

    // Integer micro-USD of one response; nullopt when its price is unknown. Free models cost 0.
    std::optional<std::int64_t> cost(const std::optional<std::string>& model, const std::optional<std::string>& provider,
                                     const TokenCounts& tokens, std::optional<std::int64_t> endMs, bool fast) const;
    // `Resolution.label` of prices.py: the model id (with " fast" or " ultrafast"), "free" or "unknown".
    std::string label(const Resolution& resolution) const;
    // The entry a model names (Resolution::index); nullptr for none.
    const PriceModel* entryOf(const Resolution& resolution) const;
    const PriceModel* entryOf(const std::optional<std::string>& model, const std::optional<std::string>& provider) const;
    // The id a response's model is reported as (METRICS 11.3).
    std::string reportModelId(const std::optional<std::string>& model, const std::optional<std::string>& provider) const;

private:
    friend class Validator;
    PriceTable() = default;
    void finish();

    int version_ = 0;
    int schema_ = 0;
    std::string updated_;
    std::map<std::string, std::pair<std::string, std::string>> providers_;  // key → name, url
    Normalization normalize_;
    std::vector<PriceModel> models_;
    std::vector<UnknownRule> unknown_;
    std::vector<std::pair<std::optional<std::string>, std::optional<std::string>>> testModels_;
    std::vector<std::string> testExpect_;
    std::string data_;
    std::unique_ptr<ModelResolver> resolver_;
};

// UTC calendar facts of an instant (periods and off-peak hours).
struct UtcDay {
    explicit UtcDay(std::int64_t ms);
    std::int64_t daysSinceEpoch = 0, msOfDay = 0;
    int minuteOfDay() const { return static_cast<int>(msOfDay / 60'000); }
    int isoWeekday() const;
    std::string label() const;
    // YYYY-MM-DD (00:00 UTC) or YYYY-MM-DDTHH:MMZ; nullopt for anything else.
    static std::optional<std::int64_t> instantMs(std::string_view text);
    static bool isDateText(std::string_view text);
};

}  // namespace agentspeed::pricing
