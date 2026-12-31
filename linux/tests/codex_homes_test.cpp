#include <gtest/gtest.h>

#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>

#include <algorithm>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <vector>

#include "agentspeed/codex_homes.hpp"
#include "agentspeed/fs_util.hpp"
#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/rollout_names.hpp"
#include "agentspeed/tz.hpp"
#include "fixture_support.hpp"

// Orca's Codex homes (METRICS 4.2, issue #139): every tree of spec/fixtures/codex-homes-expected.json built in a temporary
// folder with its links and hard links, as codex_homes_reference.py does, then read live and in the daily history and
// followed while accounts come and go.
using namespace agentspeed;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kFirstMtime = 1'764'000'000'000;  // the fixture numbers its files from here, in seconds
constexpr std::int64_t kBeforeAll = 1'763'000'000'000;   // a day that starts before every file
constexpr std::int64_t kToday = 1'796'083'200'000;       // 2026-12-01T00:00:00Z, the day of the rollouts' lines
constexpr std::int64_t kNow = kToday + 9 * 3'600'000;
constexpr std::int64_t kRediscovery = 11'000;
const std::string kAccounts = "data/orca/codex-accounts";
const std::string kStore = "home/.codex/sessions";

const fixtures::JsonFile& expected() {
    static const fixtures::JsonFile file(fixtures::fixtureDir() / "codex-homes-expected.json");
    return file;
}

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

void setMtime(const std::string& path, std::int64_t ms) {
    struct timespec times[2];
    times[0].tv_sec = times[1].tv_sec = static_cast<time_t>(ms / 1000);
    times[0].tv_nsec = times[1].tv_nsec = 0;
    ::utimensat(AT_FDCWD, path.c_str(), times, 0);
}

// A tree in a folder of its own: `home` is the user's folder, `data` Electron's app data folder.
class Tree {
public:
    explicit Tree(std::optional<std::string> codexHome = std::nullopt) {
        std::string pattern = (fs::temp_directory_path() / "agentspeed-codex-homes-XXXXXX").string();
        scratch_ = fs::canonical(::mkdtemp(pattern.data()));
        root_ = (scratch_ / "tree").string();
        fs::create_directories(root_ + "/home");
        std::map<std::string, std::string> values{{"XDG_CONFIG_HOME", path("data")}, {"OPENCLAW_STATE_DIR", path("claw")}};
        if (codexHome) values["CODEX_HOME"] = path(*codexHome);
        environment_ = environmentOf(values);
        // The monitor looks for OpenClaw's Codex homes in the process's environment.
        if (const char* before = std::getenv("OPENCLAW_STATE_DIR")) openClaw_ = before;
        ::setenv("OPENCLAW_STATE_DIR", path("claw").c_str(), 1);
    }
    ~Tree() {
        if (openClaw_) {
            ::setenv("OPENCLAW_STATE_DIR", openClaw_->c_str(), 1);
        } else {
            ::unsetenv("OPENCLAW_STATE_DIR");
        }
        std::error_code ignored;
        fs::remove_all(scratch_, ignored);
    }
    Tree(const Tree&) = delete;
    Tree& operator=(const Tree&) = delete;

    std::string path(const std::string& relative) const { return root_ + "/" + relative; }
    std::string relative(const std::string& path) const { return path.starts_with(root_ + "/") ? path.substr(root_.size() + 1) : path; }
    std::vector<std::string> relative(const std::vector<std::string>& paths) const {
        std::vector<std::string> out;
        for (const auto& p : paths) out.push_back(relative(p));
        return out;
    }
    std::string store() const { return (scratch_ / "store/history.sqlite").string(); }

