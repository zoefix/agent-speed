#include <gtest/gtest.h>

#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>

#include <algorithm>
#include <cstdlib>
#include <ctime>
#include <filesystem>
#include <fstream>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/actions.hpp"
#include "agentspeed/discovery.hpp"
#include "agentspeed/file_reader.hpp"
#include "agentspeed/fs_util.hpp"
#include "agentspeed/history_analyzer.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/location_entries.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/pi_parser.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/tailer.hpp"
#include "agentspeed/tz.hpp"
#include "fixture_support.hpp"

// PI-Desktop's sessions in the Pi source (METRICS 4.13 PI-Desktop, issue #138): the shared fixtures
// (spec/fixtures/pi-desktop, pi-desktop-expected.json) like pi_desktop_reference.py, its data folder and the monitor.
using namespace agentspeed;
namespace fs = std::filesystem;

namespace {

constexpr std::int64_t kDay = 1796169600000;  // 2026-12-02T00:00:00Z, the day of the fixtures but the reporter's session
constexpr std::int64_t kNow = kDay + 20 * 3'600'000;
constexpr std::int64_t kRediscovery = 11'000;
const std::string kData = "pi-desktop/data";
// A session of the project `atlas` at the level `xhigh`.
const std::string kAtlas = "4e340009-0000-4000-8000-000000000001.jsonl";

struct TempDir {
    fs::path path;
    TempDir() {
        std::string pattern = (fs::temp_directory_path() / "agentspeed-pidesktop-XXXXXX").string();
        path = fs::canonical(::mkdtemp(pattern.data()));
    }
    ~TempDir() {
        std::error_code ignored;
        fs::remove_all(path, ignored);
    }
    TempDir(const TempDir&) = delete;
    TempDir& operator=(const TempDir&) = delete;
    std::string file(const std::string& name) const { return (path / name).string(); }
    void write(const std::string& name, std::string_view text) const {
        fs::create_directories(fs::path(file(name)).parent_path());
        std::ofstream(file(name), std::ios::binary | std::ios::trunc) << text;
    }
};

// Variables of this process, put back at the end: the monitor resolves its roots from them again while it runs.
class ProcessVariables {
public:
    explicit ProcessVariables(const std::map<std::string, std::string>& values) {
        for (const auto& [name, value] : values) {
            const char* before = std::getenv(name.c_str());
            before_[name] = before ? std::optional<std::string>(before) : std::nullopt;
            ::setenv(name.c_str(), value.c_str(), 1);
        }
    }
    ~ProcessVariables() {
        for (const auto& [name, value] : before_) value ? ::setenv(name.c_str(), value->c_str(), 1) : ::unsetenv(name.c_str());
    }
    ProcessVariables(const ProcessVariables&) = delete;
    ProcessVariables& operator=(const ProcessVariables&) = delete;

private:
    std::map<std::string, std::optional<std::string>> before_;
};

Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

struct Collector : ResponseSink {
    std::vector<std::string> order;
    std::map<std::string, ParsedResponse> latest;
    std::map<std::string, int> completions;
    void onResponse(const ParsedResponse& r, bool completion) override {
        if (!latest.contains(r.key)) order.push_back(r.key);
        latest[r.key] = r;
        completions[r.key] += completion ? 1 : 0;
    }
};

const fixtures::JsonFile& expected() {
    static const fixtures::JsonFile file(fixtures::fixtureDir() / "pi-desktop-expected.json");
    return file;
}

std::string fixturePath(const std::string& relative) { return fsx::normalize((fixtures::fixtureDir() / relative).string()); }
std::string nameOf(const std::string& path) { return fs::path(path).filename().string(); }

void setMtime(const std::string& path, std::int64_t ms) {
    struct timespec times[2];
    times[0].tv_sec = times[1].tv_sec = static_cast<time_t>(ms / 1000);
    times[0].tv_nsec = times[1].tv_nsec = 0;
    ::utimensat(AT_FDCWD, path.c_str(), times, 0);
}

// The fixtures' data folder in `folder`, its transcripts written in the order the fixtures are read.
void copyData(const std::string& folder) {
    fs::create_directories(fs::path(folder).parent_path());
    fs::copy(fixtures::fixtureDir() / kData, folder, fs::copy_options::recursive);
    std::int64_t second = 0;
    for (const auto& name : expected().root()["order"].elements()) setMtime(folder + "/sessions/" + nameOf(*name.string()), kDay + ++second * 1000);
}

void expectResponse(const ParsedResponse& r, const json::Value& want) {
    SCOPED_TRACE(r.key);
    EXPECT_EQ(r.key, *want["key"].string());
    EXPECT_EQ(r.source, SourceKind::Pi);
    EXPECT_EQ(r.startMs, fixtures::optInt(want["startMs"]));
    EXPECT_EQ(r.endMs, *want["endMs"].truncated());
    EXPECT_EQ(r.firstMs, fixtures::optInt(want["firstMs"]));
    EXPECT_EQ(r.model, fixtures::optString(want["model"]));
    EXPECT_EQ(r.provider, fixtures::optString(want["provider"]));
    EXPECT_EQ(r.tokens.input, *want["input"].truncated());
    EXPECT_EQ(r.tokens.cachedInput, *want["cachedInput"].truncated());
    EXPECT_EQ(r.tokens.cacheWriteInput, *want["cacheWriteInput"].truncated());
    EXPECT_EQ(r.tokens.cacheWrite1hInput, *want["cacheWrite1hInput"].truncated());
    EXPECT_EQ(r.tokens.output, *want["output"].truncated());
    EXPECT_EQ(r.tokens.reasoning, *want["reasoning"].truncated());
    EXPECT_EQ(r.final, want["final"].isTrue());
    EXPECT_EQ(r.fast, want["fast"].isTrue());
}

void expectResponses(const Collector& sink, const json::Value& want) {
    const auto wanted = want.elements();
    ASSERT_EQ(sink.order.size(), wanted.size());
    for (std::size_t i = 0; i < wanted.size(); ++i) expectResponse(sink.latest.at(sink.order[i]), wanted[i]);
}

void expectActions(const work::ActionReader& reader, const json::Value& want) {
    const auto wanted = want.elements();
    ASSERT_EQ(reader.actions().size(), wanted.size());
    for (std::size_t i = 0; i < wanted.size(); ++i) {
        SCOPED_TRACE("action " + std::to_string(i));
        const auto& a = reader.actions()[i];
        EXPECT_EQ(a.tool, *wanted[i]["tool"].string());
        EXPECT_EQ(a.digest, *wanted[i]["digest"].string());
        EXPECT_EQ(a.callMs, *wanted[i]["callMs"].truncated());
        EXPECT_EQ(a.resultMs, fixtures::optInt(wanted[i]["resultMs"]));
        EXPECT_EQ(a.failed, wanted[i]["failed"].isBool() ? std::optional<bool>(wanted[i]["failed"].isTrue()) : std::nullopt);
        EXPECT_EQ(a.model, fixtures::optString(wanted[i]["model"]));
    }
}

// Reads the fixtures of `order` before `until` with one dedupe set, as the reference does before it looks at one file.
void readBefore(const std::string& until, Deduper& deduper) {
    for (const auto& entry : expected().root()["order"].elements()) {
        const auto name = *entry.string();
        if (name == until) return;
        const auto parser = PiParser::forPath(fixturePath(name), deduper);
        Collector sink;
        readWholeFile(fixturePath(name), [&](std::string_view line) { parser->feed(line, sink); });
    }
}

// An assistant row that ends a turn, with its own operation id.
std::string answer(const std::string& id, const std::string& createdAt, int output) {
    return R"({"type":"message","role":"assistant","id":")" + id + R"(","createdAt":")" + createdAt +
           R"(","meta":{"status":"complete","modelId":"nova-large","responseDurationMs":1000,"usage":{"inputTokens":100,"outputTokens":)" +
           std::to_string(output) + R"(,"cacheReadTokens":0,"cacheWriteTokens":0,"operationId":")" + id +
           R"x("}},"blocks":[{"type":"text","text":"(never read)"}]})x" + "\n";
}

