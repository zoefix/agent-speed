#include <gtest/gtest.h>
#include <unistd.h>

#include <algorithm>
#include <filesystem>
#include <fstream>

#include "agentspeed/antigravity.hpp"
#include "agentspeed/discovery.hpp"
#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/sqlite.hpp"
#include "agentspeed/tz.hpp"
#include "fixture_support.hpp"

// METRICS 4.8: Orca's session folder, one Antigravity root of the automatic entry whose slots are stores (issue #105).
using namespace agentspeed;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kDayStart = 1792540800000;  // 2026-10-21T00:00:00Z
constexpr std::int64_t kNow = kDayStart + 43'200'000;
constexpr std::int64_t kRediscovery = 11'000;
// Two fixture conversations with distinct response keys: four responses, and one of 50 output tokens.
const std::string kMain = "antigravity-cli/conversations/3f6c2a10-8b4d-4e5f-9a1b-2c3d4e5f6a7b.db";
const std::string kCancel = "antigravity/conversations/6d8f0a2c-4e6b-4d8f-a0c2-e4f6a8b0c2d4.db";
const std::vector<std::int64_t> kMainOutputs{210, 350, 480, 1200};
const std::string kUuid = "11111111-2222-4333-8444-555555555555.db";

struct TempDir {
    fs::path path;
    TempDir() {
        std::string pattern = (fs::temp_directory_path() / "agentspeed-orca-XXXXXX").string();
        path = fs::canonical(::mkdtemp(pattern.data()));
    }
    ~TempDir() {
        std::error_code ignored;
        fs::remove_all(path, ignored);
    }
    std::string file(const std::string& name) const { return (path / name).string(); }
    void write(const std::string& name, std::string_view text = "") const {
        fs::create_directories(fs::path(file(name)).parent_path());
        std::ofstream(file(name), std::ios::binary) << text;
    }
    void folder(const std::string& name) const { fs::create_directories(file(name)); }
};

DataLocation at(const std::string& path) { return DataLocation::at(path); }

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

std::vector<std::string> nativeStores(const std::string& home) {
    return {home + "/.gemini/antigravity-cli", home + "/.gemini/antigravity", home + "/.gemini/antigravity-ide"};
}

// A copy of a fixture conversation in `<store>/conversations` that names no workspace (its trajectory removed), written
// now so that the startup backlog reads it. Returns its path.
std::string conversation(const std::string& store, const std::string& fixture) {
    const auto path = fs::path(store) / "conversations" / fs::path(fixture).filename();
    fs::create_directories(path.parent_path());
    fs::copy_file(fixtures::fixtureDir() / "antigravity" / fixture, path);
    sqlite::Connection::open(path.string(), sqlite::OpenMode::ReadWrite).execute("DELETE FROM trajectory_metadata_blob");
    return path.string();
}

// Antigravity alone, its location list `list` resolved in `home` without `$XDG_CONFIG_HOME`.
MonitorConfig configOf(const std::string& home, const LocationList& list = {DataLocation::automaticEntry()}) {
    LocationLists lists;
    lists.set(RootFamily::Antigravity, list);
    MonitorConfig config;
    config.locations = SourceLocations::resolve(lists, environmentOf({}), home);
    config.enabled = {SourceKind::Antigravity};
    return config;
}

std::vector<std::string> antigravityRootsOf(const SourceLocations& l) {
    std::vector<std::string> out;
    for (const auto& [family, path] : l.fileRoots()) {
        if (family == RootFamily::Antigravity) out.push_back(path);
    }
    return out;
}

std::vector<std::string> pathsOf(const std::vector<discovery::DiscoveredFile>& files) {
    std::vector<std::string> out;
    for (const auto& f : files) out.push_back(f.path);
    std::sort(out.begin(), out.end());
    return out;
}

std::vector<std::int64_t> outputsOf(const Monitor& monitor) {
    std::vector<std::int64_t> out;
    for (const auto& r : monitor.responses()) out.push_back(r.tokens.output);
    std::sort(out.begin(), out.end());
    return out;
}

