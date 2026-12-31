#include <gtest/gtest.h>

#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QSettings>

#include "orbs/orbs_store.hpp"

// DESIGN 2b Data model `tuckAtEdge`: off for a new orb and for one saved by an earlier version, a boolean or off, saved
// with its orb and never written to `visible`, copied to new orbs, kept by the target of a merge; and `tuckEdge`, the edge
// the last drag chose, remembered with the position whether the switch is on or not.
namespace {

using tuck::Edge;

OrbPosition positionFrom(const char* json) { return OrbPosition::fromJson(QJsonDocument::fromJson(QByteArray(json)).object()); }

class OrbTuck : public ::testing::Test {
protected:
    void SetUp() override { QSettings().remove(QStringLiteral("orbs")); }
    void TearDown() override { QSettings().remove(QStringLiteral("orbs")); }

    static void store(const char* json) { QSettings().setValue(QStringLiteral("orbs"), QString::fromUtf8(json)); }
    static QJsonObject saved() { return QJsonDocument::fromJson(QSettings().value(QStringLiteral("orbs")).toString().toUtf8()).object(); }
};

TEST_F(OrbTuck, ANewOrbAndOneFromAnEarlierVersionDoNotTuck) {
    EXPECT_FALSE(OrbConfig().tuckAtEdge);
    EXPECT_FALSE(OrbsStore().orbs().front().tuckAtEdge);

    store(R"({"version":1,"orbs":[{"id":"a","hideWhenIdle":true,"visible":true}],)"
          R"("layouts":{"D":{"a":{"display":"D","xAnchor":"high","x":12,"yAnchor":"fraction","y":0.3,"tuckEdge":"right"}}},"layoutOrder":["D"]})");
    OrbsStore orbs;
    const auto* orb = orbs.find(QStringLiteral("a"));
    ASSERT_NE(orb, nullptr);
    EXPECT_FALSE(orb->tuckAtEdge);
    EXPECT_TRUE(orb->hideWhenIdle);
    const auto position = orbs.position(QStringLiteral("D"), QStringLiteral("a"));
    ASSERT_TRUE(position);
    EXPECT_EQ(position->tuckEdge, Edge::Right) << "the edge a drag chose is only remembered";
}

TEST_F(OrbTuck, AValueThatIsNotABooleanReadsAsOff) {
    store(R"({"version":1,"orbs":[{"id":"a","tuckAtEdge":"yes"},{"id":"b","tuckAtEdge":"true"},{"id":"c","tuckAtEdge":1},)"
          R"({"id":"d","tuckAtEdge":null},{"id":"e","tuckAtEdge":[]},{"id":"f","tuckAtEdge":{}},{"id":"g","tuckAtEdge":true}]})");
    OrbsStore orbs;
    for (const char* id : {"a", "b", "c", "d", "e", "f"}) EXPECT_FALSE(orbs.find(QLatin1String(id))->tuckAtEdge) << id;
    EXPECT_TRUE(orbs.find(QStringLiteral("g"))->tuckAtEdge);
}

TEST_F(OrbTuck, TheSwitchIsSavedWithItsOrbAndNeverTouchesVisible) {
    store(R"({"version":1,"orbs":[{"id":"a"},{"id":"b"}]})");
    {
        OrbsStore orbs;
        OrbConfig b = *orbs.find(QStringLiteral("b"));
        b.tuckAtEdge = true;
        orbs.update(b);
        EXPECT_TRUE(orbs.find(QStringLiteral("b"))->visible);
    }
    const auto list = saved().value(QStringLiteral("orbs")).toArray();
    ASSERT_EQ(list.size(), 2);
    EXPECT_EQ(list.at(0).toObject().value(QStringLiteral("tuckAtEdge")), QJsonValue(false));
    EXPECT_EQ(list.at(1).toObject().value(QStringLiteral("tuckAtEdge")), QJsonValue(true));
    EXPECT_EQ(list.at(1).toObject().value(QStringLiteral("visible")), QJsonValue(true));

    OrbsStore reloaded;
    EXPECT_FALSE(reloaded.find(QStringLiteral("a"))->tuckAtEdge);
    OrbConfig b = *reloaded.find(QStringLiteral("b"));
    EXPECT_TRUE(b.tuckAtEdge);
    b.tuckAtEdge = false;
    reloaded.update(b);
    EXPECT_FALSE(OrbsStore().find(QStringLiteral("b"))->tuckAtEdge);
}

TEST_F(OrbTuck, AddDuplicateAndSplitCopyItAndMergeKeepsTheTargets) {
    store(R"({"version":1,"orbs":[{"id":"t","tuckAtEdge":true},{"id":"p"}]})");
    OrbsStore orbs;
    const OrbConfig tucking = *orbs.find(QStringLiteral("t"));
    const OrbConfig plain = *orbs.find(QStringLiteral("p"));
    // Add and Split make new orbs with childOf; Duplicate inserts a copy.
    EXPECT_TRUE(OrbConfig::childOf(tucking, QStringLiteral("c1")).tuckAtEdge);
    EXPECT_FALSE(OrbConfig::childOf(plain, QStringLiteral("c2")).tuckAtEdge);
    OrbConfig copy = tucking;
    copy.id = QStringLiteral("copy");
    ASSERT_TRUE(orbs.insert(copy, tucking.id));
    EXPECT_TRUE(orbs.find(QStringLiteral("copy"))->tuckAtEdge);

    // Merge keeps the target with its own switch; undo brings back every orb's.
    orbs.keepUndo();
    orbs.replaceAll({plain});
    EXPECT_FALSE(orbs.orbs().front().tuckAtEdge);
    ASSERT_TRUE(orbs.undo());
    EXPECT_TRUE(orbs.find(QStringLiteral("t"))->tuckAtEdge);
    EXPECT_TRUE(orbs.find(QStringLiteral("copy"))->tuckAtEdge);
    EXPECT_FALSE(orbs.find(QStringLiteral("p"))->tuckAtEdge);
    orbs.keepUndo();
    orbs.replaceAll({tucking});
    EXPECT_TRUE(orbs.orbs().front().tuckAtEdge);
}

TEST_F(OrbTuck, TheChosenEdgeIsKeptWithThePosition) {
    store(R"({"version":1,"orbs":[{"id":"a"}]})");
    const QString display = QStringLiteral("D"), orb = QStringLiteral("a");
    {
        OrbsStore orbs;
        OrbPosition corner;
        corner.display = display;
        corner.xAnchor = corner.yAnchor = QStringLiteral("high");
        corner.x = corner.y = 12;
        corner.tuckEdge = Edge::Bottom;
        orbs.setPosition(display, orb, corner);
    }
    const auto entry = saved().value(QStringLiteral("layouts")).toObject().value(display).toObject().value(orb).toObject();
    EXPECT_EQ(entry.value(QStringLiteral("tuckEdge")), QJsonValue(QStringLiteral("bottom")));
    EXPECT_FALSE(saved().value(QStringLiteral("orbs")).toArray().at(0).toObject().value(QStringLiteral("tuckAtEdge")).toBool());

    OrbsStore reloaded;
    auto position = reloaded.position(display, orb);
    ASSERT_TRUE(position);
    EXPECT_EQ(position->tuckEdge, Edge::Bottom);
    EXPECT_EQ(reloaded.lastPosition(orb, QStringLiteral("other"))->tuckEdge, Edge::Bottom) << "and it goes along to another arrangement";
    // Dragged away from every edge there is nothing to remember.
    position->tuckEdge.reset();
    reloaded.setPosition(display, orb, *position);
    EXPECT_FALSE(OrbsStore().position(display, orb)->tuckEdge);
}

TEST(OrbPositionTuckEdge, ReadsTheFourEdgesAndNothingElse) {
    for (const Edge edge : tuck::kEdges) {
        OrbPosition position;
        position.tuckEdge = edge;
        EXPECT_EQ(OrbPosition::fromJson(position.toJson()).tuckEdge, edge);
    }
    EXPECT_FALSE(OrbPosition().toJson().contains(QStringLiteral("tuckEdge"))) << "written only when there is one";
    for (const char* json : {R"({"x":12})", R"({"x":12,"tuckEdge":"middle"})", R"({"x":12,"tuckEdge":""})", R"({"x":12,"tuckEdge":1})",
                             R"({"x":12,"tuckEdge":null})", R"({"x":12,"tuckEdge":["left"]})"}) {
        const auto position = positionFrom(json);
        EXPECT_FALSE(position.tuckEdge) << json;
        EXPECT_DOUBLE_EQ(position.x, 12) << "the rest of the record still counts";
    }
}

}  // namespace
