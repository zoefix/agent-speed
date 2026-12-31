#include <gtest/gtest.h>

#include <algorithm>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/codex_parser.hpp"
#include "agentspeed/dedupe.hpp"
#include "agentspeed/quota/codex.hpp"
#include "agentspeed/quota/codex_sign_in.hpp"
#include "agentspeed/quota/estimate/engine.hpp"
#include "agentspeed/quota/estimate/estimator.hpp"
#include "agentspeed/quota/estimate/sign_in.hpp"
#include "agentspeed/quota/presence.hpp"
#include "agentspeed/rfc3339.hpp"
#include "quota_test_support.hpp"

// Several accounts at work in several Codex homes (spec/fixtures/codex-accounts-cases.json, QUOTAS 3, 6 and 10.1): whose
// limits are shown, the sign-ins of all homes, and the account of every token count line, on this computer and on hosts. The
// fixture's `accounts` run with the estimate's pipeline cases.
using namespace agentspeed;
using namespace agentspeed::quota;
namespace est = agentspeed::quota::estimate;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kMinute = 60'000, kHour = 60 * kMinute, kDay = 24 * kHour;
constexpr std::int64_t kNow = 1'796'112'000'000;  // 2026-12-01T08:00:00Z
const std::set<std::pair<std::string, std::string>> kThisCodex{{"local", "codex"}};

const fixtures::JsonFile& cases() {
    static const fixtures::JsonFile file(fixtures::fixtureDir() / "codex-accounts-cases.json");
    return file;
}

struct NoSink : ResponseSink {
    void onResponse(const ParsedResponse&, bool) override {}
};

std::int64_t timeOf(const json::Value& line) { return *parseTimestamp(*line["timestamp"].string()); }

// The weekly window at `percent` that resets `hours` from kNow on.
Window week(double percent, std::int64_t hours) { return makeWindow(Kind::SevenDay, percent, kNow + hours * kHour); }

std::string isoOf(std::int64_t ms) {
    // kNow is on the hour, and the tests stay within it.
    const auto seconds = (ms - kNow) / 1000;
    const auto two = [](std::int64_t v) { return (v < 10 ? "0" : "") + std::to_string(v); };
    return "2026-12-01T08:" + two(seconds / 60) + ":" + two(seconds % 60) + ".000Z";
}

std::string event(std::int64_t ms, const std::string& payload) {
    return "{\"timestamp\":\"" + isoOf(ms) + "\",\"type\":\"event_msg\",\"payload\":" + payload + "}";
}

std::string meta(std::int64_t ms, const std::string& extra) {
    return "{\"timestamp\":\"" + isoOf(ms) + "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"t\",\"cwd\":\"/w\"" + extra + "}}";
}

std::string tokenCount(std::int64_t ms, double percent, std::int64_t resetsAtMs) {
    return event(ms, "{\"type\":\"token_count\",\"info\":null,\"rate_limits\":{\"limit_id\":\"codex\",\"plan_type\":\"pro\",\"primary\":null,"
                     "\"secondary\":{\"used_percent\":" +
                         std::to_string(percent) + ",\"window_minutes\":10080,\"resets_at\":" + std::to_string(resetsAtMs / 1000) + "}}}");
}

// The lines a parser hands on, one rollout.
std::vector<RateLimitLine> linesOf(const std::string& file, const std::vector<std::string>& texts) {
    Deduper deduper;
    NoSink sink;
    CodexParser parser(file, deduper);
    std::vector<RateLimitLine> out;
    parser.setRateLimitObserver([&](const RateLimitLine& line) {
        out.push_back(line);
        out.back().limits = {};
    });
    for (const auto& text : texts) parser.feed(text, sink);
    return out;
}

est::CodexLine lineOf(const std::string& file, std::int64_t ts, std::vector<Window> windows) {
    est::CodexLine line;
    line.file = file;
    line.ts = ts;
    line.windows = std::move(windows);
    line.plan = "pro";
    return line;
}

std::shared_ptr<const quota::CodexHomes> homesOf(std::vector<std::string> folders, std::map<std::string, std::string> names = {},
                                                 bool sharedHistory = false) {
    return std::make_shared<const quota::CodexHomes>(quota::CodexHomes{true, sharedHistory, std::move(folders), std::move(names)});
}

std::string ownKey(std::int64_t hours) {
    return est::accountKey(est::accountSalt(), "codex-chain", "sevenDay::10080@" + std::to_string(kNow + hours * kHour));
}

