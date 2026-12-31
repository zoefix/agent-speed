#include <gtest/gtest.h>

#include <algorithm>
#include <cmath>

#include "tuck/edge_tuck_core.hpp"
#include "tuck/edge_tuck_motion.hpp"

// DESIGN 2 *Tuck into the edge* with a window that only writes down what it is told and a clock the test moves: when a
// window folds and comes out, that a fold turns back from where it is, and that nothing runs while nothing changes.
namespace {

struct Window : tuck::Stage {
    bool onScreen = true, handle = false, grown = false, crossfade = false;
    double progress = 0;
    int changes = 0;

    void showHandle() override {
        EXPECT_FALSE(handle);
        handle = true;
    }
    void hideHandle() override {
        EXPECT_TRUE(handle);
        handle = grown = false;
    }
    void growHandle(bool on) override {
        EXPECT_TRUE(handle);
        grown = on;
    }
    void leaveScreen() override {
        EXPECT_TRUE(onScreen && handle) << "never lost without a handle";
        EXPECT_DOUBLE_EQ(progress, 1);
        onScreen = false;
    }
    void returnToScreen() override {
        EXPECT_FALSE(onScreen);
        EXPECT_DOUBLE_EQ(progress, 1) << "it comes back unseen";
        onScreen = true;
    }
    void draw(double at, bool fades) override {
        progress = at;
        crossfade = fades;
    }
    void tuckedChanged() override { ++changes; }
};

// A docked window with the pointer away from it. As EdgeTuck does, the rig updates on every change, for every frame while
// the window moves, and else only when Core asks for it.
struct Rig {
    Window window;
    tuck::Core core{window};
    tuck::Core::Situation is;
    double now = 1000;
    int updates = 0;

    Rig() {
        is.shown = is.docked = true;
        update();
    }

    void update() {
        ++updates;
        core.update(is, now);
    }

    void advance(double seconds) {
        const double end = now + seconds;
        while (now < end) {
            const auto due = core.moving() ? std::optional<double>(now + 1.0 / 60) : core.wake();
            if (!due || *due > end) {
                now = end;
                return;
            }
            now = std::max(now, *due);
            update();
        }
    }

