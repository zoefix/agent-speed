#include <gtest/gtest.h>

#include <map>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/quota/codex_line.hpp"
#include "codex_accounts.hpp"

// REMOTE 11.1 while Codex has several homes on a host: the account and the plan of the line that is shown, from the lines the
// relay has read (QUOTAS 10.1 Codex history, Keys 1 and 2).
using namespace agentspeed;
using namespace agentspeed::relay;

namespace {

constexpr std::int64_t kMinute = 60'000, kHour = 60 * kMinute, kDay = 24 * kHour;
constexpr std::int64_t kNow = 1'796'112'000'000;  // 2026-12-01T08:00:00Z
const std::string kOrca = "/h/.local/share/orca/codex-accounts";
const std::string kStore = "/h/.codex/sessions/";

quota::CodexHomes severalHomes(bool sharedHistory = false, std::map<std::string, std::string> names = {}) {
    return {true, sharedHistory, {kOrca}, std::move(names)};
}

std::string rolloutOf(const std::string& account) { return kOrca + "/" + account + "/home/sessions/r.jsonl"; }

// A line whose weekly window resets `days` from kNow on.
quota::RateLimitLine lineOf(const std::string& file, std::int64_t ts, std::int64_t days, std::optional<std::string> plan = std::nullopt,
                            std::optional<std::string> creator = std::nullopt) {
    quota::RateLimitLine line;
    line.file = file;
    line.ts = ts;
    line.windows = {quota::makeWindow(quota::Kind::SevenDay, 10, kNow + days * kDay)};
    line.plan = std::move(plan);
    if (creator) line.creator = quota::CodexCreator{*creator, ts};
    return line;
}

quota::Snapshot shown(const quota::RateLimitLine& line) { return {SourceKind::Codex, line.ts, line.windows}; }

CodexAccounts& fed(CodexAccounts& accounts, const std::vector<quota::RateLimitLine>& lines) {
    for (const auto& line : lines) accounts.observe(line);
    return accounts;
}

}  // namespace

TEST(RelayCodexAccounts, TheShownLinesSignInNamesItsAccount) {
    CodexAccounts accounts;
    accounts.setHomes(severalHomes());
    accounts.setKeys({"standard", "who", {{kOrca + "/a/home", "key-a"}, {kOrca + "/b/home", "key-b"}}, false});
    const auto a = lineOf(rolloutOf("a"), kNow, 1), b = lineOf(rolloutOf("b"), kNow, 2), gone = lineOf(rolloutOf("gone"), kNow, 3);
    const auto own = lineOf(kStore + "r.jsonl", kNow, 4);
    // Off (the source's switch): nothing counts.
    fed(accounts, {a});
    EXPECT_EQ(accounts.factsOf(shown(a)), AccountFacts{});
    accounts.setEnabled(true);
    fed(accounts, {a, b, gone, own});
    EXPECT_TRUE(accounts.severalHomes());
    EXPECT_EQ(accounts.factsOf(shown(a)).account, "key-a");
    EXPECT_EQ(accounts.factsOf(shown(b)).account, "key-b");
    EXPECT_FALSE(accounts.factsOf(shown(gone)).account) << "a home of Orca's without a key is not the default sign-in's";
    EXPECT_EQ(accounts.factsOf(shown(own)).account, "standard");
    // The account is found by the longest window: a line of another rollout in it is the same account's.
    EXPECT_EQ(accounts.factsOf(shown(lineOf(kStore + "s.jsonl", kNow + kMinute, 2))).account, "key-b");
    EXPECT_EQ(accounts.factsOf(shown(lineOf(kStore + "s.jsonl", kNow, 6))), AccountFacts{}) << "no line of that window yet";

    // Shared history: the rollouts under ~/.codex are any account's. So are those with several names.
    accounts.setHomes(severalHomes(true));
    EXPECT_FALSE(accounts.factsOf(shown(own)).account);
    EXPECT_EQ(accounts.factsOf(shown(a)).account, "key-a");
    accounts.setHomes(severalHomes(false, {{rolloutOf("a"), kStore + "r.jsonl"}}));
    EXPECT_FALSE(accounts.factsOf(shown(own)).account);
    EXPECT_FALSE(accounts.factsOf(shown(a)).account);
    accounts.setEnabled(false);
    accounts.setEnabled(true);
    EXPECT_EQ(accounts.factsOf(shown(b)), AccountFacts{});
}