// The account of the observation whose window resets `hours` from kNow on.
std::optional<std::string> accountAt(const est::Engine& engine, std::int64_t hours) {
    for (const auto& o : engine.observations()) {
        if (o.R == kNow + hours * kHour) return o.account;
    }
    return std::nullopt;
}

est::SnapshotEvent hostLine(std::int64_t hoursAgo, const Window& window, std::optional<std::string> account) {
    est::SnapshotEvent s;
    s.source = "codex";
    s.machine = "h";
    s.observedMs = kNow - hoursAgo * kHour;
    s.windows = {window};
    s.account = std::move(account);
    s.plan = "pro";
    return s;
}

}  // namespace

// MARK: - The shown account (QUOTAS 3)

TEST(CodexAccounts, TheShownAccountChangesWithTurnsAndOneHomeShowsTheNewestLine) {
    ASSERT_TRUE(cases().ok);
    const auto shown = cases().root()["shown"];
    ASSERT_EQ(shown.size(), 11u);
    int one = 0;
    for (const auto& c : shown.elements()) {
        SCOPED_TRACE(*c["name"].string());
        CodexCollector collector;
        collector.setSeveralHomes(c["severalHomes"].isTrue());
        one += c["severalHomes"].isTrue() ? 0 : 1;
        Deduper deduper;
        NoSink sink;
        std::map<std::string, std::unique_ptr<CodexParser>> parsers;
        const auto steps = c["steps"];
        ASSERT_EQ(steps.size(), c["shown"].size());
        std::optional<quota::Snapshot> snapshot;
        for (std::uint32_t i = 0; i < steps.size(); ++i) {
            const auto line = steps.at(i)["line"];
            const auto file = *steps.at(i)["file"].string();
            auto& parser = parsers[file];
            if (!parser) {
                parser = std::make_unique<CodexParser>(file, deduper);
                parser->setRateLimitObserver(collector.observer());
                if (steps.at(i)["subagent"].isTrue()) {
                    parser->feed("{\"timestamp\":\"" + *line["timestamp"].string() +
                                     "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"sub\",\"thread_source\":\"subagent\"}}",
                                 sink);
                }
            }
            parser->feed(fixtures::compactJson(line), sink);
            snapshot = collector.snapshot(timeOf(line));
            const auto want = c["shown"].at(i);
            ASSERT_EQ(snapshot.has_value(), !want.isNull()) << "step " << i;
            if (snapshot) {
                EXPECT_EQ(snapshot->observedMs, timeOf(steps.at(static_cast<std::uint32_t>(*want.truncated()))["line"])) << "step " << i;
            }
        }
        ASSERT_TRUE(snapshot);
        EXPECT_EQ(snapshot->observedMs, *c["expected"]["observedMs"].truncated());
        quota_test::expectWindows(snapshot->windows, c["expected"]["windows"]);
    }
    EXPECT_EQ(one, 2);
}

TEST(CodexAccounts, TheCollectorKeepsTheAccountsWhileCodexHasOneHome) {
    CodexCollector collector;
    const auto feed = [&](const std::string& file, std::int64_t at, std::int64_t resets) {
        for (const auto& line : linesOf(file, {event(at - 1000, "{\"type\":\"task_started\"}"), tokenCount(at, 10, resets)})) collector.observe(line);
    };
    feed("/a", kNow + 10 * kMinute, kNow + kDay);
    // Another account's line of an older turn.
    const auto older = linesOf("/b", {event(kNow + kMinute, "{\"type\":\"task_started\"}"), tokenCount(kNow + 12 * kMinute, 60, kNow + 3 * kDay)});
    ASSERT_EQ(older.size(), 1u);
    EXPECT_EQ(older.front().turnMs, kNow + kMinute);
    collector.observe(older.front());
    EXPECT_EQ(collector.snapshot(kNow + 13 * kMinute)->observedMs, kNow + 12 * kMinute);
    const auto version = collector.version();
    collector.setSeveralHomes(true);
    EXPECT_GT(collector.version(), version);
    EXPECT_EQ(collector.snapshot(kNow + 13 * kMinute)->observedMs, kNow + 10 * kMinute) << "the turn that began last";
    EXPECT_EQ(collector.snapshot(kNow + 2 * kDay)->observedMs, kNow + 12 * kMinute) << "the other account's week has reset";
    collector.setSeveralHomes(false);
    EXPECT_EQ(collector.snapshot(kNow + 13 * kMinute)->observedMs, kNow + 12 * kMinute);
    collector.clear();
    EXPECT_FALSE(collector.snapshot(kNow));
}