std::string effortOf(const AgentInfo& agent) { return effort_speed::current(ModeKind::Effort, agent.modes, agent.sessionModes, agent.configuredModes).mode; }

}  // namespace

// MARK: - The shared fixtures

TEST(PiDesktopFixture, TheDataFolder) {
    int cases = 0;
    for (const auto& c : expected().root()["dataFolders"].elements()) {
        // The rules are one on macOS and Linux but for the folder of the pointer, which Linux takes from its own place.
        if (c["platform"].equals("windows")) continue;
        ++cases;
        SCOPED_TRACE(*c["why"].string());
        TempDir temp;
        const auto home = temp.path.string() + *c["home"].string();
        std::map<std::string, std::string> values;
        for (const auto& [name, value] : c["env"].members()) values[name] = (name == "XDG_CONFIG_HOME" ? temp.path.string() : "") + *value.string();
        const auto environment = environmentOf(values);
        const auto pointer = paths::PiDesktopHome::of(environment, home).pointer;
        if (c["platform"].equals("linux")) {
            EXPECT_EQ(pointer, temp.path.string() + *c["pointerPath"].string());
        }
        if (!c["pointer"].isNull()) {
            fs::create_directories(fs::path(pointer).parent_path());
            std::ofstream(pointer) << fixtures::compactJson(c["pointer"]);
        }
        const auto data = *c["data"].string();
        const bool isInHome = data.starts_with(*c["home"].string());
        EXPECT_EQ(paths::piDesktopRoot(environment, home), (isInHome ? temp.path.string() : "") + data + "/sessions");
    }
    EXPECT_GE(cases, 9);
}

