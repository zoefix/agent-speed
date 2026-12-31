#pragma once

namespace tuck {

// The way of a window into its handle (progress 1) and out again (0), on the caller's clock (seconds): in it accelerates
// from rest, out it springs; reduced motion takes the same short, even way in both directions. Every way starts at rest
// from where the last one is.
class Motion {
public:
    static constexpr double kFold = 0.22, kReduced = 0.15;
    static constexpr double kResponse = 0.35, kDamping = 0.8;

    void start(bool in, bool reduced, double now);
    // At rest, out on the desktop.
    void reset();
    // Goes on to `now`; false once it has arrived.
    bool step(double now);
    bool moving() const { return moving_; }
    // A spring swings a little past 0.
    double progress() const { return progress_; }

private:
    enum class Curve { EaseIn, EaseOut, Spring };

    Curve curve_ = Curve::EaseIn;
    double from_ = 0, to_ = 0, startedAt_ = 0;
    double progress_ = 0;
    bool moving_ = false;
};

}  // namespace tuck