// MARK: - What the parser tells of a line

TEST(CodexAccounts, ARolloutsCreatorComesWithItsLines) {
    const auto resets = kNow + 2 * kDay;
    const auto header = meta(kNow, ",\"creator_account_id\":\"acct-1\"");
    const auto lines = linesOf("/r", {header, event(kNow + 1000, "{\"type\":\"user_message\"}"), tokenCount(kNow + 5000, 1, resets),
                                      event(kNow + 7000, "{\"type\":\"task_started\"}"), tokenCount(kNow + 9000, 2, resets)});
    ASSERT_EQ(lines.size(), 2u);
    const CodexCreator creator{est::accountKey(est::accountSalt(), "codex", "acct-1"), kNow + 5000};
    EXPECT_EQ(lines[0].creator, creator);
    EXPECT_EQ(lines[1].creator, creator) << "with the time of the rollout's first line";
    EXPECT_EQ(lines[0].turnMs, kNow + 1000);
    EXPECT_EQ(lines[1].turnMs, kNow + 7000);
    EXPECT_EQ(lines[0].plan, "pro");
    EXPECT_EQ(lines[0].file, "/r");

    // Read from the middle, the first line seen is not the rollout's first.
    const auto tail = linesOf("/r", {tokenCount(kNow + 5000, 1, resets), header, tokenCount(kNow + 9000, 2, resets)});
    ASSERT_EQ(tail.size(), 2u);
    EXPECT_FALSE(tail[0].creator);
    EXPECT_FALSE(tail[1].creator);
    EXPECT_EQ(tail[1].turnMs, kNow + 5000) << "the first line read";

    // A sub-agent's line is no activity; an empty id names nobody.
    const auto sub = linesOf("/s", {meta(kNow, ",\"thread_source\":\"subagent\",\"creator_account_id\":\"\""), tokenCount(kNow + 5000, 1, resets)});
    ASSERT_EQ(sub.size(), 1u);
    EXPECT_FALSE(sub[0].turnMs);
    EXPECT_FALSE(sub[0].creator);
}

// MARK: - Signed in (QUOTAS 6)

namespace {

paths::OrcaCodexFolders foldersIn(const quota_test::TempDir& dir) {
    paths::OrcaCodexFolders folders;
    folders.desktop = (dir / "accounts").string();
    folders.headless = (dir / "headless").string();
    folders.shared = (dir / "shared").string();
    folders.store = folders.defaultRoot = (dir / "codex/sessions").string();
    return folders;
}

std::string authOf(const std::string& id) { return "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"account_id\":\"" + id + "\"}}"; }

std::optional<std::string> keyOf(const std::optional<std::string>& id) {
    return id ? std::optional<std::string>(est::accountKey(est::accountSalt(), "codex", *id)) : std::nullopt;
}

}  // namespace

TEST(CodexAccounts, AnyHomesSignInCounts) {
    const auto list = cases().root()["signIn"];
    ASSERT_EQ(list.size(), 5u);
    for (const auto& c : list.elements()) {
        SCOPED_TRACE(*c["name"].string());
        const quota_test::TempDir dir;
        const auto standard = dir / "codex/auth.json";
        if (const auto text = fixtures::optString(c["default"])) quota_test::writeFile(standard, *text);
        std::vector<std::string> homes;
        for (const auto& text : c["homes"].elements()) {
            const auto home = dir / ("accounts/h" + std::to_string(homes.size()) + "/home");
            fs::create_directories(home);
            if (const auto auth = fixtures::optString(text)) quota_test::writeFile(home / "auth.json", *auth);
            homes.push_back(home.string());
        }
        SignInMarker marker(SignInKind::Codex, standard.string());
        CodexHomeSignIns signIns(foldersIn(dir));
        signIns.refresh(kNow, true, &est::accountSalt());
        const bool signedIn = marker.refresh(kNow, true) || signIns.signedIn();
        EXPECT_EQ(signedIn, c["signedIn"].isTrue());

        const auto ids = c["accountIds"];
        ASSERT_EQ(ids.size(), homes.size() + 1);
        est::AccountFile account(est::AccountSource::Codex, standard.string());
        account.refresh(kNow, true, est::accountSalt());
        EXPECT_EQ(account.account() ? std::optional(account.account()->key) : std::nullopt, keyOf(fixtures::optString(ids.at(0))));
        for (std::size_t i = 0; i < homes.size(); ++i) {
            const auto key = signIns.keys().find(homes[i]);
            EXPECT_EQ(key == signIns.keys().end() ? std::nullopt : std::optional(key->second), keyOf(fixtures::optString(ids.at(static_cast<std::uint32_t>(i + 1)))))
                << homes[i];
        }
    }
}

