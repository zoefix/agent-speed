#include "agentspeed/openbitfun_timing.hpp"

#include <algorithm>
#include <limits>

namespace agentspeed::openbitfun {

namespace {

// `value + delta`, saturated to the signed 64-bit range.
std::int64_t plus(std::int64_t value, std::int64_t delta) {
    std::int64_t sum = 0;
    if (!__builtin_add_overflow(value, delta, &sum)) return sum;
    return delta > 0 ? std::numeric_limits<std::int64_t>::max() : std::numeric_limits<std::int64_t>::min();
}

}  // namespace

Timing timingOf(const Record& record, const SessionView* session, std::optional<std::int64_t> nowMs) {
    const auto start = record.startMs;
    const Timing untimed{TimingKind::Untimed, std::nullopt, start, std::nullopt};
    if (!record.hasContext) return untimed;
    const Turn* turn = session && session->folder ? session->folder->turn(record.turnId) : nullptr;
    if (turn && record.roundId && record.attemptIndex) {
        const auto round = std::find_if(turn->rounds.begin(), turn->rounds.end(), [&](const Round& r) { return r.id == record.roundId; });
        if (round != turn->rounds.end() && round->attemptCount == record.attemptIndex && round->ttftMs && round->firstVisibleOutputMs &&
            round->streamDurationMs) {
            const auto ttft = *round->ttftMs, visible = *round->firstVisibleOutputMs, stream = *round->streamDurationMs;
            if (visible >= 0 && visible <= ttft && stream >= visible) {
                // The addends are not negative, so saturating each step saturates the sum.
                return {TimingKind::Exact, start, plus(plus(start, ttft - visible), stream), plus(start, ttft)};
            }
        }
    }
    const Metadata* metadata = session ? session->metadata : nullptr;
    const auto* usage = metadata && metadata->usage ? &*metadata->usage : nullptr;
    if (record.completed && usage && usage->fromModelRequest && usage->turnId.is(record.turnId) && usage->inputTokens &&
        record.rawInput && *usage->inputTokens == *record.rawInput && usage->outputTokens && record.rawOutput &&
        *usage->outputTokens == *record.rawOutput && usage->timestamp && *usage->timestamp >= start) {
        return {TimingKind::Usage, start, *usage->timestamp, std::nullopt};
    }
    if (nowMs && record.completed && metadata && metadata->lastTurn.turnId.is(record.turnId) && metadata->lastTurn.inProgress &&
        start >= plus(*nowMs, -kWindowMs)) {
        return {TimingKind::Waiting, std::nullopt, start, std::nullopt};
    }
    return untimed;
}

ParsedResponse responseOf(const Record& record, const std::string& agentId, const Timing& timing) {
    ParsedResponse r;
    r.key = record.key;
    r.source = SourceKind::OpenBitFun;
    r.agentId = agentId;
    r.model = record.model;
    r.startMs = timing.startMs;
    r.endMs = timing.endMs;
    r.firstMs = timing.firstMs;
    r.tokens = record.tokens;
    return r;
}

}  // namespace agentspeed::openbitfun
