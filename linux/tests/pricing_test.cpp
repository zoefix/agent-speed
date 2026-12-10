#include <gtest/gtest.h>

#include "agentspeed/price_book.hpp"
#include "fixture_support.hpp"

using namespace agentspeed;
using namespace agentspeed::pricing;

namespace {

std::map<std::string, std::shared_ptr<const PriceTable>> fixtureTables(const json::Value& tables) {
    std::map<std::string, std::shared_ptr<const PriceTable>> out;
    for (const auto& [name, path] : tables.members()) {
        TableError error;
        auto table = PriceTable::load(fixtures::readText(fixtures::fixtureDir() / *path.string()), &error);
        EXPECT_TRUE(table) << name << ": " << error.describe();
        out[name] = table;
    }
    return out;
}

TokenCounts tokensOf(const json::Value& v) {
    TokenCounts t;
    t.input = *fixtures::optInt(v["input"]);
    t.cachedInput = *fixtures::optInt(v["cachedInput"]);
    t.cacheWriteInput = *fixtures::optInt(v["cacheWriteInput"]);
    t.cacheWrite1hInput = *fixtures::optInt(v["cacheWrite1hInput"]);
    t.output = *fixtures::optInt(v["output"]);
    t.reasoning = *fixtures::optInt(v["reasoning"]);
    return t;
}

std::optional<std::int64_t> instantOf(const json::Value& v) { return v.isString() ? UtcDay::instantMs(*v.string()) : std::nullopt; }

void checkCost(const json::Value& spec, const PriceTable& table) {
    SCOPED_TRACE(*spec["name"].string());
    const auto tokens = tokensOf(spec["tokens"]);
    const bool fast = spec["fast"].isTrue();
    const auto at = instantOf(spec["at"]);
    const auto model = fixtures::optString(spec["model"]);
    const auto provider = fixtures::optString(spec["provider"]);
    std::optional<std::int64_t> pico;
    std::optional<int> tier;
    const auto resolution = table.resolver().resolve(model, provider);
    if (resolution.kind == ResolutionKind::Priced) {
        if (const auto* pricing = table.models()[static_cast<std::size_t>(resolution.index)].pricingFor(at, resolution.speedMode(fast))) {
            const auto cost = picoUsd(tokens, *pricing);
            pico = cost.pico;
            tier = cost.tier;
        }
    } else if (resolution.kind == ResolutionKind::Free) {
        pico = 0;
    }
    const auto expect = spec["expect"];
    if (expect["costPicoUsd"].valid()) {
        EXPECT_EQ(pico, fixtures::optInt(expect["costPicoUsd"]));
    }
    EXPECT_EQ(table.cost(model, provider, tokens, at, fast), fixtures::optInt(expect["costMicroUsd"]));
    if (expect["tier"].valid()) {
        const auto want = fixtures::optInt(expect["tier"]);
        EXPECT_EQ(tier, want ? std::optional<int>(static_cast<int>(*want)) : std::nullopt);
    }
}

std::string fixturePrices(const char* name) { return fixtures::readText(fixtures::fixtureDir() / "prices" / name); }

// The errors of a table; none when it loads.
std::vector<std::string> errorsOf(const std::string& text) {
    TableError error;
    return PriceTable::load(text, &error) ? std::vector<std::string>{} : error.errors;
}

// `text` with `insert` right after the first `anchor`.
std::string insertedAfter(std::string text, std::string_view anchor, std::string_view insert) {
    text.insert(text.find(anchor) + anchor.size(), insert);
    return text;
}

// v2 with `period` first among the periods of gpt-6.1-sol's ultrafast prices.
std::string withUltrafastPeriod(const std::string& period) {
    auto text = fixturePrices("v2.json");
    const std::string list = "\"periods\": [";
    text.insert(text.find(list, text.find("\"ultrafast\": {")) + list.size(), period + ", ");
    return text;
}

}  // namespace

TEST(Pricing, BundledTableValidatesWithItsOwnTests) {
    const auto table = PriceBook::bundled();
    ASSERT_TRUE(table);
    EXPECT_GE(table->version(), 1);
    EXPECT_GT(table->models().size(), 10u);
}