std::string speedOf(const AgentInfo& agent) { return effort_speed::current(ModeKind::Speed, {}, {}, agent.configuredModes).mode; }

const SourceRow& antigravityRow(const Snapshot& snap) {
    return *std::find_if(snap.sources.begin(), snap.sources.end(), [](const SourceRow& r) { return r.source == SourceKind::Antigravity; });
}

}  // namespace

TEST(OrcaSessions, TheDataFolderIsXdgConfigHomeTrimmedElseDotConfig) {
    const auto data = [](std::optional<std::string> value) {
        return paths::orcaDataFolder(value ? environmentOf({{"XDG_CONFIG_HOME", *value}}) : environmentOf({}), "/home/dev");
    };
    EXPECT_EQ(data(std::nullopt), "/home/dev/.config");
    EXPECT_EQ(data(""), "/home/dev/.config");
    EXPECT_EQ(data(" \t\n"), "/home/dev/.config") << "blank";
    EXPECT_EQ(data(" /srv/cfg "), "/srv/cfg");
    EXPECT_EQ(paths::orcaSessionFolder(environmentOf({{"XDG_CONFIG_HOME", "/srv/cfg"}}), "/home/dev"), "/srv/cfg/orca/agy-sessions");
}

TEST(OrcaSessions, TheAutomaticEntryEndsWithTheSessionFolderWhetherOrNotItExists) {
    TempDir directory;
    const auto home = directory.path.string();
    const auto sessions = home + "/.config/orca/agy-sessions";
    auto folders = nativeStores(home);
    std::vector<std::string> roots;
    for (const auto& store : folders) roots.push_back(store + "/conversations");
    folders.push_back(sessions);
    roots.push_back(sessions);
    EXPECT_EQ(defaultLocations(RootFamily::Antigravity, environmentOf({{"XDG_CONFIG_HOME", " "}}), home), folders);

    const auto l = configOf(home).locations;
    EXPECT_EQ(l.antigravityRoots, roots) << "the session folder itself is the root, not a `conversations` folder below it";
    EXPECT_EQ(antigravityRootsOf(l), roots);
    EXPECT_EQ(l.orcaSessions, sessions);
    EXPECT_EQ(l.orcaConfig, home + "/.gemini/config/config.json");
    EXPECT_EQ(l.layoutOf(RootFamily::Antigravity, sessions), RootLayout::OrcaSlots);
    EXPECT_EQ(l.layoutOf(RootFamily::Antigravity, roots.front()), RootLayout::Family);
    EXPECT_EQ(l.layoutOf(RootFamily::Codex, sessions), RootLayout::Family);

    // Missing at startup; created later, it is read like a native store that appears.
    Monitor monitor(configOf(home));
    monitor.start(kNow, kDayStart);
    EXPECT_EQ(monitor.trackedFiles(), 0u);
    EXPECT_FALSE(antigravityRow(monitor.snapshot(kNow, kDayStart)).available);
    conversation(sessions + "/aa", kMain);
    EXPECT_TRUE(monitor.poll(kNow + kRediscovery, kDayStart));
    EXPECT_EQ(outputsOf(monitor), kMainOutputs);
    const auto row = antigravityRow(monitor.snapshot(kNow + kRediscovery, kDayStart));
    EXPECT_TRUE(row.available);
    EXPECT_EQ(row.path, sessions) << "the row names the session folder itself";
}

