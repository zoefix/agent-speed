#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <vector>

#include "agentspeed/openbitfun_reader.hpp"

// METRICS 4.21 for the live monitor: OpenBitFun's ledgers and homes of its location list, read by one reader.
namespace agentspeed::openbitfun {

// One agent as the engine sees it.
struct AgentState {
    std::string id, project;
    std::optional<std::string> cwdPath, model;
    // The agent of `relationship.parentSessionId` when that session is tracked (METRICS 6.7).
    std::optional<std::string> parentId;
    bool isSubagent = false;
    Phase phase = Phase::Idle;
    std::optional<std::int64_t> inFlightStartMs, lastLineMs;
    bool operator==(const AgentState&) const = default;
};

// What one read changed.
struct Update {
    struct Emitted {
        ParsedResponse response;
        // The first emission of its key; a later one (exact timing, METRICS 4.21 Updates) replaces the stored response.
        bool completion = true;
        // Read at startup or from a ledger found later: it counts but raises no live event.
        bool seeded = false;
    };
    std::vector<Emitted> responses;
    // Agent id → state, for agents whose state changed.
    std::map<std::string, AgentState> agents;
    bool changed() const { return !responses.empty() || !agents.empty(); }
};

class Source {
public:
    explicit Source(std::vector<Root> roots);

    const std::vector<Root>& roots() const { return roots_; }
    const Reader& reader() const { return *reader_; }
    // Detected: a ledger or a home exists.
    bool available() const;
    // The first root that names a ledger or a home, else the first root (METRICS 2.1).
    const std::string& displayRoot() const { return displayRoot_; }
    int unreadableCount() const { return static_cast<int>(reader_->unreadable().size()); }
    std::int64_t malformedLines() const { return reader_->malformedTotal(); }
    // Sessions with a response today, sub-agents not counted (DESIGN 5).
    int activeSessionCount(std::int64_t todayStartMs) const { return reader_->sessionCount(todayStartMs); }
    std::optional<std::string> cwdOf(const std::string& agentId) const;

    // The startup read (METRICS 4.21 Reading) at `nowMs`.
    Update seed(std::int64_t nowMs, std::int64_t todayStartMs);
    // About once a second: the known ledgers' recent files and the tracked sessions.
    Update refresh(std::int64_t nowMs);
    // Every 10 seconds: the roots and session folders again, waiting records tried again.
    Update rediscover(std::int64_t nowMs, std::int64_t todayStartMs);

private:
    Update collect(bool seeded);

    std::vector<Root> roots_;
    std::unique_ptr<Reader> reader_;
    bool seeded_ = false;
    std::int64_t todayStartMs_ = 0;
    std::map<std::string, AgentState> handed_;
    std::string displayRoot_;
};

}  // namespace agentspeed::openbitfun