TEST(CodexAccounts, HomesSignInsAreNeverReadThroughALinkAndTheirKeysStay) {
    const quota_test::TempDir dir;
    CodexHomeSignIns signIns(foldersIn(dir));
    signIns.refresh(kNow, true, &est::accountSalt());
    EXPECT_FALSE(signIns.signedIn());

    // Only regular files count, in real folders.
    quota_test::writeFile(dir / "elsewhere/home/auth.json", authOf("acct-x"));
    fs::create_directories(dir / "accounts/a/home");
    fs::create_symlink(dir / "elsewhere/home/auth.json", dir / "accounts/a/home/auth.json");
    fs::create_directory_symlink(dir / "elsewhere", dir / "accounts/b");
    auto now = kNow + CodexHomeSignIns::kFindIntervalMs;
    signIns.refresh(now, true, &est::accountSalt());
    EXPECT_FALSE(signIns.signedIn());
    EXPECT_TRUE(signIns.keys().empty());

    // A new home is found within 10 seconds, also one whose `sessions` is a link.
    const auto home = dir / "accounts/c/home";
    quota_test::writeFile(home / "auth.json", authOf("acct-1"));
    fs::create_directories(dir / "codex/sessions");
    fs::create_directory_symlink(dir / "codex/sessions", home / "sessions");
    now += CodexHomeSignIns::kFindIntervalMs;
    signIns.refresh(now, true, nullptr);
    EXPECT_TRUE(signIns.signedIn());
    EXPECT_TRUE(signIns.keys().empty()) << "without a salt no id is used";
    signIns.refresh(now, true, &est::accountSalt());
    EXPECT_EQ(signIns.keys(), (std::map<std::string, std::string>{{home.string(), *keyOf("acct-1")}}));

    // The key outlives the file and the home; signed in does not.
    fs::remove(home / "auth.json");
    signIns.refresh(now + 1000, true, &est::accountSalt());
    EXPECT_FALSE(signIns.signedIn());
    EXPECT_EQ(signIns.keys().size(), 1u);
    fs::remove_all(dir / "accounts");
    signIns.refresh(now + CodexHomeSignIns::kFindIntervalMs, true, &est::accountSalt());
    EXPECT_EQ(signIns.keys().size(), 1u);
    signIns.refresh(now + 2 * CodexHomeSignIns::kFindIntervalMs, false, &est::accountSalt());
    EXPECT_TRUE(signIns.keys().empty());
}

// MARK: - The accounts of lines (QUOTAS 10.1)

// One sign-in covers a rollout: its account home's in Orca, nobody's elsewhere in Orca's folders (a home that is gone) or with
// several names, else the default one.
TEST(CodexAccounts, ASignInNamesOnlyTheRolloutsItCovers) {
    const std::string orca = "/orca/codex-accounts";
    const std::vector<std::string> files = {"/c/r1", orca + "/a/home/sessions/r2", orca + "/gone/home/sessions/r3", "/c/r4"};
    const auto build = [&](std::shared_ptr<const quota::CodexHomes> homes) {
        auto engine = std::make_unique<est::Engine>(est::accountSalt(), 8, "00");
        for (std::size_t i = 0; i < files.size(); ++i) engine->add(lineOf(files[i], kNow - kHour, {week(10, 20 + 20 * static_cast<std::int64_t>(i))}));
        engine->addCodexKey(kNow - 2 * kHour, "default");
        engine->setCodexHomes(std::move(homes), {{orca + "/a/home", "home"}});
        engine->build(kNow);
        return engine;
    };
    const std::map<std::string, std::string> names{{orca + "/a/home/sessions/r4", "/c/r4"}};
    const auto several = build(homesOf({orca}, names));
    EXPECT_EQ(accountAt(*several, 20), "default");
    EXPECT_EQ(accountAt(*several, 40), "home");
    EXPECT_EQ(accountAt(*several, 60), ownKey(60));
    EXPECT_EQ(accountAt(*several, 80), ownKey(80));
    const auto shared = build(homesOf({orca}, names, true));
    EXPECT_EQ(accountAt(*shared, 20), ownKey(20)) << "an account home shares its history";
    EXPECT_EQ(accountAt(*shared, 40), "home");
    // With one home there is only the default sign-in.
    const auto one = build(std::make_shared<const quota::CodexHomes>());
    for (const auto hours : {20, 40, 60, 80}) EXPECT_EQ(accountAt(*one, hours), "default") << hours;
}