TEST(Pricing, ResolveCostAndDayCases) {
    fixtures::JsonFile cases(fixtures::fixtureDir() / "price-cases.json");
    ASSERT_TRUE(cases.ok);
    const auto tables = fixtureTables(cases.root()["tables"]);
    ASSERT_EQ(tables.at("v1")->version(), 1);
    ASSERT_EQ(tables.at("v2")->version(), 2);
    int index = 0;
    for (const auto& spec : cases.root()["resolve"].elements()) {
        const auto& table = *tables.at(*spec["table"].string());
        const auto got = table.label(table.resolver().resolve(fixtures::optString(spec["model"]), fixtures::optString(spec["provider"])));
        EXPECT_EQ(got, *spec["expect"].string()) << "resolve[" << index << "] " << fixtures::optString(spec["model"]).value_or("null");
        ++index;
    }
    EXPECT_GE(index, 40);
    for (const auto& spec : cases.root()["cost"].elements()) checkCost(spec, *tables.at(*spec["table"].string()));
    for (const auto& spec : cases.root()["bundled"]["cost"].elements()) {
        ASSERT_TRUE(spec["at"].valid());
        checkCost(spec, *PriceBook::bundled());
    }
    for (const auto& spec : cases.root()["days"].elements()) {
        SCOPED_TRACE(*spec["name"].string());
        std::map<std::string, int> bindings;
        for (const auto& [day, version] : spec["bindings"].members()) bindings[day] = static_cast<int>(*fixtures::optInt(version));
        std::vector<std::shared_ptr<const PriceTable>> all;
        for (const auto& [name, table] : tables) all.push_back(table);
        PriceBook book(all, bindings);
        const auto day = *spec["date"].string();
        EXPECT_EQ(book.cost(fixtures::optString(spec["model"]), fixtures::optString(spec["provider"]), tokensOf(spec["tokens"]),
                            instantOf(spec["at"]), false, day),
                  fixtures::optInt(spec["costMicroUsd"]));
        EXPECT_EQ(book.versionForDay(day), *fixtures::optInt(spec["version"]));
    }
}

TEST(Pricing, RejectsTablesThatBreakTheRules) {
    TableError error;
    EXPECT_FALSE(PriceTable::load("[1]", &error));
    EXPECT_EQ(error.kind, TableErrorKind::NotJson);
    EXPECT_FALSE(PriceTable::load(R"({"schema": 3})", &error));
    EXPECT_EQ(error.kind, TableErrorKind::UnsupportedSchema);
    std::string text(PriceBook::bundled()->data());
    const auto at = text.find("\"currency\"");
    ASSERT_NE(at, std::string::npos);
    text.replace(text.find("USD", at), 3, "EUR");
    EXPECT_FALSE(PriceTable::load(text, &error));
    EXPECT_EQ(error.kind, TableErrorKind::Invalid);
    EXPECT_EQ(error.errors.front(), "currency must be \"USD\" and unit \"perMillionTokens\"");
}

TEST(Pricing, SchemaOneIsTheFormatBeforeUltrafastPrices) {
    const auto v1 = fixturePrices("v1.json");
    EXPECT_EQ(errorsOf(insertedAfter(v1, "\"normalize\": {", R"("ultrafastSuffixes": ["-ultrafast"], )")),
              std::vector<std::string>{"normalize must have exactly ['bedrockRegions', 'bedrockVendors', 'cloudSuffixes', "
                                       "'dateSuffixPrefixes', 'dotHyphenPrefixes', 'fastSuffixes', 'freeProviders', 'freeSuffixes', "
                                       "'modifierSuffixes', 'rewrites', 'variantSuffixes']"});
    EXPECT_EQ(errorsOf(insertedAfter(v1, "\"id\": \"claude-opus-5-5\",", R"( "ultrafast": {"prices": {"input": 1, "output": 2}},)")),
              std::vector<std::string>{"models[0] claude-opus-5-5: unknown field ultrafast"});
    EXPECT_EQ(errorsOf(insertedAfter(v1, "\"fast\": {", R"("periods": [{"to": "2026-11-01", "prices": {"input": 1, "output": 2}}], )")),
              std::vector<std::string>{"models[0] claude-opus-5-5.fast: unknown field periods"});
}

TEST(Pricing, SchemaTwoNeedsUltrafastSuffixes) {
    auto text = fixturePrices("v2.json");
    const auto key = text.find("\"ultrafastSuffixes\"");
    ASSERT_NE(key, std::string::npos);
    const auto comma = text.rfind(',', key);
    text.erase(comma, text.find(']', key) + 1 - comma);
    EXPECT_EQ(errorsOf(text), std::vector<std::string>{"normalize must have exactly ['bedrockRegions', 'bedrockVendors', 'cloudSuffixes', "
                                                       "'dateSuffixPrefixes', 'dotHyphenPrefixes', 'fastSuffixes', 'freeProviders', "
                                                       "'freeSuffixes', 'modifierSuffixes', 'rewrites', 'ultrafastSuffixes', "
                                                       "'variantSuffixes']"});
}

