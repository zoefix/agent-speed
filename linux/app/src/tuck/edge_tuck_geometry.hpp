#pragma once

#include <QPointF>
#include <QRectF>
#include <QRegion>
#include <QString>
#include <array>
#include <optional>
#include <vector>

// Which screen edge a floating window tucks into and where its handle goes (DESIGN 2, *Tuck into the edge*). A window is
// its center and `half`, a disc's radius or half a square's side; `usable` is its display without the panels, which the
// handle never leaves. Global points, y down.
namespace tuck {

enum class Edge { Left, Right, Top, Bottom };
inline constexpr std::array kEdges{Edge::Left, Edge::Right, Edge::Top, Edge::Bottom};
constexpr bool isVertical(Edge edge) { return edge == Edge::Left || edge == Edge::Right; }
// `left`, `right`, `top` or `bottom`, as `tuckEdge` in a position record; any other text is no edge.
QString edgeName(Edge edge);
std::optional<Edge> edgeNamed(const QString& name);

// ---- which edge

// A window this close to an edge is docked there: the reach of the snap on release (DESIGN 2b, Screen edges).
inline constexpr double kDockReach = 24;
// The edge a drag chose: of those the window was released at and came to rest docked to, the one nearest before it
// snapped; none when it rests elsewhere.
std::optional<Edge> chosenEdge(QPointF released, QPointF resting, double half, const QRectF& usable);
// The edge a resting window tucks into: the chosen one while it is docked there, else left or right before top or
// bottom; none when it is not docked.
std::optional<Edge> dockedEdge(std::optional<Edge> chosen, QPointF center, double half, const QRectF& usable);
// Where the center of a window goes that gets another size or another usable area: it keeps its distance from the edges
// it is docked to and stays inside.
QPointF redocked(QPointF center, double half, const QRectF& usable, double newHalf, const QRectF& newUsable);

// ---- the handle

// How far the handle reaches in from the edge, at rest and under the pointer, and its length along the edge.
inline constexpr double kDepth = 10, kGrownDepth = 14, kLength = 56;
// The pointer finds the handle this deep from the edge and this far past each of its ends.
inline constexpr double kTargetDepth = 16, kTargetOverhang = 6;
// The handle at rest, flush with the edge and level with the window's center; moved along the edge only as far as it
// takes to keep clear of the targets already `taken` there.
QRectF handleAt(Edge edge, QPointF center, const QRectF& usable, const std::vector<QRectF>& taken = {});
// Where the pointer brings the window back.
QRectF targetOf(Edge edge, const QRectF& handle, const QRectF& usable);
// The way from the handle to the window's center, up to `window`, where the window takes the pointer itself: a pointer here
// keeps the window out.
QRegion corridorOf(const QRectF& target, QPointF center, const QRegion& window);

// ---- between the window and its handle

// The progress after two thirds of the fold: the window fades, and the handle appears, in the last third.
inline constexpr double kFadeStart = 4.0 / 9;
// One moment between a window out on the desktop (`progress` 0) and in its handle (1).
struct Frame {
    // Where the window's disc box or square is drawn: it shrinks into the handle, never past the edge it is docked to.
    QRectF drawn;
    // How much of their opacity the window and the handle have.
    double windowShare = 1, handleShare = 0;
};
// `crossfade` (reduced motion): the window stays where it is and only the opacities change.
Frame frameAt(double progress, const QRectF& body, const QRectF& handle, bool crossfade);
// The rectangle the whole picture of `window` goes into so that its `body` lands on `drawn`.
QRectF pictureIn(const QRectF& window, const QRectF& body, const QRectF& drawn);

}  // namespace tuck