// The pointer counts only as a regular file of at most 1 MiB; it is read again at every call.
TEST(PiDesktopFixture, TheRelocationPointer) {
    TempDir temp;
    const auto home = temp.path.string();
    const auto root = [&] { return paths::piDesktopRoot(environmentOf({}), home); };
    const auto inHome = home + "/.pi-desktop/sessions", moved = home + "/moved/sessions";
    const std::string pointer = ".config/PI-Desktop/storage-location.json";
    const auto document = R"({"version":1,"roots":{"data":")" + home + R"(/moved"},"backups":[]})";
    EXPECT_EQ(root(), inHome);
    temp.write(pointer, document);
    EXPECT_EQ(root(), moved);
    temp.write(pointer, "\xEF\xBB\xBF" + document);
    EXPECT_EQ(root(), moved) << "a leading byte order mark";
    temp.write(pointer, document.substr(0, document.size() - 1));
    EXPECT_EQ(root(), inHome) << "not JSON";
    temp.write(pointer, document + std::string(1 << 20, ' '));
    EXPECT_EQ(root(), inHome) << "too large";
    fs::remove(temp.file(pointer));
    temp.write("elsewhere.json", document);
    fs::create_symlink(temp.file("elsewhere.json"), temp.file(pointer));
    EXPECT_EQ(root(), inHome) << "a symbolic link";
}

TEST(PiDesktopFixture, LocationsAndDiscovery) {
    const auto base = fixturePath(".");
    for (const auto& [location, want] : expected().root()["locations"].members()) {
        EXPECT_EQ(userRoot(fixturePath(location), RootFamily::Pi), fixturePath(*want.string())) << location;
    }
    EXPECT_EQ(locationKey(fixturePath(kData), RootFamily::Pi), locationKey(fixturePath(kData + "/sessions"), RootFamily::Pi))
        << "a data folder and its sessions folder are one location";
    for (const auto& [location, want] : expected().root()["discover"].members()) {
        SCOPED_TRACE(location);
        std::vector<std::string> found, wanted;
        for (const auto& file : discovery::enumerate(userRoot(fixturePath(location), RootFamily::Pi), RootFamily::Pi)) {
            found.push_back(file.path.substr(base.size() + 1));
        }
        for (const auto& name : want.elements()) wanted.push_back(*name.string());
        std::sort(found.begin(), found.end());
        EXPECT_EQ(found, wanted);
    }
    for (const auto& name : expected().root()["strays"].elements()) {
        EXPECT_FALSE(discovery::isTranscriptName(nameOf(*name.string()), RootFamily::Pi)) << *name.string();
    }
    EXPECT_TRUE(discovery::isTranscriptName("a.revisions.jsonl", RootFamily::Omp)) << "only under Pi's roots";
}

