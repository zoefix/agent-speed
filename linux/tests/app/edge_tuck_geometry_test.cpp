#include <gtest/gtest.h>

#include <QPoint>
#include <QRegion>
#include <algorithm>
#include <cmath>
#include <vector>

#include "tuck/edge_tuck_geometry.hpp"

// DESIGN 2 *Tuck into the edge*: which edge a window tucks into, where its handle and the handle's pointer target are,
// always inside the usable area of its own display, and how the window shrinks into the handle.
namespace {

using tuck::Edge;

// The usable area of a display left of the main one, smaller than the display on every side.
const QRectF kArea(-1400, 70, 1360, 710);
constexpr double kHalf = 74;

// A window `distance` from `edge`, in the middle of it.
QPointF centerAt(Edge edge, double distance) {
    switch (edge) {
        case Edge::Left: return {kArea.left() + kHalf + distance, kArea.center().y()};
        case Edge::Right: return {kArea.right() - kHalf - distance, kArea.center().y()};
        case Edge::Top: return {kArea.center().x(), kArea.top() + kHalf + distance};
        case Edge::Bottom: break;
    }
    return {kArea.center().x(), kArea.bottom() - kHalf - distance};
}

std::optional<Edge> chosen(QPointF released, QPointF resting) { return tuck::chosenEdge(released, resting, kHalf, kArea); }
std::optional<Edge> docked(std::optional<Edge> edge, QPointF center) { return tuck::dockedEdge(edge, center, kHalf, kArea); }

TEST(EdgeTuckGeometry, ADragChoosesTheEdgeItSnapsTo) {
    for (const Edge edge : tuck::kEdges) {
        for (const double distance : {24.01, 24.0, 12.0, 1.0, -10.0}) {
            const bool snaps = distance <= 24;
            const auto edgeChosen = chosen(centerAt(edge, distance), centerAt(edge, snaps ? 12 : distance));
            EXPECT_EQ(edgeChosen.has_value(), snaps) << distance << " pt from the edge " << tuck::edgeName(edge).toStdString();
            if (snaps) {
                EXPECT_EQ(edgeChosen, edge);
            }
        }
    }
}

TEST(EdgeTuckGeometry, InACornerTheNearerEdgeWinsUnlessTheWindowRestsElsewhere) {
    const QPointF released(kArea.left() + 84, kArea.top() + 75);
    const QPointF corner(kArea.left() + 86, kArea.top() + 86);
    EXPECT_EQ(chosen(released, corner), Edge::Top);
    EXPECT_FALSE(chosen(released, kArea.center())) << "another orb kept it from the corner";
    EXPECT_EQ(chosen(released, QPointF(corner.x(), kArea.center().y())), Edge::Left) << "pushed down along the left edge";
}

TEST(EdgeTuckGeometry, TheChosenEdgeCountsWhileTheWindowIsDockedThere) {
    const QPointF corner(kArea.right() - 12 - kHalf, kArea.top() + 12 + kHalf);
    EXPECT_EQ(docked(Edge::Top, corner), Edge::Top);
    EXPECT_EQ(docked(std::nullopt, corner), Edge::Right) << "left and right come before top and bottom";
    EXPECT_EQ(docked(Edge::Left, corner), Edge::Right) << "it is not docked there any more";
    EXPECT_EQ(docked(std::nullopt, centerAt(Edge::Bottom, 24)), Edge::Bottom);
    EXPECT_FALSE(docked(Edge::Bottom, kArea.center()));
}

TEST(EdgeTuckGeometry, AnotherSizeOrAnotherAreaKeepsAWindowDocked) {
    // Larger, in the top right corner: 12 pt from both edges as before.
    const QPointF corner(kArea.right() - 12 - kHalf, kArea.top() + 12 + kHalf);
    EXPECT_EQ(tuck::redocked(corner, kHalf, kArea, 98, kArea), QPointF(kArea.right() - 110, kArea.top() + 110));
    // Smaller, at the left edge: level with where it was.
    const QPointF left = centerAt(Edge::Left, 12);
    EXPECT_EQ(tuck::redocked(left, kHalf, kArea, 56, kArea), QPointF(kArea.left() + 68, left.y()));
    // A display that shrank, and the main one after its own was unplugged.
    const QRectF shrunk(-1400, 70, 900, 500), other(0, 0, 1280, 776);
    EXPECT_EQ(tuck::redocked(corner, kHalf, kArea, kHalf, shrunk), QPointF(shrunk.right() - 86, shrunk.top() + 86));
    const QPointF moved = tuck::redocked(centerAt(Edge::Bottom, 12), kHalf, kArea, kHalf, other);
    EXPECT_EQ(moved, QPointF(kHalf, other.bottom() - 86)) << "still at the bottom, and all of it on the display";
    // In the middle a new size changes nothing.
    EXPECT_EQ(tuck::redocked(kArea.center(), kHalf, kArea, 98, kArea), kArea.center());
}

TEST(EdgeTuckGeometry, TheHandleIsFlushWithItsEdgeAndLevelWithTheWindow) {
    for (const Edge edge : tuck::kEdges) {
        const QPointF center = centerAt(edge, 12);
        const QRectF handle = tuck::handleAt(edge, center, kArea);
        const QRectF target = tuck::targetOf(edge, handle, kArea);
        EXPECT_EQ(handle.size(), tuck::isVertical(edge) ? QSizeF(10, 56) : QSizeF(56, 10));
        EXPECT_EQ(target.size(), tuck::isVertical(edge) ? QSizeF(16, 68) : QSizeF(68, 16));
        EXPECT_TRUE(target.contains(handle) && kArea.contains(target)) << "never on another display";
        for (const QRectF& rect : {handle, target}) {
            switch (edge) {
                case Edge::Left: EXPECT_DOUBLE_EQ(rect.left(), kArea.left()); break;
                case Edge::Right: EXPECT_DOUBLE_EQ(rect.right(), kArea.right()); break;
                case Edge::Top: EXPECT_DOUBLE_EQ(rect.top(), kArea.top()); break;
                case Edge::Bottom: EXPECT_DOUBLE_EQ(rect.bottom(), kArea.bottom()); break;
            }
            const double off = tuck::isVertical(edge) ? rect.center().y() - center.y() : rect.center().x() - center.x();
            EXPECT_LE(std::abs(off), 0.5);
        }
    }
}

// The window's own area stays free, so that it can be clicked and dragged there while its handle is still up.
TEST(EdgeTuckGeometry, TheWayFromTheHandleEndsWhereTheWindowTakesThePointer) {
    for (const Edge edge : tuck::kEdges) {
        const QPointF center = centerAt(edge, 12);
        const QRectF target = tuck::targetOf(edge, tuck::handleAt(edge, center, kArea), kArea);
        const QRegion disc(QRectF(center.x() - kHalf, center.y() - kHalf, 2 * kHalf, 2 * kHalf).toRect(), QRegion::Ellipse);
        const QRegion corridor = tuck::corridorOf(target, center, disc);
        EXPECT_TRUE(corridor.intersected(disc).isEmpty());
        const QRegion both = corridor.united(disc);
        for (const double way : {0.02, 0.25, 0.5, 0.75, 1.0}) {
            for (const double side : {-33.0, 0.0, 33.0}) {
                const QPointF at = tuck::isVertical(edge) ? QPointF(target.center().x() + (center.x() - target.center().x()) * way, center.y() + side)
                                                          : QPointF(center.x() + side, target.center().y() + (center.y() - target.center().y()) * way);
                EXPECT_TRUE(both.contains(at.toPoint())) << tuck::edgeName(edge).toStdString() << " " << way << " " << side;
            }
        }
    }
}

TEST(EdgeTuckGeometry, TheHandleStaysInsideAnAreaSmallerThanItself) {
    const QRectF tiny(0, 0, 200, 40);
    const QRectF handle = tuck::handleAt(Edge::Left, QPointF(20, 20), tiny);
    EXPECT_TRUE(tiny.contains(handle));
    EXPECT_DOUBLE_EQ(handle.height(), 40);
}

// Orbs keep 12 pt apart, so their handles stay level with them: the smallest two at one edge, one below the other.
TEST(EdgeTuckGeometry, HandlesOfOrbsThatKeepApartStayLevelWithThem) {
    const QPointF upper(kArea.right() - 12 - 32, kArea.center().y()), lower = upper + QPointF(0, 76);
    const QRectF taken = tuck::targetOf(Edge::Right, tuck::handleAt(Edge::Right, upper, kArea), kArea);
    EXPECT_EQ(tuck::handleAt(Edge::Right, lower, kArea, {taken}), tuck::handleAt(Edge::Right, lower, kArea));
}

// On Linux a board and an orb may rest in the same place.
TEST(EdgeTuckGeometry, HandlesThatWantOnePlaceMakeRoomForEachOther) {
    for (const Edge edge : tuck::kEdges) {
        const bool vertical = tuck::isVertical(edge);
        const auto along = [&](const QRectF& handle) { return vertical ? handle.center().y() : handle.center().x(); };
        std::vector<QRectF> targets;
        for (const double offset : {0.0, 10.0, -10.0, 0.0}) {
            const QPointF center = centerAt(edge, 12) + (vertical ? QPointF(0, offset) : QPointF(offset, 0));
            const QRectF handle = tuck::handleAt(edge, center, kArea, targets);
            const QRectF target = tuck::targetOf(edge, handle, kArea);
            EXPECT_TRUE(kArea.contains(target));
            EXPECT_TRUE(std::none_of(targets.begin(), targets.end(), [&](const QRectF& other) { return other.intersects(target); }));
            const double off = along(handle) - (vertical ? center.y() : center.x());
            if (targets.empty()) {
                EXPECT_DOUBLE_EQ(off, 0) << "the first one is level with its window";
            } else if (targets.size() == 1) {
                EXPECT_DOUBLE_EQ(off, 58) << "the next one goes the shorter way";
            }
            targets.push_back(target);
        }
    }
    // Next to a corner there is room on one side only.
    const QPointF corner(kArea.left() + 170, kArea.top() + 44);
    const QRectF taken = tuck::targetOf(Edge::Left, tuck::handleAt(Edge::Left, corner, kArea), kArea);
    const QRectF second = tuck::handleAt(Edge::Left, corner - QPointF(0, 2), kArea, {taken});
    EXPECT_TRUE(kArea.contains(second));
    EXPECT_GT(second.top(), taken.bottom());
}

TEST(EdgeTuckGeometry, TheWindowShrinksIntoTheHandleAndFadesInTheLastThird) {
    const QRectF body(100, 300, 148, 148), handle(88, 346, 10, 56);
    const auto at = [&](double progress) { return tuck::frameAt(progress, body, handle, false); };
    EXPECT_EQ(at(0).drawn, body);
    EXPECT_DOUBLE_EQ(at(0).windowShare, 1);
    EXPECT_DOUBLE_EQ(at(0).handleShare, 0);
    EXPECT_EQ(at(1).drawn, handle);
    EXPECT_DOUBLE_EQ(at(1).windowShare, 0);
    EXPECT_DOUBLE_EQ(at(1).handleShare, 1);
    // The fold's progress is the square of the time: two thirds of the time are four ninths of the way.
    EXPECT_DOUBLE_EQ(at(4.0 / 9).windowShare, 1);
    EXPECT_NEAR(at(13.0 / 18).windowShare, 0.5, 1e-9);
    double last = body.left();
    for (int step = 1; step <= 20; ++step) {
        const QRectF drawn = at(step / 20.0).drawn;
        EXPECT_TRUE(drawn.left() >= handle.left() && drawn.left() <= last) << "never past the edge";
        last = drawn.left();
    }
    // The spring that brings it out swings past its place, away from the edge, at full opacity.
    EXPECT_GT(at(-0.02).drawn.left(), body.left());
    EXPECT_DOUBLE_EQ(at(-0.02).windowShare, 1);
    EXPECT_DOUBLE_EQ(at(-0.02).handleShare, 0);
}

TEST(EdgeTuckGeometry, ReducedMotionOnlyCrossfades) {
    const QRectF body(100, 300, 148, 148);
    const auto frame = tuck::frameAt(0.25, body, QRectF(88, 346, 10, 56), true);
    EXPECT_EQ(frame.drawn, body);
    EXPECT_DOUBLE_EQ(frame.windowShare, 0.75);
    EXPECT_DOUBLE_EQ(frame.handleShare, 0.25);
}

// An orb's window is 1.5 discs wide: drawn into the picture's rectangle, its disc covers the handle exactly.
TEST(EdgeTuckGeometry, TheWholePictureGoesWhereItsBodyLandsInPlace) {
    const QRectF window(0, 0, 222, 222), disc(37, 37, 148, 148), handle(25, 83, 10, 56);
    EXPECT_EQ(tuck::pictureIn(window, disc, disc), window);
    const QRectF picture = tuck::pictureIn(window, disc, handle);
    EXPECT_NEAR(picture.left() + 37 * picture.width() / 222, handle.left(), 1e-9);
    EXPECT_NEAR(picture.top() + 37 * picture.height() / 222, handle.top(), 1e-9);
    EXPECT_NEAR(148 * picture.width() / 222, handle.width(), 1e-9);
    EXPECT_NEAR(148 * picture.height() / 222, handle.height(), 1e-9);
}

TEST(EdgeTuckGeometry, EdgesHaveTheNamesOfThePositionRecord) {
    for (const Edge edge : tuck::kEdges) EXPECT_EQ(tuck::edgeNamed(tuck::edgeName(edge)), edge);
    EXPECT_EQ(tuck::edgeName(Edge::Left), QStringLiteral("left"));
    EXPECT_EQ(tuck::edgeName(Edge::Bottom), QStringLiteral("bottom"));
    for (const char* other : {"", "middle", "Left", "left "}) EXPECT_FALSE(tuck::edgeNamed(QLatin1String(other))) << other;
}

}  // namespace