TEST(RelayCodexAccounts, ACreatorCountsBeforeASignInAndOnlyWithTheSharedSalt) {
    CodexAccounts accounts;
    accounts.setEnabled(true);
    accounts.setHomes(severalHomes());
    const auto first = lineOf(rolloutOf("a"), kNow, 1, "pro", "made");
    // The session goes on under another account: its later line is of that account's window.
    auto later = lineOf(rolloutOf("a"), kNow + kHour, 2, "pro", "made");
    later.creator->firstMs = kNow;
    fed(accounts, {first, later});
    accounts.setKeys({std::nullopt, std::nullopt, {{kOrca + "/a/home", "key-a"}}, true});
    EXPECT_EQ(accounts.factsOf(shown(first)).account, "made");
    EXPECT_EQ(accounts.factsOf(shown(later)).account, "key-a");
    accounts.setKeys({std::nullopt, std::nullopt, {{kOrca + "/a/home", "key-a"}}, false});
    EXPECT_EQ(accounts.factsOf(shown(first)).account, "key-a") << "the creators are keyed with another salt than the app's";
}

TEST(RelayCodexAccounts, ALineKeepsTheDefaultSignInItWasReadUnder) {
    CodexAccounts accounts;
    accounts.setEnabled(true);
    accounts.setHomes(severalHomes());
    const auto before = lineOf(kStore + "r.jsonl", kNow, 1), after = lineOf(kStore + "r.jsonl", kNow + kHour, 2);
    accounts.setKeys({"key-1", "who-1", {}, true});
    fed(accounts, {before});
    accounts.setKeys({"key-2", "who-2", {}, true});
    fed(accounts, {after});
    EXPECT_EQ(accounts.factsOf(shown(before)).account, "key-1");
    EXPECT_EQ(accounts.factsOf(shown(after)).account, "key-2");
    // Another salt: the account signed in now has its new key, the one from before none.
    accounts.setKeys({"salted-2", "who-2", {}, false});
    EXPECT_FALSE(accounts.factsOf(shown(before)).account);
    EXPECT_EQ(accounts.factsOf(shown(after)).account, "salted-2");
    accounts.setKeys({std::nullopt, "who-2", {}, false});
    EXPECT_FALSE(accounts.factsOf(shown(after)).account) << "an app without a salt gets no account";
}

// QUOTAS 10.2: a line without a plan takes its account's nearest earlier one, else the first later one.
TEST(RelayCodexAccounts, ThePlanIsTheShownAccounts) {
    CodexAccounts accounts;
    accounts.setEnabled(true);
    accounts.setHomes(severalHomes());
    accounts.setKeys({"standard", "who", {{kOrca + "/a/home", "key-a"}}, true});
    fed(accounts, {lineOf(rolloutOf("a"), kNow, 1, "plus"), lineOf(rolloutOf("a"), kNow + kMinute, 1, "pro")});
    const auto a = lineOf(rolloutOf("a"), kNow + kHour, 1), own = lineOf(kStore + "r.jsonl", kNow + 2 * kHour, 4);
    fed(accounts, {a, own});
    EXPECT_EQ(accounts.factsOf(shown(a)).plan, "pro");
    EXPECT_FALSE(accounts.factsOf(shown(own)).plan) << "another account's plan says nothing";
    fed(accounts, {lineOf(kStore + "s.jsonl", kNow + 3 * kHour, 4, "team")});
    EXPECT_EQ(accounts.factsOf(shown(own)).plan, "team");
    EXPECT_EQ(accounts.factsOf(shown(a)).plan, "pro");
}

TEST(RelayCodexAccounts, LinesCountForEightDays) {
    CodexAccounts accounts;
    accounts.setEnabled(true);
    accounts.setHomes(severalHomes());
    accounts.setKeys({"standard", "who", {{kOrca + "/a/home", "key-a"}}, true});
    const auto old = lineOf(rolloutOf("a"), kNow - 9 * kDay, 1);
    fed(accounts, {old});
    EXPECT_EQ(accounts.factsOf(shown(old)).account, "key-a");
    fed(accounts, {lineOf(kStore + "r.jsonl", kNow, 4)});
    EXPECT_EQ(accounts.factsOf(shown(old)), AccountFacts{});
    // However many windows a host's lines name, the newest ones are kept.
    for (int i = 0; i < 5000; ++i) fed(accounts, {lineOf(kStore + "r.jsonl", kNow + i, 5 + i)});
    EXPECT_EQ(accounts.factsOf(shown(lineOf(kStore + "r.jsonl", kNow + 4999, 5004))).account, "standard");
    EXPECT_EQ(accounts.factsOf(shown(lineOf(kStore + "r.jsonl", kNow, 4))), AccountFacts{});
}