// Every file in the fixtures' order with one dedupe set: its format, state, responses, actions and what `pi.sqlite` knows.
TEST(PiDesktopFixture, EveryFileMatchesTheReference) {
    ASSERT_TRUE(expected().ok);
    std::map<std::string, std::vector<json::Value>> traces;
    for (const auto& t : expected().root()["traces"].elements()) traces[*t["file"].string()].push_back(t);
    Deduper deduper;
    std::size_t traced = 0;
    for (const auto& entry : expected().root()["order"].elements()) {
        const auto name = *entry.string();
        SCOPED_TRACE(name);
        const auto path = fixturePath(name);
        const auto parser = PiParser::forPath(path, deduper);
        work::ActionReader actions(path, 0);
        parser->setLineObserver(&actions);
        Collector sink;
        std::int64_t physical = 0;
        readWholeFile(path, [&](std::string_view line) {
            parser->feed(line, sink);
            ++physical;
            for (const auto& t : traces[name]) {
                if (*t["afterLine"].truncated() != physical) continue;
                SCOPED_TRACE("after line " + std::to_string(physical));
                EXPECT_EQ(phaseId(parser->phase()), *t["phase"].string());
                EXPECT_EQ(parser->phaseSinceMs(), fixtures::optInt(t["phaseSinceMs"]));
                EXPECT_EQ(parser->inFlightStartMs(), fixtures::optInt(t["inFlightStartMs"]));
                ++traced;
            }
        });
        const auto want = expected().root()["files"][name];
        const bool isDesktop = expected().root()["formats"][name].isTrue();
        EXPECT_EQ(parser->isPiDesktop(), isDesktop);
        session_modes::PiDesktopSession session;
        if (isDesktop) {
            const auto id = fs::path(path).stem().string();
            const auto read = session_modes::piDesktop(paths::piDesktopDatabaseOf(path), {id});
            if (const auto it = read.find(id); it != read.end()) session = it->second;
        }
        EXPECT_EQ(sourceId(parser->source()), *want["source"].string());
        EXPECT_EQ(session.project ? session.project : parser->project(), fixtures::optString(want["project"]));
        EXPECT_EQ(parser->cwdPath().has_value(), !isDesktop) << "the agent process does not run in the project's folder";
        EXPECT_EQ(parser->model(), fixtures::optString(want["model"]));
        EXPECT_EQ(parser->isSubagent(), want["isSubagent"].isTrue());
        EXPECT_EQ(parser->link().parentThreadId, std::nullopt);
        EXPECT_EQ(phaseId(parser->phase()), *want["phase"].string());
        if (want["phaseSinceMs"].valid()) {
            EXPECT_EQ(parser->phaseSinceMs(), fixtures::optInt(want["phaseSinceMs"]));
        }
        EXPECT_EQ(parser->inFlightStartMs(), fixtures::optInt(want["inFlightStartMs"]));
        EXPECT_EQ(parser->lastLineMs(), fixtures::optInt(want["lastLineMs"]));
        EXPECT_EQ(parser->malformedLines(), *want["malformedLines"].truncated());
        fixtures::expectCurrent(parser->modes(), session.modes, {}, want);
        expectResponses(sink, want["responses"]);
        for (const auto& [key, modes] : want["responseModes"].members()) {
            SCOPED_TRACE(key);
            ASSERT_TRUE(sink.latest.contains(key));
            fixtures::expectModes(sink.latest[key].modes, modes);
        }
        for (const auto& [key, count] : sink.completions) EXPECT_EQ(count, 1) << key;
        expectActions(actions, want["actions"]);
    }
    EXPECT_EQ(traced, expected().root()["traces"].size());
}