    void write(const std::string& name, const std::vector<std::string>& lines, std::int64_t mtimeMs = kFirstMtime) const {
        fs::create_directories(fs::path(path(name)).parent_path());
        {
            std::ofstream out(path(name), std::ios::binary | std::ios::trunc);
            for (const auto& line : lines) out << line << "\n";
        }
        setMtime(path(name), mtimeMs);
    }
    void append(const std::string& name, const std::string& line, std::int64_t mtimeMs) const {
        {
            std::ofstream out(path(name), std::ios::binary | std::ios::app);
            out << line << "\n";
        }
        setMtime(path(name), mtimeMs);
    }
    void hardLink(const std::string& name, const std::string& target) const {
        fs::create_directories(fs::path(path(name)).parent_path());
        fs::create_hard_link(path(target), path(name));
    }
    void folder(const std::string& name) const { fs::create_directories(path(name)); }

    // The entries of the fixture: [kind, path, lines or target, order of the modification time].
    void build(const json::Value& entries) const {
        for (const auto& entry : entries.elements()) {
            const auto kind = *entry.at(0).string(), name = *entry.at(1).string();
            if (kind == "file") {
                std::vector<std::string> lines;
                for (const auto& line : entry.at(2).elements()) lines.push_back(*line.string());
                write(name, lines, kFirstMtime + 1000 * entry.at(3).truncated().value_or(0));
            } else if (kind == "folder") {
                folder(name);
            } else if (kind == "hardlink") {
                hardLink(name, *entry.at(2).string());
            } else if (kind == "link") {
                fs::create_directories(fs::path(path(name)).parent_path());
                fs::create_symlink(path(*entry.at(2).string()), path(name));
            } else if (kind == "remove") {
                fs::remove(path(name));
            } else {
                ADD_FAILURE() << "unknown entry " << kind;
            }
        }
    }

    SourceLocations locations(const LocationLists& lists = {}) const { return SourceLocations::resolve(lists, environment_, path("home")); }
    const Environment& environment() const { return environment_; }
    MonitorConfig config(const LocationLists& lists = {}) const {
        MonitorConfig config;
        config.locations = locations(lists);
        config.enabled = {SourceKind::Codex};
        return config;
    }

private:
    fs::path scratch_;
    std::string root_;
    Environment environment_;
    std::optional<std::string> openClaw_;
};

std::vector<std::string> codexRoots(const SourceLocations& locations) {
    std::vector<std::string> out;
    for (const auto& [family, path] : locations.fileRoots()) {
        if (family == RootFamily::Codex) out.push_back(path);
    }
    return out;
}

std::vector<std::string> strings(const json::Value& array) {
    std::vector<std::string> out;
    for (const auto& v : array.elements()) out.push_back(*v.string());
    return out;
}

std::map<std::string, std::string> pairs(const json::Value& object) {
    std::map<std::string, std::string> out;
    for (const auto& [name, value] : object.members()) out[name] = *value.string();
    return out;
}

// A monitor over a tree, with what it tells the quota.
struct Watched {
    const Tree& tree;
    Monitor monitor;
    std::optional<quota::CodexHomes> homes;
    int told = 0;
    std::int64_t now = kNow;
    std::int64_t today;

    Watched(const Tree& t, std::int64_t todayStart, const LocationLists& lists = {}) : tree(t), monitor(t.config(lists)), today(todayStart) {
        monitor.setTrafficEnabled(false);
        monitor.setCodexHomesObserver([this](const quota::CodexHomes& h) {
            homes = h;
            ++told;
        });
        monitor.start(now, today);
    }
    void rediscover() {
        now += kRediscovery;
        monitor.poll(now, today);
    }
    // The rollouts read.
    std::vector<std::string> read() const {
        std::vector<std::string> out;
        for (const auto& [id, agent] : monitor.agents()) out.push_back(tree.relative(id));
        return out;
    }
    std::map<std::string, std::string> skipped() const {
        std::map<std::string, std::string> out;
        for (const auto& [name, used] : homes->names) out[tree.relative(name)] = tree.relative(used);
        return out;
    }
    // Each rollout's own responses with their output.
    std::map<std::string, std::map<std::string, std::int64_t>> owners() const {
        std::map<std::string, std::map<std::string, std::int64_t>> out;
        for (const auto& r : monitor.responses()) out[tree.relative(r.agentId)][r.key] = r.tokens.output;
        return out;
    }
    std::set<std::string> keys() const {
        std::set<std::string> out;
        for (const auto& r : monitor.responses()) out.insert(r.key);
        return out;
    }
};