TEST(OrcaSessions, DiscoveryReadsEverySlotsConversationsAndNothingElse) {
    TempDir directory;
    const auto home = directory.path.string();
    const auto sessions = home + "/.config/orca/agy-sessions";
    const std::vector<std::string> found{conversation(sessions + "/aa", kMain), conversation(sessions + "/bb", kCancel)};
    directory.write(".config/orca/agy-sessions/bb/conversations/notes.db");
    directory.write(".config/orca/agy-sessions/bb/" + kUuid);
    directory.write(".config/orca/agy-sessions/" + kUuid);
    directory.write(".config/orca/agy-sessions/a-file");
    directory.write(".config/orca/agy-sessions/dd-backup/conversations/" + kUuid);
    directory.folder(".config/orca/agy-sessions/cc-without-conversations");
    directory.write("elsewhere/conversations/" + kUuid);
    fs::create_directory_symlink(directory.file("elsewhere"), sessions + "/ee-link");
    directory.folder(".config/orca/agy-sessions/ff");
    fs::create_directory_symlink(directory.file("elsewhere/conversations"), sessions + "/ff/conversations");
    directory.folder(".config/orca/agy-sessions/gg/conversations");
    fs::create_symlink(found.front(), sessions + "/gg/conversations/" + kUuid);

    EXPECT_EQ(pathsOf(discovery::enumerate(sessions, RootFamily::Antigravity, RootLayout::OrcaSlots)), found);

    Monitor monitor(configOf(home));
    monitor.start(kNow, kDayStart);
    EXPECT_EQ(monitor.trackedFiles(), 2u);
    EXPECT_EQ(outputsOf(monitor), (std::vector<std::int64_t>{50, 210, 350, 480, 1200}));

    auto store = history::Store::open(directory.file("history.sqlite"));
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    const std::set<SourceKind> antigravity{SourceKind::Antigravity};
    EXPECT_EQ(analyzer.run(configOf(home).locations, antigravity, TimeZone::utc(), "UTC").filesDiscovered, 2);
    std::int64_t requests = 0;
    for (const auto& day : analyzer.days(&antigravity)) requests += day.totals.requests;
    EXPECT_EQ(requests, 5);
}

// A chat started while the monitor runs gets a new slot: the session folder's rediscovery reads it, with no root of its
// own; its project is `orca` and its configured value agy's own.
TEST(OrcaSessions, ASlotCreatedWhileRunningIsReadLive) {
    TempDir directory;
    const auto home = directory.path.string();
    const auto sessions = home + "/.config/orca/agy-sessions";
    directory.write(".gemini/config/config.json", R"({"userSettings":{"vertexServiceTier":"priority"}})");
    directory.write(".config/orca/agy-sessions/config/config.json", R"({"userSettings":{"vertexServiceTier":"flex"}})");
    conversation(sessions + "/aa", kMain);
    Monitor monitor(configOf(home));
    monitor.start(kNow, kDayStart);
    EXPECT_EQ(outputsOf(monitor), kMainOutputs);

    const auto live = conversation(sessions + "/zz", kCancel);
    conversation(sessions + "/zz-backup", kCancel);
    EXPECT_TRUE(monitor.poll(kNow + kRediscovery, kDayStart));
    EXPECT_EQ(monitor.trackedFiles(), 2u) << "a `-backup` slot is never read";
    EXPECT_EQ(outputsOf(monitor), (std::vector<std::int64_t>{50, 210, 350, 480, 1200}));
    ASSERT_EQ(monitor.agents().size(), 2u);
    EXPECT_TRUE(monitor.agents().contains(live));
    for (const auto& [id, agent] : monitor.agents()) {
        EXPECT_EQ(agent.project, "orca") << id;
        EXPECT_EQ(speedOf(agent), "fast") << "~/.gemini/config/config.json, not the session folder's own";
    }
    EXPECT_EQ(antigravityRow(monitor.snapshot(kNow + kRediscovery, kDayStart)).path, sessions);
}