// spec/assets/prices.json, the schema 1 copy for builds before schema 2, as a stored older copy loads.
TEST(Pricing, TheSchemaOneCopyForOlderBuildsLoads) {
    TableError error;
    const auto legacy = PriceTable::load(fixtures::readText(fixtures::specDir() / "assets" / "prices.json"), &error);
    ASSERT_TRUE(legacy) << error.describe();
    const auto bundled = PriceBook::bundled();
    EXPECT_EQ(legacy->version(), bundled->version());
    const std::optional<std::string> ultrafast("gpt-6.1-sol-ultrafast");
    EXPECT_EQ(legacy->label(legacy->resolver().resolve(ultrafast, std::nullopt)), "unknown");
    EXPECT_EQ(bundled->label(bundled->resolver().resolve(ultrafast, std::nullopt)), "gpt-6.1-sol ultrafast");
}

TEST(Pricing, SpeedModePeriodsHaveNoOffPeakAndNeverOverlap) {
    const std::string offPeak = R"({"from": "2027-01-01", "prices": {"input": 1, "output": 2},)"
                                R"( "offPeak": {"peakUtc": ["00:00-08:00"], "peakWeekdays": [1], "prices": {"input": 1, "output": 2}}})";
    EXPECT_EQ(errorsOf(withUltrafastPeriod(offPeak)),
              (std::vector<std::string>{"models[6] gpt-6.1-sol.ultrafast.periods[0]: unknown field offPeak",
                                        "models[6] gpt-6.1-sol.ultrafast.periods[0]: offPeak is not allowed here"}));
    EXPECT_EQ(errorsOf(withUltrafastPeriod(R"({"from": "2026-10-01", "prices": {"input": 1, "output": 2}})")),
              std::vector<std::string>{"models[6] gpt-6.1-sol.ultrafast.periods[1]: overlaps another period"});
}

TEST(Pricing, AnUltrafastIdUsesItsPeriodUntilTheEdge) {
    const auto table = PriceTable::load(fixturePrices("v2.json"));
    ASSERT_TRUE(table);
    TokenCounts tokens;
    tokens.input = 1000;
    tokens.output = 50;
    const auto edge = *UtcDay::instantMs("2026-11-01");
    const std::optional<std::string> model("gpt-6.1-sol-ultrafast");
    EXPECT_EQ(table->cost(model, std::nullopt, tokens, edge - 1, false), 8400);
    EXPECT_EQ(table->cost(model, std::nullopt, tokens, edge, false), 16800);
    EXPECT_EQ(table->cost(std::string("gpt-6.1-sol"), std::nullopt, tokens, edge, true), std::nullopt) << "no fast prices: never the standard ones";
}

TEST(Pricing, OfOneVersionTheBookKeepsTheHigherSchema) {
    const auto v2 = PriceTable::load(fixturePrices("v2.json"));
    const auto v2Schema1 = PriceTable::load(fixturePrices("v2-schema-1.json"));
    ASSERT_TRUE(v2 && v2Schema1);
    EXPECT_EQ(v2->schema(), 2);
    EXPECT_EQ(v2Schema1->schema(), 1);
    EXPECT_EQ(PriceBook({v2, v2Schema1}).current(), v2);
    EXPECT_EQ(PriceBook({v2Schema1, v2}).current(), v2);

    PriceBook book({v2Schema1});
    EXPECT_FALSE(book.add(PriceTable::load(fixturePrices("v2-schema-1.json")))) << "same schema";
    EXPECT_EQ(book.current(), v2Schema1);
    EXPECT_TRUE(book.add(v2)) << "a higher schema replaces it and becomes current";
    EXPECT_EQ(book.current(), v2);
    EXPECT_FALSE(book.add(v2Schema1)) << "lower schema";
    EXPECT_EQ(book.table(2), v2);
}

// NETWORK 3 step 5: a download replaces the current table in a higher version, or the same version in a higher schema.
TEST(Pricing, ASyncTakesTheSameVersionOnlyInAHigherSchema) {
    const auto v1 = PriceTable::load(fixturePrices("v1.json"));
    const auto v2 = PriceTable::load(fixturePrices("v2.json"));
    const auto v2Schema1 = PriceTable::load(fixturePrices("v2-schema-1.json"));
    ASSERT_TRUE(v1 && v2 && v2Schema1);
    EXPECT_TRUE(v2->supersedes(*v2Schema1));
    EXPECT_FALSE(v2->supersedes(*PriceTable::load(fixturePrices("v2.json")))) << "up to date";
    EXPECT_FALSE(v2Schema1->supersedes(*v2));
    EXPECT_TRUE(v2Schema1->supersedes(*v1));
    EXPECT_FALSE(v1->supersedes(*v2Schema1));
}