std::string rollout(const std::string& name) { return "2026/12/01/rollout-2026-12-01T08-00-00-" + name + ".jsonl"; }

std::string header(const std::string& id) {
    return "{\"timestamp\":\"2026-12-01T08:00:00.000Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + id + "\",\"cwd\":\"/work/atlas\"}}";
}

std::string response(const std::string& id, int minute, int output) {
    const auto at = std::string(minute < 10 ? "0" : "") + std::to_string(minute);
    return "{\"timestamp\":\"2026-12-01T08:" + at + ":05.000Z\",\"type\":\"token_usage_record\",\"payload\":{\"response_id\":\"" + id +
           "\",\"usage\":{\"input_tokens\":100,\"cached_input_tokens\":0,\"output_tokens\":" + std::to_string(output) +
           ",\"reasoning_output_tokens\":0}}}";
}

struct Days {
    std::int64_t requests = 0, output = 0;
    int agents = 0;
};

Days historyOf(history::Analyzer& analyzer, const Tree& tree) {
    analyzer.run(tree.locations(), {SourceKind::Codex}, TimeZone::utc(), "UTC");
    Days out;
    for (const auto& day : analyzer.days()) {
        out.requests += day.totals.requests;
        out.output += day.totals.output;
        out.agents += day.totals.agents;
    }
    return out;
}

}  // namespace

// MARK: - The fixture

TEST(CodexHomesFixture, EveryTreeGivesItsHomesAndEachRolloutOnce) {
    ASSERT_TRUE(expected().ok);
    const auto cases = expected().root()["cases"];
    ASSERT_EQ(cases.size(), 7u);
    for (const auto& c : cases.elements()) {
        SCOPED_TRACE(*c["why"].string());
        const auto want = c["expected"];
        const Tree tree(fixtures::optString(c["codexHome"]));
        tree.build(c["tree"]);
        const auto locations = tree.locations();
        const auto orca = locations.orcaCodex.homesNow();
        EXPECT_EQ(tree.relative(codexRoots(locations)), strings(want["roots"]));
        EXPECT_EQ(tree.relative(orca.accounts), strings(want["accounts"]));
        EXPECT_EQ(orca.sharedHistory, want["sharedHistory"].isTrue());

        const Watched watched(tree, kBeforeAll);
        auto read = strings(want["read"]);
        std::sort(read.begin(), read.end());
        EXPECT_EQ(watched.read(), read);
        ASSERT_TRUE(watched.homes);
        EXPECT_EQ(watched.skipped(), pairs(want["skipped"]));
        EXPECT_EQ(watched.homes->several, !orca.accounts.empty());
        EXPECT_EQ(watched.homes->sharedHistory, orca.sharedHistory);
        EXPECT_EQ(watched.homes->orcaFolders.empty(), !watched.homes->several) << "nothing with one home";
        const auto owners = watched.owners();
        std::size_t responses = 0;
        for (const auto& [file, held] : want["owners"].members()) {
            std::map<std::string, std::int64_t> own;
            for (const auto& [key, output] : held.members()) own[key] = *output.truncated();
            const auto got = owners.find(file);
            EXPECT_EQ(got == owners.end() ? decltype(own){} : got->second, own) << file;
            responses += own.size();
        }
        EXPECT_EQ(watched.keys().size(), responses);

        // The history reads the archives too, and nothing twice.
        auto store = history::Store::open(tree.store());
        history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
        const bool archived = c["why"].string()->starts_with("shared history");
        EXPECT_EQ(historyOf(analyzer, tree).requests, static_cast<std::int64_t>(responses) + (archived ? 1 : 0));
    }
}