// The estimate beside the shown limits is the shown account's, not the newest line's.
TEST(CodexAccounts, TheEstimateFollowsTheShownAccount) {
    const auto build = [](std::shared_ptr<const quota::CodexHomes> homes) {
        auto engine = std::make_unique<est::Engine>(est::accountSalt(), 8, "00");
        engine->add(lineOf("/a", kNow - 10 * kMinute, {week(20, 40)}));
        engine->add(lineOf("/b", kNow - kMinute, {week(60, 90)}));
        engine->addCodexCreator("/a", {"key-a", kNow - 10 * kMinute});
        engine->addCodexCreator("/b", {"key-b", kNow - kMinute});
        engine->setCodexHomes(std::move(homes), {});
        engine->build(kNow);
        return engine;
    };
    const quota::Snapshot shown{SourceKind::Codex, kNow - 10 * kMinute, {week(20, 40)}};
    const auto several = build(homesOf({}));
    EXPECT_EQ(several->accountOf("local", "codex", &shown), "key-a");
    EXPECT_EQ(several->accountOf("local", "codex"), "key-b");
    // A line the estimate has not read yet, a minute later, is of the same window.
    const quota::Snapshot later{SourceKind::Codex, kNow - 9 * kMinute, {makeWindow(Kind::SevenDay, 21, kNow + 40 * kHour + kMinute)}};
    EXPECT_EQ(several->accountOf("local", "codex", &later), "key-a");
    const auto one = build(std::make_shared<const quota::CodexHomes>());
    EXPECT_EQ(one->accountOf("local", "codex", &shown), one->accountOf("local", "codex")) << "with one home the newest line's";
    EXPECT_EQ(one->accountOf("local", "codex"), ownKey(90)) << "and no creator names it";
}

// MARK: - Hosts (QUOTAS 10.1 Remote hosts)

TEST(CodexAccounts, AHostsLineWithoutAnAccountIsThatOfItsLongestWindow) {
    const auto accounts = [](std::optional<std::string> first) {
        est::Engine engine(est::accountSalt(), 8, "00");
        engine.add(hostLine(3, week(20, 40), std::move(first)));
        engine.add(hostLine(2, week(21, 40), std::nullopt));
        engine.add(hostLine(1, week(5, 90), std::nullopt));
        engine.build(kNow);
        std::vector<std::string> out;
        for (const auto& o : engine.observations()) out.push_back(o.account);
        return out;
    };
    const auto own = est::pairKey(est::accountSalt(), "00", "h", "codex");
    EXPECT_EQ(accounts("a"), (std::vector<std::string>{"a", "a", own}));
    EXPECT_EQ(accounts(std::nullopt), (std::vector<std::string>{own, own, own})) << "an older relay names none";
}

// An account of the host that is this computer's too is compared by its own lines, not by those of the host's others.
TEST(CodexAccounts, AHostsAccountIsComparedByItsOwnLines) {
    est::Engine engine(est::accountSalt(), 8, "00");
    engine.addCodexKey(kNow - 72 * kHour, "b");
    engine.add(lineOf("/c/r", kNow - 48 * kHour, {week(70, -24)}));
    engine.add(hostLine(3, week(20, 40), "a"));
    engine.add(hostLine(2, week(5, 150), "b"));
    engine.build(kNow);
    EXPECT_EQ(accountAt(engine, -24), "b");
    EXPECT_EQ(accountAt(engine, 40), "a");
    EXPECT_EQ(accountAt(engine, 150), "b") << "the other account's window contradicts nothing";
}

