#include <gtest/gtest.h>

#include <QVariantList>
#include <QVariantMap>

#include "board/board_view.hpp"
#include "strings.hpp"

// DESIGN 2c Resting rows on a board: an available board that is not previewing and has none of its agents listed
// ranks the monitor's resting rows as idle groups of one (no sub rows, no sub-agent count, no live value, no events,
// no `boards.moreGroups` line), with the highest resting score among them as the hero's 性能; a listed agent brings the
// normal ranking back at once.
using namespace agentspeed;

namespace {

constexpr std::int64_t kDay = 1'800'000'000'000;
constexpr std::int64_t kNow = kDay + 3'600'000;

Strings& english() {
    static Strings strings;
    strings.setChoice(QStringLiteral("en"));
    return strings;
}

SourceRow source(SourceKind kind, bool available = true) {
    SourceRow row;
    row.source = kind;
    row.enabled = true;
    row.available = available;
    return row;
}

AgentRow resting(const std::string& id, SourceKind kind, std::optional<double> score, std::optional<std::string> project = "proj",
                 const std::string& host = "local") {
    AgentRow row;
    row.id = id;
    row.source = kind;
    row.project = std::move(project);
    row.model = "gpt-5.5";
    row.host = host;
    row.lastLineMs = kNow - 1'200'000;
    row.effort = "high";
    AgentPerf perf;
    if (score) {
        perf.score.form = perf::Form::Resting;
        perf.score.score = score;
        perf.score.shown = perf::roundHalfAway(*score);
        perf.score.n = 12;
    }
    row.perf = perf;
    return row;
}

AgentRow listed(const std::string& id, double live) {
    AgentRow row;
    row.id = id;
    row.source = SourceKind::Codex;
    row.project = id;
    row.phase = Phase::Generating;
    row.liveOutput = live;
    row.lastLineMs = kNow - 500;
    return row;
}

// One board of every source with today's resting rows and none of its agents listed.
Snapshot idleSnapshot() {
    Snapshot snap;
    snap.nowMs = kNow;
    snap.todayStartMs = kDay;
    snap.sources = {source(SourceKind::Codex), source(SourceKind::ClaudeCode)};
    snap.scoreSets = {ScoreSet{}};
    snap.restingSets = {{resting("r1", SourceKind::Codex, 950), resting("r2", SourceKind::ClaudeCode, 1430.4), resting("r3", SourceKind::Codex, std::nullopt),
                         resting("r4", SourceKind::Codex, 1210, std::nullopt), resting("r5", SourceKind::ClaudeCode, 1499.6)}};
    return snap;
}

struct Board {
    QVariantMap tick(const Snapshot& snap, std::optional<std::vector<std::string>> hosts = std::nullopt,
                     std::optional<std::vector<SourceKind>> sources = std::nullopt) {
        BoardContext context;
        context.strings = &english();
        context.steadyMs = steady += 1000;
        context.day = QStringLiteral("2027-01-15");
        return views.compute(snap, {BoardSpec{QStringLiteral("b"), std::move(sources), std::move(hosts)}}, context, 0)
            .value(QStringLiteral("b"))
            .toMap();
    }
    BoardViews views;
    qint64 steady = 0;
};

QStringList groupIds(const QVariantMap& view) {
    QStringList out;
    for (const auto& g : view.value(QStringLiteral("groups")).toList()) out << g.toMap().value(QStringLiteral("id")).toString();
    return out;
}

}  // namespace

TEST(BoardRestingRows, RowsAreIdleGroupsOfOneAgent) {
    Board board;
    const auto view = board.tick(idleSnapshot());
    EXPECT_TRUE(view.value(QStringLiteral("resting")).toBool()) << "the board draws them without a boards.moreGroups line";
    EXPECT_EQ(groupIds(view), (QStringList{"r1", "r2", "r3", "r4", "r5"}));
    EXPECT_TRUE(view.value(QStringLiteral("events")).toList().isEmpty());
    EXPECT_EQ(view.value(QStringLiteral("generating")).toInt(), 0);
    const auto groups = view.value(QStringLiteral("groups")).toList();
    for (int i = 0; i < groups.size(); ++i) {
        const auto row = groups[i].toMap();
        SCOPED_TRACE(row.value(QStringLiteral("id")).toString().toStdString());
        EXPECT_EQ(row.value(QStringLiteral("rank")).toInt(), i + 1);
        EXPECT_EQ(row.value(QStringLiteral("phase")).toString(), QStringLiteral("idle"));
        EXPECT_EQ(row.value(QStringLiteral("subCount")).toInt(), 0);
        EXPECT_TRUE(row.value(QStringLiteral("subs")).toList().isEmpty());
        EXPECT_EQ(row.value(QStringLiteral("value")).toDouble(), 0.0);
        EXPECT_EQ(row.value(QStringLiteral("share")).toDouble(), 0.0);
        EXPECT_EQ(row.value(QStringLiteral("model")).toString(), QStringLiteral("gpt-5.5"));
        EXPECT_EQ(row.value(QStringLiteral("effort")).toString(), QStringLiteral("high"));
        EXPECT_TRUE(row.contains(QStringLiteral("card")));
    }
    EXPECT_EQ(groups[0].toMap().value(QStringLiteral("project")).toString(), QStringLiteral("proj"));
    EXPECT_EQ(groups[3].toMap().value(QStringLiteral("project")).toString(), QStringLiteral("Codex")) << "no project: the source name";
    // Each row's own 性能: its resting score, else none.
    const auto intel = [&](int i) { return groups[i].toMap().value(QStringLiteral("intel")).toMap(); };
    EXPECT_EQ(intel(0).value(QStringLiteral("shown")).toLongLong(), 950);
    EXPECT_EQ(intel(0).value(QStringLiteral("form")).toString(), QStringLiteral("resting"));
    EXPECT_EQ(intel(2).value(QStringLiteral("shown")).toLongLong(), -1);
    EXPECT_EQ(intel(2).value(QStringLiteral("form")).toString(), QStringLiteral("none"));
}