TEST(OrcaSessions, ASlotWithoutAWorkspaceShowsOrcaHoweverItsRootWasGiven) {
    const auto project = [](const std::string& store) { return antigravity::storeNameOf(store + "/conversations/" + kUuid); };
    EXPECT_EQ(project("/home/dev/.config/orca/agy-sessions/3f9a0c"), "orca");
    EXPECT_EQ(project("/home/dev/.gemini/antigravity-cli"), "antigravity-cli");
    EXPECT_EQ(project("/home/dev/copy/agy-sessions/3f9a0c"), "orca") << "a copied session folder";
    EXPECT_EQ(project("/home/dev/.gemini/sessions/3f9a0c"), "orca") << "Windows' cross-drive slots";
    EXPECT_EQ(project("/home/dev/other/sessions/3f9a0c"), "3f9a0c");
    EXPECT_EQ(project("/home/dev/.gemini/agy-sessions"), "agy-sessions") << "the folder itself is not a slot";
    EXPECT_EQ(antigravity::storeNameOf("C:\\Users\\dev\\.gemini\\sessions\\3f9a0c\\conversations\\" + kUuid), "orca")
        << "a remote Windows host's agent";
    EXPECT_FALSE(antigravity::storeNameOf("/home/dev/agy-sessions/3f9a0c/" + kUuid)) << "not in a `conversations` folder";
}

TEST(OrcaSessions, UserLocationsKeepTheirMeaning) {
    TempDir directory;
    const auto home = directory.path.string();
    const auto sessions = home + "/.config/orca/agy-sessions";
    const auto slot = sessions + "/aa";
    directory.write(".gemini/config/config.json", R"({"userSettings":{"vertexServiceTier":"priority"}})");
    directory.write(".config/orca/agy-sessions/config/config.json", R"({"userSettings":{"vertexServiceTier":"flex"}})");
    const auto database = conversation(slot, kMain);

    // The session folder named as a user location is a store without `conversations`: it reads nothing.
    const auto named = configOf(home, {at(sessions)});
    EXPECT_EQ(named.locations.antigravityRoots, std::vector<std::string>{sessions + "/conversations"});
    EXPECT_TRUE(named.locations.orcaSessions.empty());
    Monitor nothing(named);
    nothing.start(kNow, kDayStart);
    EXPECT_EQ(nothing.trackedFiles(), 0u);

    // A slot named as one is a store, still `orca`, whose configured value lies beside it like any store's.
    const auto store = configOf(home, {at(slot)});
    EXPECT_EQ(store.locations.antigravityRoots, std::vector<std::string>{slot + "/conversations"});
    Monitor monitor(store);
    monitor.start(kNow, kDayStart);
    ASSERT_EQ(monitor.agents().size(), 1u);
    EXPECT_EQ(monitor.agents().at(database).project, "orca");
    EXPECT_EQ(speedOf(monitor.agents().at(database)), "flex");

    // With the automatic entry too, the slot's database is read once.
    Monitor both(configOf(home, {DataLocation::automaticEntry(), at(slot)}));
    both.start(kNow, kDayStart);
    EXPECT_EQ(both.trackedFiles(), 1u);
    EXPECT_EQ(outputsOf(both), kMainOutputs);
}

TEST(OrcaSessions, SettingsNameTheSessionFolderWhenItIsFound) {
    TempDir directory;
    const auto home = directory.path.string();
    const auto sessions = home + "/.config/orca/agy-sessions";
    const auto environment = environmentOf({});
    EXPECT_EQ(automaticShown(RootFamily::Antigravity, environment, home), nativeStores(home)) << "the three native stores when none is found";

    directory.folder(".config/orca/agy-sessions");
    EXPECT_EQ(automaticShown(RootFamily::Antigravity, environment, home), std::vector<std::string>{sessions});
    const auto entry = locationEntry(RootFamily::Antigravity, DataLocation::automaticEntry(), environment, home);
    EXPECT_TRUE(entry.exists);
    EXPECT_EQ(entry.shown, (std::vector<std::pair<std::string, bool>>{{sessions, true}}));
    EXPECT_EQ(entry.reveal, sessions);

    directory.folder(".gemini/antigravity");
    EXPECT_EQ(automaticShown(RootFamily::Antigravity, environment, home), (std::vector<std::string>{home + "/.gemini/antigravity", sessions}));
}