// Reading that starts inside a file takes its first line first, which decides the format.
TEST(PiDesktopFixture, AReadThatStartsInsideAFile) {
    for (const auto& t : expected().root()["tailReads"].elements()) {
        const auto name = *t["file"].string();
        SCOPED_TRACE(name);
        Deduper deduper;
        readBefore(name, deduper);
        const auto path = fixturePath(name);
        const auto parser = PiParser::forPath(path, deduper);
        const auto tailer = makeTailer(RootFamily::Pi, path);
        tailer->startAt(*t["offset"].truncated(), Alignment::SkipPartialLine);
        Collector sink;
        tailer->read(*parser, sink);
        EXPECT_TRUE(parser->isPiDesktop());
        EXPECT_EQ(phaseId(parser->phase()), *t["phase"].string());
        EXPECT_EQ(parser->inFlightStartMs(), fixtures::optInt(t["inFlightStartMs"]));
        EXPECT_EQ(parser->lastLineMs(), fixtures::optInt(t["lastLineMs"]));
        std::vector<std::string> keys;
        for (const auto& key : t["responseKeys"].elements()) keys.push_back(*key.string());
        EXPECT_EQ(sink.order, keys);
    }
}

// PI-Desktop renames a new file over a transcript whenever an earlier row changes: read from the start with the same dedupe
// set, its keys are updates and its actions carry on.
TEST(PiDesktopFixture, AReplacedTranscript) {
    TempDir temp;
    for (const auto& c : expected().root()["rewrites"].elements()) {
        const auto name = *c["file"].string();
        SCOPED_TRACE(name);
        Deduper deduper;
        readBefore(name, deduper);
        const auto path = temp.file(nameOf(name));
        fs::copy_file(fixtures::fixtureDir() / *c["before"].string(), path);
        const auto parser = PiParser::forPath(path, deduper);
        work::ActionReader actions(path, 0);
        int results = 0;
        actions.setResultHandler([&](const work::Action&) { ++results; });
        parser->setLineObserver(&actions);
        const auto tailer = makeTailer(RootFamily::Pi, path);
        Collector sink;
        tailer->startAt(0);
        EXPECT_FALSE(tailer->read(*parser, sink).wasReset);
        EXPECT_EQ(phaseId(parser->phase()), *c["phaseBefore"].string());
        const auto held = actions.actions().size();
        const auto delivered = results;
        ASSERT_GT(held, 0u);

        fs::copy_file(fixtures::fixtureDir() / name, temp.file("next.tmp"));
        fs::rename(temp.file("next.tmp"), path);
        EXPECT_TRUE(tailer->read(*parser, sink).wasReset);
        EXPECT_TRUE(parser->isPiDesktop());
        EXPECT_EQ(phaseId(parser->phase()), *c["phase"].string());
        EXPECT_EQ(parser->model(), fixtures::optString(c["model"]));
        expectResponses(sink, c["responses"]);
        for (const auto& [key, count] : sink.completions) EXPECT_EQ(count, 1) << key << ": a row read again is an update";
        EXPECT_EQ(actions.actions().size(), held) << "the same tool rows";
        EXPECT_EQ(results, delivered) << "a result read again is not delivered twice";
        if (c["actions"].isArray()) expectActions(actions, c["actions"]);
        if (c["toolResults"].valid()) {
            EXPECT_EQ(results, *c["toolResults"].truncated());
        }
    }
}

// MARK: - Rules one by one

TEST(PiDesktopParser, OnlyTheFirstLineDecidesTheFormat) {
    const std::string desktop = R"({"type":"session","schema":2,"sessionId":"s-1","createdAt":"2026-12-02T09:00:00.000Z"})";
    const std::string native = R"({"type":"session","version":3,"id":"s-1","timestamp":"2026-12-02T09:00:00.000Z","cwd":"/w/atlas"})";
    const auto formatOf = [&](const std::vector<std::string>& lines) {
        Deduper deduper;
        PiParser parser("/s.jsonl", deduper, std::nullopt);
        Collector sink;
        for (const auto& line : lines) parser.feed(line, sink);
        return parser.isPiDesktop();
    };
    EXPECT_TRUE(formatOf({desktop}));
    EXPECT_TRUE(formatOf({R"({"type":"storage","version":1})", answer("a-1", "2026-12-02T09:00:01.000Z", 10)}));
    EXPECT_TRUE(formatOf({desktop, native})) << "a second header is ignored";
    EXPECT_FALSE(formatOf({native}));
    EXPECT_FALSE(formatOf({native, desktop}));
    EXPECT_FALSE(formatOf({"not json", desktop}));
    EXPECT_FALSE(formatOf({R"({"type":"session","sessionId":7})", desktop})) << "no string";
    EXPECT_FALSE(formatOf({}));
}

