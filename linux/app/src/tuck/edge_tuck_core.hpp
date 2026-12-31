#pragma once

#include <optional>

#include "tuck/edge_tuck_motion.hpp"

// When a window folds into its edge handle and comes out again (DESIGN 2, *Tuck into the edge*), apart from any window:
// `Core` decides on the clock it is given, a `Stage` carries it out.
namespace tuck {

class Stage {
public:
    virtual ~Stage() = default;
    // The handle comes up in its place, still unseen; it goes; it grows under the pointer or shrinks again.
    virtual void showHandle() = 0;
    virtual void hideHandle() = 0;
    virtual void growHandle(bool grown) = 0;
    // In its handle the window leaves the screen; it is back, unseen, before it comes out.
    virtual void leaveScreen() = 0;
    virtual void returnToScreen() = 0;
    // Shows the window and its handle at `progress` between out (0) and in (1); `crossfade`: by their opacities only.
    virtual void draw(double progress, bool crossfade) = 0;
    // The window started to fold, or to come out.
    virtual void tuckedChanged() = 0;
};

class Core {
public:
    // The pointer has been away this long, and nothing went on with the window meanwhile.
    static constexpr double kFoldDelay = 0.5;
    // So long before the fold the handle is up, unseen: only then does the window system say whether the pointer rests
    // between it and the window.
    static constexpr double kSenseTime = 0.1;
    // The handle grows this long under the pointer before the window comes out, so a pointer passing by leaves it in.
    static constexpr double kGrowTime = 0.12;

    struct Situation {
        bool shown = false;     // on the desktop or in its handle; hidden, neither is there
        bool docked = false;    // it may tuck: its switch is on and it rests docked at an edge
        bool busy = false;      // a drag, a menu, a card or chip, the Settings highlight
        bool onWindow = false;  // the pointer is on the window or its name plate
        bool onHandle = false;  // the pointer is on the handle or, while the window is not in it, between the two
        bool reducedMotion = false;
    };

    explicit Core(Stage& stage) : stage_(stage) {}

    // The window's situation at `now` (seconds on a monotonic clock): after every change, for every frame while
    // moving(), and at wake().
    void update(const Situation& situation, double now);
    // When update() is due although nothing changes; none: only when something does.
    std::optional<double> wake() const;
    bool moving() const { return motion_.moving(); }

    // A press on the handle: the next update brings the window out at once.
    void open() { opened_ = tucked_; }
    // An assistive app brought the window out: it stays until release(), or until the pointer came to it and left.
    void hold();
    void release();
    bool held() const { return held_; }

    // In its handle, or on the way there.
    bool tucked() const { return tucked_; }
    // In its handle: the window is off the screen.
    bool away() const { return away_; }
    // The handle's window is up, seen or not.
    bool handleUp() const { return handleUp_; }
    double progress() const { return motion_.progress(); }
    bool crossfades() const { return crossfades_; }

private:
    void foldIn(const Situation& situation, double now);
    void comeOut(const Situation& situation, double now);
    void start(bool in, bool reduced, double now);
    void reset();
    void setHandleUp(bool up);

    Stage& stage_;
    Motion motion_;
    bool tucked_ = false;
    bool away_ = false;
    bool handleUp_ = false;
    bool crossfades_ = false;
    bool opened_ = false;
    bool held_ = false;
    bool pointerCame_ = false;
    std::optional<double> foldAt_, outAt_;
};

}  // namespace tuck
