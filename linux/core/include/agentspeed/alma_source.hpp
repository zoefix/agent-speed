#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/alma_state.hpp"
#include "agentspeed/dedupe.hpp"
#include "agentspeed/session_claims.hpp"

// METRICS 4.25 Reading for the live monitor: every database of Alma's location list, one reader each in list order, every
// thread read by one database only.
namespace agentspeed::alma {

// What one read changed.
struct Update {
    // The calls in time order, each with whether it is its key's first emission.
    std::vector<std::pair<ParsedResponse, bool>> responses;
    // Agent id → state, for agents the read touched.
    std::map<std::string, Agent> agents;
    std::vector<std::string> removed;
    // Read from the startup window (the database is new or replaced, or its rows moved): it counts but raises no live event.
    bool seeded = false;
    bool changed() const { return !responses.empty() || !agents.empty() || !removed.empty(); }
};

enum class Status { Missing, Ready, Unsupported, Unreadable };

// The live state of one database, read incrementally by `rowid`.
class Reader {
public:
    static constexpr std::int64_t kStartupWindowMs = 15 * 60'000;

    // `claims` is shared with the source's other databases; `position` is this database's place in the list.
    Reader(std::string path, SessionClaims& claims, int position)
        : path_(std::move(path)), claims_(claims), position_(position), state_(path_) {}

    const std::string& path() const { return path_; }
    Status status() const { return status_; }
    bool exists() const { return status_ != Status::Missing; }
    const State& state() const { return state_; }
    void release() { claims_.releaseAll(position_); }

    // The startup window when the database is new, replaced or its rows moved (`seeded`), else what changed: the rows above
    // the newest seen of each table, the ops of new steps and again the ops of the agents not idle. nullopt when nothing
    // changed.
    std::optional<Update> refresh(std::int64_t todayStartMs, Deduper& keys);

private:
    struct Identity {
        std::int64_t device = 0, inode = 0;
        bool operator==(const Identity&) const = default;
    };
    struct Read {
        Batch batch;
        Positions newest;
        bool seeded = false;
    };

    void reset();
    Read read(const Database& database, std::int64_t since) const;

    std::string path_;
    SessionClaims& claims_;
    int position_;
    State state_;
    Status status_ = Status::Missing;
    // The newest row seen of each table; empty until the first read.
    Positions positions_;
    std::optional<sqlite::DatabaseStamp> stamp_;
    std::optional<Identity> identity_;
};

class Source {
public:
    // `roots`: the data folders in list order.
    Source(std::vector<std::string> roots, Deduper& keys) : roots_(std::move(roots)), keys_(keys) {}

    const std::vector<std::string>& roots() const { return roots_; }
    const std::vector<std::unique_ptr<Reader>>& readers() const { return readers_; }
    std::string displayRoot() const { return alma::displayRoot(roots_); }
    // Detected: a database exists.
    bool available() const;
    bool unsupported() const;
    int unreadableCount() const;
    std::int64_t malformedRows() const;
    std::vector<Agent> agents() const;
    std::optional<std::string> cwdOf(const std::string& agentId) const;
    int activeSessionCount(std::int64_t todayStartMs) const;

    // Startup read (METRICS 4.25 Reading, 5): every database in list order.
    std::vector<Update> seed(std::int64_t todayStartMs);
    // About once a second: every database whose file or `-wal` changed.
    std::vector<Update> refresh();
    // Every 10 seconds: the databases looked up again. A list that changed starts every reader over like at startup, so the
    // earliest database keeps its threads.
    std::vector<Update> rediscover(std::int64_t todayStartMs);

private:
    std::optional<Update> sync(const std::vector<std::string>& databaseList, bool force);

    std::vector<std::string> roots_;
    Deduper& keys_;
    SessionClaims claims_;
    std::vector<std::unique_ptr<Reader>> readers_;
    std::int64_t todayStartMs_ = 0;
    std::int64_t removedMalformedRows_ = 0;
};

}  // namespace agentspeed::alma