// A transcript is one main session wherever it lies, also in a folder that looks like a Pi package's sub-agents.
TEST(PiDesktopParser, ATranscriptHasNoParent) {
    TempDir temp;
    temp.write("s-1.jsonl", R"({"type":"session","version":3,"id":"s-1","timestamp":"2026-12-02T09:00:00.000Z"})" "\n");
    const auto child = temp.file("s-1/s-2.jsonl");
    Deduper deduper;
    const auto parser = PiParser::forPath(child, deduper);
    EXPECT_TRUE(parser->isSubagent()) << "until its first line says otherwise";
    Collector sink;
    parser->feed(R"({"type":"session","schema":2,"sessionId":"s-2","createdAt":"2026-12-02T09:00:00.000Z"})", sink);
    EXPECT_FALSE(parser->isSubagent());
    EXPECT_EQ(parser->link().parentThreadId, std::nullopt);
    EXPECT_EQ(parser->project(), "pi-desktop");
}

TEST(PiDesktopSessions, ADatabaseWithoutATableOrBehindALinkGivesWhatItHas) {
    TempDir temp;
    fs::create_directories(temp.path / "data");
    sqlite::Connection::open(temp.file("data/pi.sqlite"), sqlite::OpenMode::ReadWrite)
        .execute("CREATE TABLE sessions (id TEXT PRIMARY KEY, project_id INTEGER, thinking_level TEXT);"
                 "INSERT INTO sessions VALUES ('s-1', 1, 'high'), ('s-2', NULL, 'omit'), ('s-3', NULL, NULL)");
    const auto read = session_modes::piDesktop(temp.file("data/pi.sqlite"), {"s-1", "s-2", "s-3", "s-4"});
    ASSERT_EQ(read.size(), 1u) << "no projects table: the level alone; `omit` and NULL name none";
    EXPECT_EQ(read.at("s-1").project, std::nullopt);
    EXPECT_EQ(effort_speed::current(ModeKind::Effort, read.at("s-1").modes).mode, "high");
    fs::create_symlink(temp.file("data/pi.sqlite"), temp.file("pi.sqlite"));
    EXPECT_TRUE(session_modes::piDesktop(temp.file("pi.sqlite"), {"s-1"}).empty()) << "never a symbolic link";
    EXPECT_TRUE(session_modes::piDesktop(temp.file("none.sqlite"), {"s-1"}).empty());
}

// MARK: - Locations