// A relay shows one account's line at a time and can go back to an earlier one, which counts once.
TEST(CodexAccounts, AHostsShownLineTellsItsAccount) {
    const quota_test::TempDir dir;
    est::Estimator estimator((dir / "quota").string());
    ASSERT_TRUE(estimator.available());
    const auto a = hostLine(3, week(20, 40), "a"), b = hostLine(2, week(60, 90), "b");
    const std::set<std::pair<std::string, std::string>> shown{{"h", "codex"}};
    const auto account = [&] { return estimator.build(kNow, shown).at("codex@h").front().account; };
    estimator.addSnapshot(a);
    EXPECT_EQ(account(), "a");
    estimator.addSnapshot(b);
    EXPECT_EQ(account(), "b");
    estimator.addSnapshot(a);
    const auto entries = estimator.build(kNow, shown).at("codex@h");
    ASSERT_EQ(entries.size(), 1u);
    EXPECT_EQ(entries.front().account, "a");
    EXPECT_EQ(entries.front().usedPercent, 20);
}

// MARK: - The estimator

// The history can hold a linked rollout under an account home's name, the live reader under ~/.codex: its lines find their
// responses and count once, and its creator names both.
TEST(CodexAccounts, ALinkedRolloutIsOneInTheHistoryAndLive) {
    const std::string stored = "/orca/a/home/sessions/r", live = "/c/sessions/r";
    const auto spent = [&](bool linked) {
        const quota_test::TempDir dir;
        est::Estimator estimator((dir / "quota").string());
        EXPECT_TRUE(estimator.available());
        estimator.setCodexEnabled(true);
        const auto limits = "{\"limit_id\":\"codex\",\"plan_type\":\"pro\",\"secondary\":{\"used_percent\":10,\"window_minutes\":10080,\"resets_at\":" +
                            std::to_string((kNow + 40 * kHour) / 1000) + "}}";
        const auto cut = kNow - 10 * kMinute;
        history::EstimateFile share;
        for (const auto end : {cut - 5 * kMinute, cut - 1000}) {
            history::EstimateResponse r;
            r.source = SourceKind::Codex;
            r.agentId = stored;
            r.startMs = end - 1000;
            r.endMs = end;
            r.model = "gpt-5.5";
            r.costMicroUsd = 1'000'000;
            r.tokens = 100;
            r.provider = "openai";
            share.responses.push_back(r);
        }
        // The first response's line is stored under both names, the second's was written after the cut.
        share.lines = {{stored, cut - 5 * kMinute + 500, limits}, {live, cut - 5 * kMinute + 500, limits}};
        share.creators[stored] = {"made", cut - 5 * kMinute + 500};
        estimator.setHistory(share, cut);
        RateLimitLine line;
        line.file = live;
        line.ts = cut + 500;
        line.windows = {week(11, 40)};
        line.plan = "pro";
        estimator.observe(line);
        std::map<std::string, std::string> names;
        if (linked) names[stored] = live;
        estimator.setCodexHomes(quota::CodexHomes{true, false, {"/orca"}, names});
        const auto entries = estimator.build(kNow, kThisCodex, quota::Snapshot{SourceKind::Codex, line.ts, line.windows}).at("codex");
        EXPECT_EQ(entries.size(), 1u);
        EXPECT_EQ(entries.front().account, "made");
        return entries.front().usedMicroUsd;
    };
    EXPECT_EQ(spent(true), 2'000'000);
    EXPECT_EQ(spent(false), 1'000'000) << "a line under another name does not find its response";
}

TEST(CodexAccounts, AHomesKeyOutlivesItAndCountsOnlyWithSeveralHomes) {
    const quota_test::TempDir dir;
    est::Estimator estimator((dir / "quota").string());
    ASSERT_TRUE(estimator.available());
    estimator.setCodexEnabled(true);
    RateLimitLine line;
    line.file = "/orca/a/home/sessions/r";
    line.ts = kNow - kMinute;
    line.windows = {week(11, 40)};
    line.creator = CodexCreator{"made", kNow - kMinute};
    estimator.observe(line);
    const auto account = [&] {
        const quota::Snapshot shown{SourceKind::Codex, line.ts, line.windows};
        return estimator.build(kNow, kThisCodex, shown).at("codex").front().account;
    };
    estimator.addCodexHomeKeys({{"/orca/a/home", "signed"}});
    EXPECT_EQ(account(), ownKey(40)) << "with one home neither the home nor the creator names it";
    estimator.setCodexHomes(quota::CodexHomes{true, false, {"/orca"}, {}});
    EXPECT_EQ(account(), "made") << "the creator before the sign-in";
    estimator.addCodexHomeKeys({});
    line.file = "/orca/a/home/sessions/s";
    line.windows = {week(11, 90)};
    line.creator.reset();
    estimator.observe(line);
    EXPECT_EQ(account(), "signed") << "the key its `auth.json` named last";
}
