#pragma once

#include <cstdint>
#include <optional>
#include <string>

#include "agentspeed/model.hpp"
#include "agentspeed/openbitfun_ledger.hpp"
#include "agentspeed/openbitfun_session.hpp"

// METRICS 4.21 Timing: the times of one ledger record from its session's round and its `currentContextUsage`.
namespace agentspeed::openbitfun {

enum class TimingKind : std::uint8_t {
    // The accepted attempt of a round with timing: final.
    Exact,
    // Timed by the session's `currentContextUsage` until its round has timing.
    Usage,
    // Emits nothing yet: its turn runs and the record is recent.
    Waiting,
    // Counts in totals, never in speed.
    Untimed,
};

struct Timing {
    TimingKind kind = TimingKind::Untimed;
    std::optional<std::int64_t> startMs;
    std::int64_t endMs = 0;
    std::optional<std::int64_t> firstMs;
};

// A record's session as last tracked: the folder and the metadata it was read with (null when it does not parse).
struct SessionView {
    SessionFolder* folder = nullptr;
    const Metadata* metadata = nullptr;
};

// `nowMs` nullopt is the analysis (METRICS 8), which has no waiting.
Timing timingOf(const Record& record, const SessionView* session, std::optional<std::int64_t> nowMs);
// The response of a record that is not waiting.
ParsedResponse responseOf(const Record& record, const std::string& agentId, const Timing& timing);

}  // namespace agentspeed::openbitfun
