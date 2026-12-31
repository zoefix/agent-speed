#pragma once

#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "agentspeed/json.hpp"
#include "agentspeed/model.hpp"

// METRICS 4.13 PI-Desktop: the lines of PI-Desktop's transcripts, a part of the source `pi` with a format of their own.
namespace agentspeed::pi_desktop {

// The project of a session without one.
inline constexpr std::string_view kNoProject = "pi-desktop";

// Whether a file's first line makes it a PI-Desktop transcript.
bool isHeader(const json::Value& line);

// The work of a session and of its sub-agents, which share one transcript and are one agent. A lane is `generating` or
// `tools` since a time, or ended; a sub-agent's is named by the `Task` call that started it, the session's own is empty.
class Lanes {
public:
    void set(const std::string& lane, Phase phase, std::int64_t sinceMs);
    void end(const std::string& lane, std::int64_t atMs);
    // Ends it for good: later rows of that sub-agent change nothing (a rewritten `Task` row stands before them).
    void settle(const std::string& lane, std::int64_t atMs);
    void endSubagents();
    // `generating` when a lane is, else `tools` when a lane is, since the latest start of those; else `idle` since the
    // latest end.
    std::pair<Phase, std::optional<std::int64_t>> state() const;

private:
    struct Lane {
        Phase phase = Phase::Idle;
        std::int64_t sinceMs = 0;
    };
    std::map<std::string, Lane> open_;
    std::set<std::string> settled_;
    std::optional<std::int64_t> endedMs_;
};

// One model call of a row.
struct Call {
    std::string key;
    std::optional<std::string> model;
    std::optional<std::int64_t> startMs, firstMs;
    std::int64_t endMs = 0;
    TokenCounts tokens;
    // A call of the session itself, whose model the agent shows: no side usage and not a sub-agent's.
    bool isOwn = false;
};

// What a line adds: the latest time it names and its calls. A line that is ignored adds nothing.
struct Row {
    std::optional<std::int64_t> lastMs;
    std::vector<Call> calls;
};

class Transcript {
public:
    // Whether another file has a response key (METRICS 3.4).
    using OwnedByOther = std::function<bool(const std::string& key)>;

    // `header`: the file's first line, for which isHeader() is true.
    explicit Transcript(const json::Value& header);

    std::optional<std::int64_t> headerMs() const { return headerMs_; }
    const Lanes& lanes() const { return lanes_; }
    Row read(const json::Value& line, const OwnedByOther& ownedByOther);

private:
    void assistant(const json::Value& line, std::int64_t at, const std::string& lane, bool nested, const OwnedByOther& ownedByOther, Row& row);
    void tool(const json::Value& line, std::int64_t at, const std::string& lane, bool nested, const OwnedByOther& ownedByOther, Row& row);

    std::optional<std::int64_t> headerMs_;
    Lanes lanes_;
};

// A tool row of the session itself, which is written when the tool has ended: call and result in one (METRICS 6.10).
struct ToolRow {
    // The `tool_call` block.
    json::Value block;
    std::int64_t callMs = 0, resultMs = 0;
    bool failed = false;
};
// nullopt for any other line, for copied history and for a note about background work.
std::optional<ToolRow> toolRow(const json::Value& line, std::optional<std::int64_t> headerMs);

}  // namespace agentspeed::pi_desktop