TEST(CodexHomesFixture, HomesComeAndGoWhileTheMonitorRuns) {
    const auto steps = expected().root()["live"];
    ASSERT_EQ(steps.size(), 4u);
    const Tree tree;
    tree.build(steps.at(0)["do"]);
    Watched watched(tree, kBeforeAll);
    for (std::uint32_t i = 0; i < steps.size(); ++i) {
        const auto step = steps.at(i);
        SCOPED_TRACE(*step["why"].string());
        if (i > 0) {
            tree.build(step["do"]);
            watched.rediscover();
            EXPECT_FALSE(watched.monitor.restartRequested());
        }
        EXPECT_EQ(watched.read(), strings(step["read"]));
        EXPECT_EQ(watched.skipped(), pairs(step["skipped"]));
    }
    EXPECT_EQ(watched.keys(), (std::set<std::string>{"resp-1", "resp-2"})) << "a moved rollout's responses count once";
    EXPECT_EQ(tree.relative(watched.homes->orcaFolders),
              (std::vector<std::string>{kAccounts, "home/.local/share/orca/codex-accounts", "data/orca/codex-runtime-home"})) << "found or not";
}

// MARK: - While running

// Without a watcher a change is seen in the name that is read, which is the same file.
TEST(CodexHomes, AChangeUnderAnotherNameIsAChangeOfTheRolloutInUse) {
    const Tree tree;
    const auto used = kStore + "/" + rollout("a"), linked = kAccounts + "/acct-1/home/sessions/" + rollout("a");
    tree.write(used, {header("s"), response("r-1", 1, 10)});
    tree.hardLink(linked, used);
    Watched watched(tree, kBeforeAll);
    EXPECT_EQ(watched.read(), std::vector<std::string>{used});
    tree.append(linked, response("r-2", 2, 20), kFirstMtime + 60'000);
    watched.rediscover();
    EXPECT_EQ(watched.read(), std::vector<std::string>{used});
    EXPECT_EQ(watched.owners(), (std::map<std::string, std::map<std::string, std::int64_t>>{{used, {{"r-1", 10}, {"r-2", 20}}}}));
}

TEST(CodexHomes, ANewHomesHistoryIsReadByItsAge) {
    const Tree tree;
    tree.write(kStore + "/" + rollout("a"), {header("s")}, kToday + 8 * 3'600'000);
    Watched watched(tree, kToday);
    ASSERT_TRUE(watched.homes);
    EXPECT_EQ(*watched.homes, quota::CodexHomes{});
    const auto home = kAccounts + "/acct-1/home";
    const auto recent = home + "/sessions/" + rollout("new"), old = home + "/sessions/" + rollout("old");
    tree.write(recent, {header("n"), response("n-1", 1, 5)}, kToday + 8 * 3'600'000);
    tree.write(old, {header("o"), response("o-1", 2, 7)}, kToday - 86'400'000);
    tree.write(home + "/config.toml", {"service_tier = \"priority\""});
    watched.rediscover();
    EXPECT_EQ(watched.keys(), std::set<std::string>{"n-1"}) << "the old rollout starts at its end";
    ASSERT_TRUE(watched.monitor.agents().contains(tree.path(recent)));
    EXPECT_FALSE(watched.monitor.agents().at(tree.path(recent)).configuredModes.facts().empty()) << "its home's config.toml";
    EXPECT_TRUE(watched.monitor.agents().at(tree.path(kStore + "/" + rollout("a"))).configuredModes.facts().empty());

    tree.append(old, response("o-2", 3, 9), kToday + 8 * 3'600'000);
    watched.rediscover();
    EXPECT_EQ(watched.keys(), (std::set<std::string>{"n-1", "o-2"}));
}

TEST(CodexHomes, AHomeThatIsGoneLeavesWithItsRolloutsAndMayComeBack) {
    const Tree tree;
    const auto own = kStore + "/" + rollout("a"), second = kAccounts + "/acct-1/home/sessions/" + rollout("b");
    tree.write(own, {header("s"), response("r-1", 1, 10)});
    tree.write(second, {header("t"), response("r-2", 2, 20)});
    Watched watched(tree, kBeforeAll);
    EXPECT_EQ(watched.read().size(), 2u);
    EXPECT_TRUE(watched.homes->several);
    EXPECT_EQ(watched.told, 1);

    fs::rename(tree.path(kAccounts), tree.path("elsewhere"));
    watched.rediscover();
    EXPECT_EQ(watched.read(), std::vector<std::string>{own});
    EXPECT_EQ(*watched.homes, quota::CodexHomes{});
    EXPECT_EQ(watched.told, 2);
    watched.rediscover();
    EXPECT_EQ(watched.told, 2) << "told only when something changed";

    fs::rename(tree.path("elsewhere"), tree.path(kAccounts));
    watched.rediscover();
    EXPECT_EQ(watched.read().size(), 2u);
    EXPECT_TRUE(watched.homes->several);
    EXPECT_EQ(watched.keys(), (std::set<std::string>{"r-1", "r-2"})) << "read again, counted once";
}

// Orca moves an account's rollouts into ~/.codex and links the home's folder there.
TEST(CodexHomes, AMovedHistoryIsReadWhereItLiesNow) {
    const Tree tree;
    const auto sessions = kAccounts + "/acct-1/home/sessions";
    tree.write(sessions + "/" + rollout("a"), {header("s"), response("r-1", 1, 10)});
    Watched watched(tree, kBeforeAll);
    EXPECT_FALSE(watched.homes->sharedHistory);
    tree.folder("home/.codex");
    fs::rename(tree.path(sessions), tree.path(kStore));
    fs::create_directory_symlink(tree.path(kStore), tree.path(sessions));
    watched.rediscover();
    EXPECT_EQ(watched.read(), std::vector<std::string>{kStore + "/" + rollout("a")});
    EXPECT_TRUE(watched.homes->several);
    EXPECT_TRUE(watched.homes->sharedHistory);
    EXPECT_EQ(watched.keys(), std::set<std::string>{"r-1"});
}

// MARK: - One file, several names

TEST(RolloutNames, OnlyEqualNamesOfOneFileAreOne) {
    const RolloutNames::Files first{{"/a/x.jsonl", 1, 1, 7, 70}, {"/a/y.jsonl", 1, 1, 7, 71}, {"/a/z.jsonl", 1, 1, 7, 0}, {"/a/w.jsonl", 1, 1, 7, 73}};
    const RolloutNames::Files second{{"/b/sub/x.jsonl", 1, 1, 7, 70}, {"/b/x.jsonl", 1, 1, 7, 70}, {"/b/y.jsonl", 1, 1, 8, 71},
                                     {"/b/z.jsonl", 1, 1, 7, 0},      {"/b/other.jsonl", 1, 1, 7, 73}, {"/a/w.jsonl", 1, 1, 7, 73}};
    const auto nothing = [](const discovery::DiscoveredFile&) { return false; };
    using Aliases = std::map<std::string, std::string>;
    RolloutNames names;
    names.update({&first, &second}, nothing);
    EXPECT_EQ(names.aliases(), (Aliases{{"/b/sub/x.jsonl", "/a/x.jsonl"}, {"/b/x.jsonl", "/a/x.jsonl"}}))
        << "another device, an unknown identity, another name and one path of two roots are no second names";
    names.update({&second, &first}, nothing);
    EXPECT_EQ(names.aliases(), (Aliases{{"/b/x.jsonl", "/b/sub/x.jsonl"}, {"/a/x.jsonl", "/b/sub/x.jsonl"}})) << "root order, then path order";
    names.update({&first, &second}, [](const discovery::DiscoveredFile& file) { return file.path == "/b/x.jsonl"; });
    EXPECT_EQ(names.aliases(), (Aliases{{"/a/x.jsonl", "/b/x.jsonl"}, {"/b/sub/x.jsonl", "/b/x.jsonl"}})) << "a name in use stays";
    auto files = second;
    names.removeAliases(files);
    EXPECT_EQ(files.size(), second.size() - 1);
    names.update({}, nothing);
    EXPECT_TRUE(names.aliases().empty());
}

// MARK: - The daily history

TEST(CodexHomes, TheHistoryKeepsTheNameItHasStored) {
    const Tree tree;
    const auto own = kAccounts + "/acct-1/home/sessions/" + rollout("a"), linked = kStore + "/" + rollout("a");
    tree.write(own, {header("s"), response("r-1", 1, 10)});
    tree.write(kStore + "/" + rollout("b"), {header("t"), response("r-2", 2, 20)});
    auto store = history::Store::open(tree.store());
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    auto days = historyOf(analyzer, tree);
    EXPECT_EQ(days.requests, 2);
    EXPECT_EQ(days.agents, 2);

    // The earlier root's name does not take the rollout over, and what is appended counts for the stored name.
    tree.hardLink(linked, own);
    tree.append(linked, response("r-3", 3, 30), kFirstMtime + 60'000);
    days = historyOf(analyzer, tree);
    EXPECT_EQ(days.requests, 3);
    EXPECT_EQ(days.agents, 2);
    auto files = store->loadFiles();
    EXPECT_TRUE(files.contains(tree.path(own)));
    EXPECT_FALSE(files.contains(tree.path(linked)));

    // The account's name goes away: its contributions stay and own their keys, the remaining name adds only its own.
    fs::remove(tree.path(own));
    tree.append(linked, response("r-4", 4, 40), kFirstMtime + 120'000);
    days = historyOf(analyzer, tree);
    EXPECT_EQ(days.requests, 4);
    EXPECT_EQ(days.output, 100);
    files = store->loadFiles();
    EXPECT_TRUE(files.contains(tree.path(own)));
    EXPECT_TRUE(files.contains(tree.path(linked)));
}

// A home's archive is no second home, so the names of one home are not compared.
TEST(CodexHomes, TheArchiveOfOneHomeIsNoSecondHome) {
    const Tree tree;
    const auto sessions = kStore + "/" + rollout("a");
    const std::string archived = "home/.codex/archived_sessions/rollout-2026-12-01T08-00-00-a.jsonl";
    tree.write(sessions, {header("s"), response("r-1", 1, 10)});
    tree.hardLink(archived, sessions);
    auto store = history::Store::open(tree.store());
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    EXPECT_EQ(historyOf(analyzer, tree).requests, 1) << "the response's key counts once";
    EXPECT_EQ(store->loadFiles().size(), 2u) << "as before Orca's homes were read";
    // With a second home the two names are one file.
    tree.folder(kAccounts + "/acct-1/home/sessions");
    store->clear();
    history::Analyzer again(*store, std::make_shared<pricing::PriceBook>());
    EXPECT_EQ(historyOf(again, tree).requests, 1);
    EXPECT_EQ(store->loadFiles().size(), 1u);
}

// MARK: - Homes and lists

TEST(CodexHomes, TheFirst256AccountsCount) {
    const Tree tree;
    for (int i = 0; i < 258; ++i) tree.folder(kAccounts + "/a" + std::to_string(1000 + i).substr(1) + "/home");
    const auto homes = tree.locations().orcaCodex.homesNow();
    ASSERT_EQ(homes.accounts.size(), paths::kMaxOrcaAccounts);
    EXPECT_EQ(homes.accounts.back(), tree.path(kAccounts + "/a255/home"));
    EXPECT_TRUE(homes.roots.empty()) << "none has sessions yet";
    EXPECT_EQ(homes.accountFolders, std::vector<std::string>{tree.path(kAccounts)});
}

TEST(CodexHomes, NothingWithoutOrca) {
    const Tree tree;
    tree.write(kStore + "/" + rollout("a"), {header("s")});
    tree.folder("data/orca/agy-sessions");
    EXPECT_EQ(tree.locations().orcaCodex.homesNow(), paths::OrcaCodexHomes{});
    EXPECT_EQ(paths::OrcaCodexFolders{}.homesNow(), paths::OrcaCodexHomes{});
    const Watched watched(tree, kBeforeAll);
    ASSERT_TRUE(watched.homes);
    EXPECT_EQ(*watched.homes, quota::CodexHomes{});
    EXPECT_EQ(watched.read(), std::vector<std::string>{kStore + "/" + rollout("a")});
}

TEST(CodexHomes, TheFoldersFollowElectronsAppData) {
    const auto standard = paths::OrcaCodexFolders::of(environmentOf({}), "/h");
    EXPECT_EQ(standard.all(), (std::vector<std::string>{"/h/.config/orca/codex-accounts", "/h/.local/share/orca/codex-accounts",
                                                        "/h/.config/orca/codex-runtime-home"}));
    EXPECT_EQ(standard.store, "/h/.codex/sessions");
    EXPECT_EQ(standard.defaultRoot, standard.store);
    EXPECT_TRUE(standard.holds("/h/.local/share/orca/codex-accounts/a/home/sessions"));
    EXPECT_FALSE(standard.holds("/h/.config/orca/codex-accounts-old/a"));
    const auto custom = paths::OrcaCodexFolders::of(environmentOf({{"XDG_CONFIG_HOME", " /x/config "}, {"CODEX_HOME", "/w/codex"}}), "/h");
    EXPECT_EQ(custom.desktop, "/x/config/orca/codex-accounts");
    EXPECT_EQ(custom.defaultRoot, "/w/codex/sessions");
}

TEST(CodexHomes, AnAccountsSessionsAreInTheDefaultLocationAlready) {
    const Tree tree;
    const auto sessions = tree.path(kAccounts + "/acct-1/home/sessions");
    fs::create_directories(sessions);
    tree.folder(kStore);
    LocationLists lists;
    const auto automatic = automaticKeys(RootFamily::Codex, lists, tree.environment(), tree.path("home"));
    EXPECT_EQ(lists.add(sessions, RootFamily::Codex, automatic), AddOutcome::AlreadyAutomatic);
    // Added by hand before it was found: it stays listed and is read once, also when Orca's home is gone.
    lists.set(RootFamily::Codex, {DataLocation::automaticEntry(), DataLocation::at(sessions)});
    EXPECT_EQ(codexRoots(tree.locations(lists)), (std::vector<std::string>{tree.path(kStore), sessions}));
    EXPECT_FALSE(tree.locations(lists).isOrcaOnly(sessions, tree.locations().orcaCodex.homesNow()));
    // One chosen folder is narrower than the automatic entry.
    lists.set(RootFamily::Codex, {DataLocation::at(tree.path(kStore))});
    EXPECT_EQ(codexRoots(tree.locations(lists)), std::vector<std::string>{tree.path(kStore)});
}

// DESIGN 5: the default root and, below it, one line for all the accounts of a `codex-accounts` folder.
TEST(CodexHomes, SettingsNameOneFolderForAllAccounts) {
    const Tree tree;
    const auto shown = [&] { return tree.relative(automaticShown(RootFamily::Codex, tree.environment(), tree.path("home"))); };
    EXPECT_EQ(shown(), std::vector<std::string>{kStore});
    tree.folder(kAccounts + "/acct-1/home/sessions");
    tree.folder(kAccounts + "/acct-2/home");
    EXPECT_EQ(shown(), (std::vector<std::string>{kStore, kAccounts}));
    tree.folder("home/.local/share/orca/codex-accounts/server/home/sessions");
    EXPECT_EQ(shown(), (std::vector<std::string>{kStore, kAccounts, "home/.local/share/orca/codex-accounts"}));
    const auto entry = locationEntry(RootFamily::Codex, DataLocation::automaticEntry(), tree.environment(), tree.path("home"));
    ASSERT_EQ(entry.shown.size(), 3u);
    EXPECT_FALSE(entry.shown[0].second) << "~/.codex/sessions is not there";
    EXPECT_TRUE(entry.shown[1].second);
    EXPECT_TRUE(entry.exists);
    EXPECT_EQ(entry.reveal, tree.path(kAccounts));
}