TEST(BoardRestingRows, TheHerosPerfIsTheHighestRestingScoreAmongThem) {
    Board board;
    auto view = board.tick(idleSnapshot());
    // Over all five, though only three or four fit a board with live metrics.
    auto intel = view.value(QStringLiteral("intel")).toMap();
    EXPECT_EQ(intel.value(QStringLiteral("shown")).toLongLong(), 1500);
    EXPECT_EQ(intel.value(QStringLiteral("form")).toString(), QStringLiteral("resting"));
    EXPECT_EQ(intel.value(QStringLiteral("agent")).toString(), QStringLiteral("r5"));
    EXPECT_EQ(intel.value(QStringLiteral("scored")).toLongLong(), 4);
    EXPECT_TRUE(view.contains(QStringLiteral("heroCard")));
    // The hero's value, agents and 思考 stay those of the empty set.
    EXPECT_EQ(view.value(QStringLiteral("live")).toDouble(), 0.0);
    EXPECT_EQ(view.value(QStringLiteral("thinking")).toDouble(), 0.0);

    auto snap = idleSnapshot();
    snap.restingSets = {{resting("r3", SourceKind::Codex, std::nullopt)}};
    view = board.tick(snap);
    EXPECT_EQ(groupIds(view), QStringList{"r3"});
    intel = view.value(QStringLiteral("intel")).toMap();
    EXPECT_EQ(intel.value(QStringLiteral("shown")).toLongLong(), -1);
    EXPECT_EQ(intel.value(QStringLiteral("form")).toString(), QStringLiteral("none"));
}

TEST(BoardRestingRows, AListedAgentBringsTheNormalRankingBackWithoutEvents) {
    Board board;
    auto busy = idleSnapshot();
    busy.agents = {listed("x", 40), listed("y", 10)};
    auto view = board.tick(busy);
    EXPECT_FALSE(view.value(QStringLiteral("resting")).toBool());
    EXPECT_EQ(groupIds(view), (QStringList{"x", "y"}));

    view = board.tick(idleSnapshot());
    EXPECT_TRUE(view.value(QStringLiteral("resting")).toBool());
    EXPECT_EQ(groupIds(view).size(), 5);
    EXPECT_TRUE(view.value(QStringLiteral("events")).toList().isEmpty());

    // Back at once, the groups entering at their value's place: no overtake, no new leader.
    busy.agents = {listed("y", 300), listed("x", 40)};
    busy.agents[0].project.reset();
    view = board.tick(busy);
    EXPECT_FALSE(view.value(QStringLiteral("resting")).toBool());
    EXPECT_EQ(groupIds(view), (QStringList{"y", "x"}));
    EXPECT_TRUE(view.value(QStringLiteral("events")).toList().isEmpty());
    // A group whose root has no project shows the source name, as a resting row does.
    EXPECT_EQ(view.value(QStringLiteral("groups")).toList()[0].toMap().value(QStringLiteral("project")).toString(), QStringLiteral("Codex"));
}

TEST(BoardRestingRows, OnlyAnAvailableBoardThatIsNotPreviewingShowsThem) {
    Board board;
    auto snap = idleSnapshot();
    snap.demo = true;
    EXPECT_TRUE(groupIds(board.tick(snap)).isEmpty()) << "previewing an effect";

    snap = idleSnapshot();
    for (auto& s : snap.sources) s.available = false;
    EXPECT_TRUE(groupIds(board.tick(snap)).isEmpty()) << "no source detected";
    snap.sources[0].todayOutput = 10;
    EXPECT_EQ(groupIds(board.tick(snap)).size(), 5) << "a source with output today counts as detected";

    snap = idleSnapshot();
    for (auto& s : snap.sources) s.enabled = false;
    EXPECT_TRUE(groupIds(board.tick(snap)).isEmpty()) << "every source disabled";

    // A board of a remote host: none while the host is offline.
    const std::string host = "8C0D6B0A-1111-4222-8333-00000000000A";
    snap = idleSnapshot();
    HostRow local, remote;
    local.id = local.name = "local";
    local.connected = true;
    remote.id = host;
    remote.name = "devbox";
    snap.hosts = {local, remote};
    HostSourceRow cell;
    cell.host = host;
    cell.source = SourceKind::Codex;
    cell.available = true;
    snap.hostSources = {cell};
    snap.restingSets = {{resting("h1", SourceKind::Codex, 900, "proj", host)}};
    EXPECT_TRUE(groupIds(board.tick(snap, std::vector<std::string>{host})).isEmpty());
    snap.hosts[1].connected = true;
    EXPECT_EQ(groupIds(board.tick(snap, std::vector<std::string>{host})), QStringList{"h1"});
}

TEST(BoardRestingRows, RowsFollowTheBoardsSources) {
    Board board;
    const auto view = board.tick(idleSnapshot(), std::nullopt, std::vector<SourceKind>{SourceKind::ClaudeCode});
    EXPECT_EQ(groupIds(view), (QStringList{"r2", "r5"}));
    EXPECT_EQ(view.value(QStringLiteral("intel")).toMap().value(QStringLiteral("agent")).toString(), QStringLiteral("r5"));
}
