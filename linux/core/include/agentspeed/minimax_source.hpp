#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <vector>

#include "agentspeed/dedupe.hpp"
#include "agentspeed/minimax_state.hpp"
#include "agentspeed/session_claims.hpp"

// METRICS 4.24 Reading for the live monitor: every database of MiniMax Code's location list, one reader each in list
// order, every session read by one database only.
namespace agentspeed::minimax {

// What one read changed.
struct Update {
    // Responses and tool calls in the order they were read.
    std::vector<Emitted> emitted;
    // Agent id → state, for agents the read touched.
    std::map<std::string, Agent> agents;
    std::vector<std::string> removed;
    // A startup read (the database is new, replaced or read again): it counts but raises no live event.
    bool seeded = false;
    bool changed() const { return !emitted.empty() || !agents.empty() || !removed.empty(); }
};

enum class Status { Missing, Ready, Unsupported, Unreadable };

// The live state of one database: its sessions as agents, read incrementally by row `id`.
class Reader {
public:
    static constexpr std::int64_t kStartupWindowMs = 15 * 60'000;

    // `claims` is shared with the source's other databases; `position` is this database's place in the list.
    Reader(std::string path, SessionClaims& claims, int position) : path_(std::move(path)), claims_(claims), position_(position) {}

    const std::string& path() const { return path_; }
    Status status() const { return status_; }
    bool exists() const { return status_ != Status::Missing; }
    int malformedRows() const { return state_ ? state_->malformedRows() : 0; }
    std::vector<std::string> agentIds() const { return state_ ? state_->agentIds() : std::vector<std::string>{}; }
    std::vector<Agent> agents() const { return state_ ? state_->agents() : std::vector<Agent>{}; }
    std::optional<std::string> cwdOf(const std::string& agentId) const { return state_ ? state_->cwdOf(agentId) : std::nullopt; }
    int activeSessionCount(std::int64_t todayStartMs) const { return state_ ? state_->activeSessionCount(todayStartMs) : 0; }
    void release() { claims_.releaseAll(position_); }

    // The startup read when the database is new or was replaced (`seeded`), else what changed: the rows above the highest
    // `id`s seen, the pending rows again and the ingress rows of sessions not idle. nullopt when nothing changed.
    std::optional<Update> refresh(std::int64_t todayStartMs, Deduper& keys);

private:
    struct Identity {
        std::int64_t device = 0, inode = 0;
        bool operator==(const Identity&) const = default;
    };

    void reset();
    Batch readSnapshot(const Database& database, bool seeding, std::int64_t todayStartMs);
    void claimSessions(const std::vector<SessionRow>& listed);

    std::string path_;
    SessionClaims& claims_;
    int position_;
    Status status_ = Status::Missing;
    std::unique_ptr<State> state_;
    // Sessions another database of the list reads.
    std::set<std::string> foreign_;
    std::int64_t maxMessage_ = 0, maxToken_ = 0;
    std::optional<sqlite::DatabaseStamp> stamp_;
    std::optional<Identity> identity_;
    bool needsSeed_ = true;
};

class Source {
public:
    Source(std::vector<Root> roots, Deduper& keys) : roots_(std::move(roots)), keys_(keys) {}

    const std::vector<Root>& roots() const { return roots_; }
    const std::vector<std::unique_ptr<Reader>>& readers() const { return readers_; }
    std::string displayRoot() const;
    // Detected: a database exists.
    bool available() const;
    bool unsupported() const;
    int unreadableCount() const;
    std::int64_t malformedRows() const;
    std::vector<Agent> agents() const;
    std::optional<std::string> cwdOf(const std::string& agentId) const;
    // Sessions that are not sub-agents with a row today (DESIGN 5).
    int activeSessionCount(std::int64_t todayStartMs) const;

    // Startup read (METRICS 4.24 Reading, 5): every database in list order.
    std::vector<Update> seed(std::int64_t todayStartMs);
    // About once a second: every database whose file or `-wal` changed.
    std::vector<Update> refresh();
    // Every 10 seconds: the roots resolved again (new profile folders included). A list of databases that changed starts
    // every reader over like at startup, so the earliest database keeps its sessions.
    std::vector<Update> rediscover(std::int64_t todayStartMs);

private:
    std::optional<Update> sync(const std::vector<std::string>& databases, bool force);

    std::vector<Root> roots_;
    Deduper& keys_;
    SessionClaims claims_;
    std::vector<std::unique_ptr<Reader>> readers_;
    std::int64_t todayStartMs_ = 0;
    std::int64_t removedMalformedRows_ = 0;
};

}  // namespace agentspeed::minimax