    void pointAtWindow(bool on) {
        is.onWindow = on;
        update();
    }
    void pointAtHandle(bool on) {
        is.onHandle = on;
        update();
    }
    // Past the delay and the fold.
    void passFold() { advance(0.5 + 0.3); }
    // Past the handle's growth and the spring.
    void passUnfold() { advance(0.12 + 1.2); }
};

TEST(EdgeTuckCore, FoldsHalfASecondAfterThePointerLeft) {
    Rig rig;
    rig.pointAtWindow(true);
    rig.advance(5);
    EXPECT_FALSE(rig.core.tucked()) << "never under the pointer";
    EXPECT_FALSE(rig.window.handle);
    rig.pointAtWindow(false);
    rig.advance(0.45);
    EXPECT_FALSE(rig.core.tucked());
    rig.advance(0.1);
    EXPECT_TRUE(rig.core.tucked() && rig.core.moving() && rig.window.onScreen && rig.window.handle);
    rig.advance(0.3);
    EXPECT_FALSE(rig.core.moving());
    EXPECT_TRUE(rig.core.away() && !rig.window.onScreen && rig.window.handle) << "in its handle it is off the screen";
    EXPECT_EQ(rig.window.changes, 1);

    const int before = rig.updates;
    rig.advance(1000);
    EXPECT_EQ(rig.updates, before) << "and then nothing runs";
    EXPECT_FALSE(rig.core.wake());
}

TEST(EdgeTuckCore, AnythingGoingOnWithTheWindowStartsTheHalfSecondAgain) {
    Rig rig;
    rig.advance(0.4);
    rig.is.busy = true;
    rig.update();
    rig.advance(5);
    EXPECT_FALSE(rig.core.tucked());
    rig.is.busy = false;
    rig.update();
    rig.advance(0.45);
    EXPECT_FALSE(rig.core.tucked());
    rig.pointAtWindow(true);
    rig.pointAtWindow(false);
    rig.advance(0.45);
    EXPECT_FALSE(rig.core.tucked()) << "the pointer came back in between";
    rig.advance(0.1);
    EXPECT_TRUE(rig.core.tucked());
}

TEST(EdgeTuckCore, NothingFoldsWithoutTheSwitchOrWhileHidden) {
    Rig rig;
    rig.is.docked = false;
    rig.update();
    const int before = rig.updates;
    rig.advance(100);
    EXPECT_FALSE(rig.core.tucked());
    EXPECT_FALSE(rig.window.handle);
    EXPECT_EQ(rig.updates, before) << "without the switch nothing even waits";
    rig.is = {.shown = false, .docked = true};
    rig.update();
    rig.advance(100);
    EXPECT_FALSE(rig.core.tucked());
    EXPECT_FALSE(rig.window.handle);
    rig.is.shown = true;
    rig.update();
    rig.passFold();
    EXPECT_TRUE(rig.core.away()) << "the switch turned on while it is docked tucks it";
}

// Only the window system knows of a pointer that rests beside the window, and only once the handle's window is there.
TEST(EdgeTuckCore, APointerBetweenTheHandleAndTheWindowKeepsItOut) {
    Rig rig;
    rig.advance(0.35);
    EXPECT_FALSE(rig.window.handle);
    rig.advance(0.1);
    EXPECT_TRUE(rig.window.handle && !rig.core.tucked()) << "up before the fold, unseen";
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
    rig.pointAtHandle(true);
    const int before = rig.updates;
    rig.advance(60);
    EXPECT_FALSE(rig.core.tucked());
    EXPECT_TRUE(rig.window.handle);
    EXPECT_EQ(rig.window.changes, 0);
    EXPECT_EQ(rig.updates, before) << "it is told when the pointer leaves, so nothing polls";
    rig.pointAtHandle(false);
    EXPECT_FALSE(rig.window.handle);
    rig.passFold();
    EXPECT_TRUE(rig.core.away());
}

TEST(EdgeTuckCore, TheHandleGrowsUnderThePointerThenTheWindowComesOut) {
    Rig rig;
    rig.passFold();
    // Only a pass over it: it shrinks again.
    rig.pointAtHandle(true);
    EXPECT_TRUE(rig.window.grown && rig.core.tucked());
    rig.advance(0.08);
    rig.pointAtHandle(false);
    rig.advance(5);
    EXPECT_TRUE(rig.core.away() && !rig.window.grown);
    EXPECT_EQ(rig.window.changes, 1);

    rig.pointAtHandle(true);
    rig.advance(0.13);
    EXPECT_TRUE(!rig.core.tucked() && rig.window.onScreen && rig.core.moving());
    rig.passUnfold();
    EXPECT_FALSE(rig.core.moving());
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
    EXPECT_FALSE(rig.core.tucked()) << "the pointer is still between the handle and the window";
    rig.is.onHandle = false;
    rig.pointAtWindow(true);
    EXPECT_FALSE(rig.window.handle);
    rig.advance(3);
    EXPECT_FALSE(rig.core.tucked());
    rig.pointAtWindow(false);
    rig.passFold();
    EXPECT_TRUE(rig.core.away()) << "and away again it goes back";
    EXPECT_FALSE(rig.window.grown);
}

TEST(EdgeTuckCore, APressDoesNotWaitForTheHandleToGrow) {
    Rig rig;
    rig.passFold();
    rig.core.open();
    rig.update();
    EXPECT_TRUE(!rig.core.tucked() && rig.window.onScreen);
    // While the window is out a press on what is left of the handle means nothing.
    rig.pointAtHandle(true);
    rig.core.open();
    rig.pointAtHandle(false);
    rig.passUnfold();
    rig.passFold();
    EXPECT_TRUE(rig.core.away());
}

TEST(EdgeTuckCore, AFoldTurnsBackFromWhereItIsWhenThePointerReturns) {
    Rig rig;
    rig.advance(0.5 + 0.16);
    rig.update();
    ASSERT_TRUE(rig.core.tucked() && rig.core.moving());
    const double folded = rig.window.progress;
    ASSERT_GT(folded, 0.3);
    ASSERT_LT(folded, 1.0);
    rig.pointAtWindow(true);
    EXPECT_TRUE(!rig.core.tucked() && rig.core.moving() && rig.window.onScreen);
    EXPECT_NEAR(rig.window.progress, folded, 0.02) << "no jump";
    double last = rig.window.progress;
    for (int frame = 0; frame < 6; ++frame) {
        rig.advance(1.0 / 60);
        EXPECT_LE(rig.window.progress, last);
        last = rig.window.progress;
    }
    rig.advance(1.2);
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
    EXPECT_FALSE(rig.window.handle);
    EXPECT_EQ(rig.window.changes, 2);

    // And back again while it is still coming out.
    rig.pointAtWindow(false);
    rig.passFold();
    rig.pointAtHandle(true);
    rig.advance(0.12 + 0.1);
    ASSERT_TRUE(!rig.core.tucked() && rig.core.moving());
    rig.is.busy = true;
    rig.pointAtHandle(false);
    rig.is.busy = false;
    rig.update();
    rig.passUnfold();
    EXPECT_TRUE(rig.core.away());
}

TEST(EdgeTuckCore, ItComesOutWhenItMustNotTuckAnyMore) {
    Rig rig;
    rig.passFold();
    rig.is.busy = true;
    rig.update();
    EXPECT_TRUE(!rig.core.tucked() && rig.window.onScreen) << "ringed from Settings";
    rig.advance(3);
    EXPECT_FALSE(rig.core.tucked());
    rig.is.busy = false;
    rig.update();
    rig.passFold();
    EXPECT_TRUE(rig.core.away());
    rig.is.docked = false;
    rig.update();
    EXPECT_TRUE(!rig.core.tucked() && rig.window.onScreen) << "switched off, or its display is gone";
    rig.advance(3);
    EXPECT_FALSE(rig.core.tucked());
    EXPECT_FALSE(rig.window.handle);
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
}

TEST(EdgeTuckCore, HiddenTheHandleGoesAtOnceAndTheWindowStartsAfresh) {
    Rig rig;
    rig.passFold();
    rig.is.shown = false;
    rig.update();
    EXPECT_FALSE(rig.core.tucked());
    EXPECT_FALSE(rig.core.away());
    EXPECT_FALSE(rig.window.handle);
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
    EXPECT_FALSE(rig.window.onScreen) << "its owner shows it again, not the tuck";
    rig.advance(5);
    EXPECT_FALSE(rig.window.handle);

    // Shown again it is out first. Hidden in the middle of a fold, it stands still at once.
    rig.window.onScreen = true;
    rig.is.shown = true;
    rig.update();
    EXPECT_FALSE(rig.core.tucked());
    rig.advance(0.6);
    ASSERT_TRUE(rig.core.moving());
    rig.is.shown = false;
    rig.update();
    EXPECT_FALSE(rig.core.moving());
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
    EXPECT_FALSE(rig.window.handle);
    EXPECT_FALSE(rig.core.wake());
}

TEST(EdgeTuckCore, ReducedMotionCrossfadesInPlace) {
    Rig rig;
    rig.is.reducedMotion = true;
    rig.advance(0.5 + 0.08);
    EXPECT_TRUE(rig.core.moving() && rig.window.crossfade);
    EXPECT_GT(rig.window.progress, 0);
    EXPECT_LT(rig.window.progress, 1);
    rig.advance(0.1);
    EXPECT_TRUE(rig.core.away());
    rig.pointAtHandle(true);
    rig.advance(0.12 + 0.18);
    EXPECT_FALSE(rig.core.moving());
    EXPECT_TRUE(rig.window.crossfade && rig.window.onScreen);
    EXPECT_DOUBLE_EQ(rig.window.progress, 0);
}

TEST(EdgeTuckCore, AnAssistiveAppKeepsItOutUntilTheFocusLeaves) {
    Rig rig;
    rig.passFold();
    rig.core.hold();
    rig.update();
    EXPECT_TRUE(!rig.core.tucked() && rig.window.onScreen);
    rig.advance(20);
    EXPECT_FALSE(rig.core.tucked()) << "the pointer is away, but the focus is here";
    rig.core.release();
    rig.update();
    rig.passFold();
    EXPECT_TRUE(rig.core.away()) << "the user turned to another window";

    // The pointer decides again once it was on the window.
    rig.core.hold();
    rig.update();
    rig.passUnfold();
    rig.pointAtWindow(true);
    EXPECT_TRUE(rig.core.held());
    rig.pointAtWindow(false);
    EXPECT_FALSE(rig.core.held());
    rig.passFold();
    EXPECT_TRUE(rig.core.away());
}

TEST(EdgeTuckMotion, GoesInAsTheSquareOfTheTime) {
    tuck::Motion motion;
    motion.start(true, false, 10);
    EXPECT_TRUE(motion.moving());
    EXPECT_DOUBLE_EQ(motion.progress(), 0);
    EXPECT_TRUE(motion.step(10 + 0.11));
    EXPECT_NEAR(motion.progress(), 0.25, 1e-9);
    EXPECT_TRUE(motion.step(10 + 0.22 * 2 / 3));
    EXPECT_NEAR(motion.progress(), 4.0 / 9, 1e-9) << "from here on it fades";
    EXPECT_FALSE(motion.step(10 + 0.2201));
    EXPECT_DOUBLE_EQ(motion.progress(), 1);
    EXPECT_FALSE(motion.step(20));
}

TEST(EdgeTuckMotion, SpringsOutALittlePastItsPlaceAndSettles) {
    tuck::Motion motion;
    motion.start(true, false, 0);
    motion.step(1);
    motion.start(false, false, 1);
    EXPECT_TRUE(motion.step(1));
    EXPECT_DOUBLE_EQ(motion.progress(), 1) << "it starts at the handle, at rest";
    double least = 1, settledAt = 0;
    for (double t = 0; t < 2 && settledAt == 0; t += 1.0 / 240) {
        if (!motion.step(1 + t)) settledAt = t;
        least = std::min(least, motion.progress());
    }
    EXPECT_LT(least, -0.005);
    EXPECT_GT(least, -0.03) << "1.5 % for a damping of 0.8";
    EXPECT_GT(settledAt, 0.35);
    EXPECT_LT(settledAt, 0.7);
    EXPECT_DOUBLE_EQ(motion.progress(), 0);
}

TEST(EdgeTuckMotion, ReducedMotionTakesTheSameShortTimeBothWays) {
    tuck::Motion motion;
    for (const bool in : {true, false}) {
        motion.start(in, true, 5);
        EXPECT_TRUE(motion.step(5 + 0.07));
        EXPECT_GT(motion.progress(), 0);
        EXPECT_LT(motion.progress(), 1);
        EXPECT_FALSE(motion.step(5 + 0.1501));
        EXPECT_DOUBLE_EQ(motion.progress(), in ? 1 : 0);
    }
}

}  // namespace
