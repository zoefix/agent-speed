#include "tuck/edge_tuck_core.hpp"

namespace tuck {

void Core::update(const Situation& s, double now) {
    if (!s.shown) {
        reset();
        return;
    }
    if (motion_.moving()) {
        const bool arrived = !motion_.step(now);
        stage_.draw(motion_.progress(), crossfades_);
        if (arrived && tucked_) {
            away_ = true;
            stage_.leaveScreen();
        }
    }

    const bool isNear = s.onWindow || s.onHandle;
    if (held_ && isNear) pointerCame_ = true;
    else if (pointerCame_) release();
    const bool staysOut = !s.docked || s.busy || held_;

    if (tucked_) {
        if (staysOut || opened_ || (motion_.moving() && isNear)) {
            comeOut(s, now);
        } else if (!s.onHandle) {
            if (outAt_) stage_.growHandle(false);
            outAt_.reset();
        } else {
            if (!outAt_) {
                outAt_ = now + kGrowTime;
                stage_.growHandle(true);
            }
            if (now >= *outAt_) comeOut(s, now);
        }
        return;
    }

    if (staysOut || isNear) foldAt_.reset();
    else if (!foldAt_) foldAt_ = now + kFoldDelay;
    if (foldAt_ && now >= *foldAt_) {
        foldIn(s, now);
        return;
    }
    setHandleUp(motion_.moving() || s.onHandle || (foldAt_ && now >= *foldAt_ - kSenseTime));
}

std::optional<double> Core::wake() const {
    if (tucked_) return outAt_;
    if (foldAt_ && !handleUp_) return *foldAt_ - kSenseTime;
    return foldAt_;
}

void Core::hold() {
    held_ = true;
    pointerCame_ = false;
}

void Core::release() { held_ = pointerCame_ = false; }

void Core::foldIn(const Situation& s, double now) {
    foldAt_.reset();
    tucked_ = true;
    setHandleUp(true);
    stage_.growHandle(false);
    start(true, s.reducedMotion, now);
    stage_.tuckedChanged();
}

void Core::comeOut(const Situation& s, double now) {
    outAt_.reset();
    tucked_ = opened_ = false;
    if (away_) {
        away_ = false;
        stage_.returnToScreen();
    }
    start(false, s.reducedMotion, now);
    stage_.tuckedChanged();
}

void Core::start(bool in, bool reduced, double now) {
    crossfades_ = reduced;
    motion_.start(in, reduced, now);
    stage_.draw(motion_.progress(), crossfades_);
}

// Hidden, the window has no handle either; shown again it starts out on the desktop.
void Core::reset() {
    foldAt_.reset();
    outAt_.reset();
    release();
    const bool wasTucked = tucked_, wasDrawnAway = motion_.moving() || motion_.progress() != 0;
    tucked_ = away_ = opened_ = false;
    motion_.reset();
    if (wasDrawnAway) stage_.draw(0, false);
    setHandleUp(false);
    if (wasTucked) stage_.tuckedChanged();
}

void Core::setHandleUp(bool up) {
    if (up == handleUp_) return;
    handleUp_ = up;
    if (up) stage_.showHandle();
    else stage_.hideHandle();
}

}  // namespace tuck
