#include "tuck/edge_tuck_motion.hpp"

#include <algorithm>
#include <cmath>
#include <numbers>

namespace tuck {

void Motion::start(bool in, bool reduced, double now) {
    curve_ = reduced ? Curve::EaseOut : in ? Curve::EaseIn : Curve::Spring;
    from_ = progress_;
    to_ = in ? 1 : 0;
    startedAt_ = now;
    moving_ = true;
}

void Motion::reset() {
    progress_ = 0;
    moving_ = false;
}

bool Motion::step(double now) {
    if (!moving_) return false;
    const double t = std::max(0.0, now - startedAt_);
    if (curve_ == Curve::Spring) {
        // Released at rest, in closed form, so the frames may come at any time.
        const double omega = 2 * std::numbers::pi / kResponse;
        const double damped = omega * std::sqrt(1 - kDamping * kDamping);
        const double decay = (from_ - to_) * std::exp(-kDamping * omega * t);
        const double offset = decay * (std::cos(damped * t) + kDamping * omega / damped * std::sin(damped * t));
        const double velocity = -decay * omega * omega / damped * std::sin(damped * t);
        progress_ = to_ + offset;
        moving_ = std::abs(offset) >= 0.002 || std::abs(velocity) >= 0.02;
    } else {
        const double p = std::min(1.0, t / (curve_ == Curve::EaseIn ? kFold : kReduced));
        const double eased = curve_ == Curve::EaseIn ? p * p : 1 - std::pow(1 - p, 3);
        progress_ = from_ + (to_ - from_) * eased;
        moving_ = p < 1;
    }
    if (!moving_) progress_ = to_;
    return moving_;
}

}  // namespace tuck