TEST(PiDesktopLocations, TheAutomaticEntryAndTheSameLocations) {
    TempDir temp;
    const auto home = temp.path.string();
    const auto environment = environmentOf({});
    copyData(home + "/.pi-desktop");
    copyData(home + "/other");
    const auto own = home + "/.pi/agent/sessions", desktop = home + "/.pi-desktop/sessions";
    const auto piRootsOf = [&](const LocationLists& lists) {
        std::vector<std::string> out;
        for (const auto& [family, path] : SourceLocations::resolve(lists, environment, home).fileRoots()) {
            if (family == RootFamily::Pi) out.push_back(path);
        }
        return out;
    };
    EXPECT_EQ(piRootsOf({}), (std::vector<std::string>{own, desktop}));
    const auto automatic = automaticKeys(RootFamily::Pi, LocationLists(), environment, home);
    LocationLists lists;
    EXPECT_EQ(lists.add(home + "/.pi-desktop", RootFamily::Pi, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(desktop, RootFamily::Pi, automatic), AddOutcome::AlreadyAutomatic);
    EXPECT_EQ(lists.add(home + "/other", RootFamily::Pi, automatic), AddOutcome::Added);
    EXPECT_EQ(lists.add(home + "/other/sessions", RootFamily::Pi, automatic), AddOutcome::AlreadyListed);
    EXPECT_EQ(piRootsOf(lists), (std::vector<std::string>{own, desktop, home + "/other/sessions"}));

    // Settings name what is there: PI-Desktop's folder alone, then both; Pi's own when neither is.
    EXPECT_EQ(automaticShown(RootFamily::Pi, environment, home), std::vector<std::string>{desktop});
    EXPECT_TRUE(locationEntry(RootFamily::Pi, DataLocation::automaticEntry(), environment, home).exists);
    fs::create_directories(own);
    EXPECT_EQ(automaticShown(RootFamily::Pi, environment, home), (std::vector<std::string>{own, desktop}));
    EXPECT_EQ(automaticShown(RootFamily::Pi, environment, home + "/empty"), std::vector<std::string>{home + "/empty/.pi/agent/sessions"});
}

// MARK: - The monitor and the history

class PiDesktopMonitor : public ::testing::Test {
protected:
    void SetUp() override { copyData(data()); }

    std::string home() const { return temp_.path.string(); }
    std::string data() const { return temp_.file(".pi-desktop"); }
    MonitorConfig config(const LocationList& list = {DataLocation::automaticEntry()}) const {
        LocationLists lists;
        lists.set(RootFamily::Pi, list);
        MonitorConfig config;
        config.locations = SourceLocations::resolve(lists, processEnvironment(), home());
        config.enabled = {SourceKind::Pi};
        return config;
    }
    static std::size_t expectedResponses() {
        std::size_t total = 0;
        for (const auto& [name, file] : expected().root()["files"].members()) total += file["responses"].size();
        return total;
    }
    void movePointer(const std::string& folder) const {
        temp_.write(".config/PI-Desktop/storage-location.json", R"({"version":1,"roots":{"data":")" + folder + R"("},"backups":[]})");
    }

    TempDir temp_;
    ProcessVariables variables_{{{"HOME", temp_.path.string()},
                                 {"XDG_CONFIG_HOME", ""},
                                 {"PI_DESKTOP_DATA_DIR", ""},
                                 {"PI_CODING_AGENT_DIR", ""},
                                 {"PI_CODING_AGENT_SESSION_DIR", ""}}};
};

TEST_F(PiDesktopMonitor, ReadsTheSessionsWithTheirProjectAndEffort) {
    Monitor monitor(config());
    monitor.start(kNow, kDay);
    EXPECT_EQ(monitor.responses().size(), expectedResponses());
    EXPECT_TRUE(monitor.takeCompletions().empty()) << "the startup backlog raises no events";
    const auto id = data() + "/sessions/" + kAtlas;
    ASSERT_TRUE(monitor.agents().contains(id));
    EXPECT_EQ(monitor.agents().at(id).project, "atlas");
    EXPECT_EQ(effortOf(monitor.agents().at(id)), "xhigh");
    EXPECT_EQ(monitor.cwdOf(id), std::nullopt);
    // Ten sessions of the day; the reporter's is of January.
    EXPECT_EQ(monitor.sessionCount(SourceKind::Pi, kDay), 10);

    // The database's values are read again when it changes, at the next rediscovery.
    sqlite::Connection::open(data() + "/pi.sqlite", sqlite::OpenMode::ReadWrite)
        .execute("UPDATE sessions SET thinking_level = 'low', project_id = NULL WHERE id = '" + fs::path(kAtlas).stem().string() + "'");
    monitor.poll(kNow + kRediscovery, kDay);
    EXPECT_EQ(monitor.agents().at(id).project, "pi-desktop") << "a session without a project";
    EXPECT_EQ(effortOf(monitor.agents().at(id)), "low");
}

// The user moves the data while the app runs: the folder it left is a backup, so only the new one is read, and nothing
// counts twice.
TEST_F(PiDesktopMonitor, FollowsTheDataWhenItMoves) {
    Monitor monitor(config());
    monitor.start(kNow, kDay);
    const auto today = monitor.snapshot(kNow, kDay).todayRequests;
    ASSERT_GT(today, 0);
    const auto moved = temp_.file("moved");
    fs::copy(data(), moved, fs::copy_options::recursive);
    std::ofstream(moved + "/sessions/" + kAtlas, std::ios::app) << answer("after-move", "2026-12-02T19:59:00.000Z", 77);
    movePointer(moved);
    monitor.poll(kNow + kRediscovery, kDay);
    for (const auto& [id, info] : monitor.agents()) EXPECT_TRUE(id.starts_with(moved + "/")) << id;
    EXPECT_FALSE(monitor.agents().empty());
    EXPECT_EQ(monitor.agents().at(moved + "/sessions/" + kAtlas).project, "atlas");
    EXPECT_EQ(monitor.snapshot(kNow + kRediscovery, kDay).todayRequests, today + 1) << "only the row written since";

    // Back in the default folder: that one is read again, the other one no more.
    fs::remove(temp_.file(".config/PI-Desktop/storage-location.json"));
    monitor.poll(kNow + 2 * kRediscovery, kDay);
    for (const auto& [id, info] : monitor.agents()) EXPECT_TRUE(id.starts_with(data() + "/")) << id;
    EXPECT_FALSE(monitor.agents().empty());
    EXPECT_EQ(monitor.snapshot(kNow + 2 * kRediscovery, kDay).todayRequests, today + 1);
}

// A folder the user listed stays when PI-Desktop's data moves away from it.
TEST_F(PiDesktopMonitor, AListedFolderStays) {
    Monitor monitor(config({DataLocation::automaticEntry(), DataLocation::at(data())}));
    monitor.start(kNow, kDay);
    fs::create_directories(temp_.path / "moved/sessions");
    movePointer(temp_.file("moved"));
    monitor.poll(kNow + kRediscovery, kDay);
    EXPECT_TRUE(monitor.agents().contains(data() + "/sessions/" + kAtlas));
}

TEST_F(PiDesktopMonitor, TheHistoryCountsEveryCallOnce) {
    EXPECT_EQ(history::Analyzer::kVersion, 8) << "stored Pi files are read again for PI-Desktop's format";
    std::map<std::string, std::pair<std::int64_t, std::int64_t>> want, got;
    const history::DayLabeler labeler(TimeZone::utc());
    for (const auto& [name, file] : expected().root()["files"].members()) {
        for (const auto& r : file["responses"].elements()) {
            auto& day = want[*labeler.label(*r["endMs"].truncated())];
            ++day.first;
            day.second += *r["output"].truncated();
        }
    }
    const auto daysOf = [](const history::Analyzer& analyzer) {
        std::map<std::string, std::pair<std::int64_t, std::int64_t>> out;
        for (const auto& day : analyzer.days()) out[day.key.day] = {day.totals.requests, day.totals.output};
        return out;
    };
    const auto locations = config().locations;
    fs::create_directories(temp_.path / "store");
    const auto store = history::Store::open(temp_.file("store/history.sqlite"));
    history::Analyzer analyzer(*store, std::make_shared<pricing::PriceBook>());
    const std::set<SourceKind> only{SourceKind::Pi};
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").filesAnalyzed, 11);
    EXPECT_EQ(daysOf(analyzer), want);
    std::int64_t tools = 0;
    for (const auto& record : analyzer.perfRecords()) tools += record.record.toolN;
    EXPECT_GT(tools, 0);

    // The next analysis follows the data to its new folder, where the same calls add nothing.
    const auto moved = temp_.file("moved");
    fs::copy(data(), moved, fs::copy_options::recursive);
    std::ofstream(moved + "/sessions/" + kAtlas, std::ios::app) << answer("after-move", "2026-12-02T19:59:00.000Z", 77);
    movePointer(moved);
    EXPECT_EQ(analyzer.run(locations, only, TimeZone::utc(), "UTC").filesAnalyzed, 11);
    ++want["2026-12-02"].first;
    want["2026-12-02"].second += 77;
    EXPECT_EQ(daysOf(analyzer), want);
}
