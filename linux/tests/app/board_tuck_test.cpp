#include <gtest/gtest.h>

#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QSettings>

#include "board/board_store.hpp"

// DESIGN 2c Data model `tuckAtEdge`: as an orb's, off for a new board and for one saved by an earlier version; and the
// edge the last drag chose, kept with the board's position whether the switch is on or not.
namespace {

using tuck::Edge;

const QString kTuck = QStringLiteral("tuckAtEdge");

class BoardTuckSwitch : public ::testing::Test {
protected:
    void SetUp() override { QSettings().remove(QStringLiteral("boards")); }
    void TearDown() override { QSettings().remove(QStringLiteral("boards")); }

    static void store(const char* json) { QSettings().setValue(QStringLiteral("boards"), QByteArray(json)); }
    static QJsonObject saved() { return QJsonDocument::fromJson(QSettings().value(QStringLiteral("boards")).toByteArray()).object(); }
    static bool tucks(const BoardStore& boards, const QString& id) { return boards.board(id).value(kTuck).toBool(); }
};

TEST_F(BoardTuckSwitch, ABoardFromAnEarlierVersionDoesNotTuck) {
    store(R"({"version":1,"boards":[{"id":"b","style":"neon","fadeWhenIdle":true}],"positions":{"b":{"x":-300,"y":40}}})");
    BoardStore boards;
    const auto board = boards.board(QStringLiteral("b"));
    ASSERT_TRUE(board.contains(kTuck));
    EXPECT_EQ(board.value(kTuck).typeId(), QMetaType::Bool);
    EXPECT_FALSE(board.value(kTuck).toBool());
    EXPECT_TRUE(board.value(QStringLiteral("fadeWhenIdle")).toBool());
    EXPECT_EQ(boards.position(QStringLiteral("b")), QPoint(-300, 40));
    EXPECT_FALSE(boards.tuckEdge(QStringLiteral("b")));
}

TEST_F(BoardTuckSwitch, AValueThatIsNotABooleanReadsAsOff) {
    store(R"({"version":1,"boards":[{"id":"a","tuckAtEdge":"true"},{"id":"b","tuckAtEdge":1},{"id":"c","tuckAtEdge":{}},)"
          R"({"id":"d","tuckAtEdge":true}]})");
    BoardStore boards;
    for (const char* id : {"a", "b", "c"}) EXPECT_FALSE(tucks(boards, QLatin1String(id))) << id;
    EXPECT_TRUE(tucks(boards, QStringLiteral("d")));
}

TEST_F(BoardTuckSwitch, ANewBoardDoesNotTuckAndTheSwitchPersists) {
    BoardStore boards;
    const auto first = boards.add();
    ASSERT_FALSE(first.isEmpty());
    EXPECT_FALSE(tucks(boards, first));
    boards.set(first, kTuck, true);
    EXPECT_FALSE(tucks(boards, boards.add())) << "a new board copies nothing";

    const auto list = saved().value(QStringLiteral("boards")).toArray();
    ASSERT_EQ(list.size(), 2);
    EXPECT_EQ(list.at(0).toObject().value(kTuck), QJsonValue(true));
    EXPECT_EQ(list.at(1).toObject().value(kTuck), QJsonValue(false));
    BoardStore reloaded;
    EXPECT_TRUE(tucks(reloaded, first));
    EXPECT_TRUE(reloaded.board(first).value(QStringLiteral("visible")).toBool());
    reloaded.set(first, kTuck, false);
    EXPECT_FALSE(tucks(BoardStore(), first));
}

TEST_F(BoardTuckSwitch, TheChosenEdgeIsKeptWithThePosition) {
    BoardStore boards;
    const auto id = boards.add();
    EXPECT_FALSE(boards.position(id));
    EXPECT_FALSE(boards.tuckEdge(id));
    for (const Edge edge : tuck::kEdges) {
        boards.setPosition(id, QPoint(12, -5), edge);
        BoardStore reloaded;
        EXPECT_EQ(reloaded.position(id), QPoint(12, -5));
        EXPECT_EQ(reloaded.tuckEdge(id), edge) << "with the switch off as well";
        EXPECT_FALSE(tucks(reloaded, id));
    }
    // Dropped away from every edge there is nothing to remember, and the entry is as an earlier version wrote it.
    boards.setPosition(id, QPoint(400, 300));
    EXPECT_FALSE(boards.tuckEdge(id));
    const auto entry = saved().value(QStringLiteral("positions")).toObject().value(id).toObject();
    EXPECT_EQ(entry.keys(), QStringList({QStringLiteral("x"), QStringLiteral("y")}));
}

TEST_F(BoardTuckSwitch, AnUnknownEdgeReadsAsNone) {
    store(R"({"version":1,"boards":[{"id":"a"},{"id":"b"},{"id":"c"}],"positions":{"a":{"x":1,"y":2,"tuckEdge":"middle"},)"
          R"("b":{"x":1,"y":2,"tuckEdge":3},"c":{"x":1,"y":2,"tuckEdge":"left"}}})");
    BoardStore boards;
    EXPECT_FALSE(boards.tuckEdge(QStringLiteral("a")));
    EXPECT_FALSE(boards.tuckEdge(QStringLiteral("b")));
    EXPECT_EQ(boards.tuckEdge(QStringLiteral("c")), Edge::Left);
    EXPECT_EQ(boards.position(QStringLiteral("a")), QPoint(1, 2));
    EXPECT_FALSE(boards.tuckEdge(QStringLiteral("missing")));
}

}  // namespace
