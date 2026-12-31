#include <gtest/gtest.h>

#include <QColor>
#include <QDir>
#include <QImage>
#include <QLinearGradient>
#include <QPainter>
#include <algorithm>
#include <cmath>
#include <string>
#include <utility>
#include <vector>

#include "tuck/edge_handle_look.hpp"

// DESIGN 2 *Tuck into the edge*, the handle: a sliver of the orb's own body in both appearances, round on its inner side
// only, 4 pt deeper under the pointer, with a live bar from idle to the redline, and what high contrast and a desktop
// without a compositor change.
namespace {

using tuck::Edge;
using tuck::HandleLook;
using tuck::Reading;

// A handle's window: its shadow and glow have 12 pt of room on every side but the edge's.
QImage picture(Edge edge, const HandleLook& look, const Reading& reading, double depth = tuck::kDepth, double dpr = 1) {
    const QSizeF size = tuck::isVertical(edge) ? QSizeF(30, 80) : QSizeF(80, 30);
    tuck::HandlePose pose{edge, {}, depth};
    switch (edge) {
        case Edge::Left: pose.rest = QRectF(0, 12, 10, 56); break;
        case Edge::Right: pose.rest = QRectF(20, 12, 10, 56); break;
        case Edge::Top: pose.rest = QRectF(12, 0, 56, 10); break;
        case Edge::Bottom: pose.rest = QRectF(12, 20, 56, 10); break;
    }
    QImage image((size * dpr).toSize(), QImage::Format_ARGB32_Premultiplied);
    image.setDevicePixelRatio(dpr);
    image.fill(Qt::transparent);
    QPainter p(&image);
    tuck::paintHandle(p, pose, look, look.bar(reading));
    p.end();
    return image;
}

// The color `in` pt from the edge and `along` pt from the middle of the handle.
QColor at(const QImage& image, Edge edge, int in, int along) {
    switch (edge) {
        case Edge::Left: return image.pixelColor(in, 40 + along);
        case Edge::Right: return image.pixelColor(image.width() - 1 - in, 40 + along);
        case Edge::Top: return image.pixelColor(40 + along, in);
        case Edge::Bottom: break;
    }
    return image.pixelColor(40 + along, image.height() - 1 - in);
}

bool isNear(const QColor& a, const QColor& b, int tolerance = 3) {
    return std::abs(a.red() - b.red()) <= tolerance && std::abs(a.green() - b.green()) <= tolerance && std::abs(a.blue() - b.blue()) <= tolerance &&
           std::abs(a.alpha() - b.alpha()) <= tolerance;
}

TEST(EdgeHandleLook, OnlyItsInnerCornersAreRoundAndItGrowsInwards) {
    for (const Edge edge : tuck::kEdges) {
        const auto image = picture(edge, {}, {});
        const std::string name = tuck::edgeName(edge).toStdString();
        for (const int end : {-28, 27}) {
            EXPECT_GT(at(image, edge, 0, end).alpha(), 200) << name << ": square where it leaves the edge";
            EXPECT_LT(at(image, edge, 9, end).alpha(), 130) << name << ": round on its inner side";
        }
        EXPECT_GT(at(image, edge, 9, 0).alpha(), 200) << name;
        EXPECT_LT(at(image, edge, 11, 0).alpha(), 130) << name << ": 10 pt deep, then its shadow";
        EXPECT_EQ(at(image, edge, 25, 0).alpha(), 0) << name;
        const auto grown = picture(edge, {}, {}, tuck::kGrownDepth);
        EXPECT_GT(at(grown, edge, 13, 0).alpha(), 200) << name;
        EXPECT_LT(at(grown, edge, 15, 0).alpha(), 130) << name;
    }
}

TEST(EdgeHandleLook, ItsBodyIsTheOrbs) {
    for (const bool dark : {true, false}) {
        HandleLook look;
        look.dark = dark;
        const auto tokens = orb::Tokens::forDark(dark);
        const auto image = picture(Edge::Left, look, {});
        // Beside the bar, a little below the middle: between the two ends of the orb's gradient.
        const QColor body = at(image, Edge::Left, 1, 10);
        const int low = static_cast<int>(std::min(tokens.bodyTop.r, tokens.bodyBottom.r) * 255);
        const int high = static_cast<int>(std::max(tokens.bodyTop.r, tokens.bodyBottom.r) * 255);
        EXPECT_GE(body.red(), low - 3);
        EXPECT_LE(body.red(), high + 3);
        EXPECT_NEAR(body.alphaF(), dark ? 0.88 : 0.94, 0.02);
    }
}

TEST(EdgeHandleLook, TheBarFillsFromItsMiddleUpToTheRedline) {
    const HandleLook look;
    for (const auto& [heat, filled] : std::vector<std::pair<double, double>>{{0, 3}, {0.02, 3}, {0.5, 14}, {0.999, 28}, {1, 28}, {7, 28}}) {
        EXPECT_DOUBLE_EQ(look.bar({heat, false}).filled, filled) << "at heat " << heat;
    }
    for (const Edge edge : tuck::kEdges) {
        const auto hot = orb::Tokens::forDark(true).heat(0.5);
        const QColor fill = QColor::fromRgbF(hot.r, hot.g, hot.b);
        const auto image = picture(edge, look, {0.5, false});
        // Its 3 pt lie on whole pixels, 4 to 6 pt from the edge.
        for (const int in : {4, 5, 6}) {
            EXPECT_TRUE(isNear(at(image, edge, in, 0), fill)) << tuck::edgeName(edge).toStdString() << " " << in;
            EXPECT_TRUE(isNear(at(image, edge, in, -5), fill));
            EXPECT_FALSE(isNear(at(image, edge, in, 10), fill, 30)) << "beyond 14 of its 28 pt it is only the track";
        }
        EXPECT_FALSE(isNear(at(image, edge, 3, 0), fill, 30));
        EXPECT_FALSE(isNear(at(image, edge, 7, 0), fill, 30));
    }
}

TEST(EdgeHandleLook, IdleItIsNeutralAndFromOverdriveUpItGlows) {
    const HandleLook look;
    const auto idle = look.bar({});
    EXPECT_FLOAT_EQ(idle.fill.a, 0);
    EXPECT_NEAR(idle.track.a, 0.55 * 0.35, 1e-4);
    EXPECT_DOUBLE_EQ(idle.glow, 0);
    EXPECT_DOUBLE_EQ(look.bar({0.4, false}).glow, 0);
    EXPECT_GT(look.bar({0.6, true}).glow, 0.5);
    // The glow lies beside the bar.
    const auto plain = at(picture(Edge::Right, look, {0.6, false}), Edge::Right, 8, 0);
    const auto glowing = at(picture(Edge::Right, look, {0.6, true}), Edge::Right, 8, 0);
    EXPECT_GT(glowing.red() + glowing.blue(), plain.red() + plain.blue() + 30);
}

TEST(EdgeHandleLook, OneReadingEasesIntoTheNext) {
    const HandleLook look;
    const auto from = look.bar({}), to = look.bar({1.0, true});
    EXPECT_DOUBLE_EQ(from.mixed(to, 0).filled, from.filled);
    EXPECT_DOUBLE_EQ(from.mixed(to, 1).filled, to.filled);
    const auto half = from.mixed(to, 0.5);
    EXPECT_DOUBLE_EQ(half.filled, (3 + 28) / 2.0);
    EXPECT_NEAR(half.fill.a, 0.5, 1e-6);
    EXPECT_DOUBLE_EQ(half.glow, to.glow / 2);
}

TEST(EdgeHandleLook, HighContrastIsSolidWithAnOutlineAndNoGlow) {
    for (const bool dark : {true, false}) {
        const HandleLook usual{dark, false, true}, contrast{dark, true, true};
        EXPECT_DOUBLE_EQ(contrast.bar({0.8, true}).glow, 0);
        EXPECT_GT(contrast.bar({}).track.a, usual.bar({}).track.a);
        EXPECT_GT(contrast.bar({0.8, true}).track.a, usual.bar({0.8, true}).track.a);
        const auto image = picture(Edge::Left, contrast, {});
        EXPECT_EQ(at(image, Edge::Left, 1, 10).alpha(), 255);
        EXPECT_FALSE(isNear(at(image, Edge::Left, 9, 0), at(image, Edge::Left, 8, 0), 30)) << "1 pt around it";
    }
}

// Without a compositor what is not opaque turns black, so nothing may lie around the pill.
TEST(EdgeHandleLook, WithoutACompositorItIsAnOpaquePillAndNothingElse) {
    for (const Edge edge : tuck::kEdges) {
        const auto image = picture(edge, HandleLook{true, false, false}, {1.0, true});
        for (int in = 0; in < 9; ++in) EXPECT_EQ(at(image, edge, in, 0).alpha(), 255);
        for (int in = 11; in < 30; ++in) EXPECT_EQ(at(image, edge, in, 0).alpha(), 0);
        EXPECT_EQ(at(image, edge, 2, 30).alpha(), 0);
    }
}

// For the eye: with AGENT_SPEED_HANDLE_PICTURES set to a folder, the handle in every state on a dark and a light desktop,
// at 200 %, as one sheet for each appearance and contrast.
TEST(EdgeHandleLook, PicturesForTheEye) {
    const QString folder = qEnvironmentVariable("AGENT_SPEED_HANDLE_PICTURES");
    if (folder.isEmpty()) GTEST_SKIP() << "AGENT_SPEED_HANDLE_PICTURES is not set";
    ASSERT_TRUE(QDir().mkpath(folder));
    struct State {
        Edge edge;
        Reading reading;
        double depth;
    };
    const std::vector<State> states{{Edge::Right, {}, tuck::kDepth},          {Edge::Right, {0.15, false}, tuck::kDepth}, {Edge::Right, {0.4, false}, tuck::kDepth},
                                    {Edge::Right, {0.7, true}, tuck::kDepth}, {Edge::Right, {1.0, true}, tuck::kDepth},   {Edge::Right, {0.7, true}, tuck::kGrownDepth},
                                    {Edge::Left, {0.4, false}, tuck::kDepth}, {Edge::Top, {0.4, false}, tuck::kDepth},    {Edge::Bottom, {0.4, false}, tuck::kDepth}};
    constexpr double scale = 2;
    constexpr int cell = 100;
    for (const bool dark : {true, false}) {
        for (const bool contrast : {false, true}) {
            QImage sheet(QSize(cell * static_cast<int>(states.size()), 2 * cell) * scale, QImage::Format_ARGB32_Premultiplied);
            sheet.setDevicePixelRatio(scale);
            sheet.fill(Qt::transparent);
            QPainter p(&sheet);
            for (int row = 0; row < 2; ++row) {
                for (std::size_t column = 0; column < states.size(); ++column) {
                    const auto& state = states[column];
                    const QRectF desktop(static_cast<double>(column) * cell, row * cell, cell - 2, cell - 2);
                    QLinearGradient wallpaper(desktop.topLeft(), desktop.bottomLeft());
                    wallpaper.setColorAt(0, row == 0 ? QColor(0x14, 0x1E, 0x30) : QColor(0xC9, 0xD6, 0xE6));
                    wallpaper.setColorAt(1, row == 0 ? QColor(0x3A, 0x5A, 0x80) : QColor(0xF3, 0xF6, 0xFA));
                    p.fillRect(desktop, wallpaper);
                    const auto handle = picture(state.edge, HandleLook{dark, contrast, true}, state.reading, state.depth, scale);
                    const QSizeF size = handle.deviceIndependentSize();
                    QPointF corner = desktop.center() - QPointF(size.width() / 2, size.height() / 2);
                    if (state.edge == Edge::Left) corner.setX(desktop.left());
                    if (state.edge == Edge::Right) corner.setX(desktop.right() - size.width());
                    if (state.edge == Edge::Top) corner.setY(desktop.top());
                    if (state.edge == Edge::Bottom) corner.setY(desktop.bottom() - size.height());
                    p.drawImage(corner, handle);
                }
            }
            p.end();
            const QString name = (dark ? QStringLiteral("tuck-handles-dark") : QStringLiteral("tuck-handles-light")) +
                                 (contrast ? QStringLiteral("-contrast.png") : QStringLiteral(".png"));
            EXPECT_TRUE(sheet.save(QDir(folder).filePath(name)));
        }
    }
}

}  // namespace
