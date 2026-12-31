#pragma once

#include <functional>
#include <map>
#include <set>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <vector>

#include "agentspeed/dedupe.hpp"
#include "agentspeed/model.hpp"
#include "agentspeed/session_claims.hpp"
#include "agentspeed/sqlite.hpp"

// Alma desktop, METRICS 4.25. The only monitored file is chat_threads.db (including its WAL).
namespace agentspeed::alma {

std::string databasePath(const std::string& root);

struct Cursor {
    std::int64_t step = 0, usage = 0, aux = 0;
    std::set<std::string> totals;
};

struct Row {
    std::string sessionId;
    std::optional<std::string> parentId, directory, model;
    std::int64_t timeMs = 0;
    bool running = false;
    std::optional<ParsedResponse> response;
};

struct Agent {
    std::string id, sessionId;
    std::optional<std::string> parentSessionId;
    std::optional<std::string> project, model, cwd;
    Phase phase = Phase::Idle;
    std::optional<std::int64_t> startMs;
    std::int64_t lastMs = 0;
    bool operator==(const Agent&) const = default;
};

class UnsupportedSchema : public std::runtime_error {
public:
    UnsupportedSchema() : std::runtime_error("unsupported Alma database schema") {}
};

// One statement per read. Only advance the cursors after a complete snapshot.
std::vector<Row> read(const std::string& path, std::int64_t sinceMs = 0, Cursor* cursor = nullptr);

struct Update {
    std::vector<std::pair<ParsedResponse, bool>> responses;
    std::vector<Agent> agents;
    std::vector<std::string> removed;
    bool changed() const { return !responses.empty() || !agents.empty() || !removed.empty(); }
};

class Source {
public:
    static constexpr std::int64_t kBacklogWindowMs = 15 * 60'000;

    Source(std::string root, Deduper& deduper) : root_(std::move(root)), deduper_(deduper) {}

    std::string databasePath() const;
    bool available() const;
    bool unsupported() const { return unsupported_; }
    bool unreadable() const { return unreadable_; }
    std::vector<Agent> agents() const;
    std::optional<std::string> cwdOf(const std::string& id) const;
    int activeSessionCount(std::int64_t todayStartMs) const;
    bool isWatchedPath(const std::string& path) const;

    Update seed(std::int64_t todayStartMs);
    Update refresh(bool force = false);
    // METRICS 2.1 Databases: shared by the databases of the list; a session another one reads is skipped.
    void setClaims(SessionClaims* claims, int owner) {
        claims_ = claims;
        owner_ = owner;
    }

    // Monotonic milliseconds; replaceable in tests.
    std::function<std::int64_t()> clockMs;

private:
    struct Identity {
        std::int64_t device = 0, inode = 0;
        bool operator==(const Identity&) const = default;
    };
    static std::optional<Identity> identityOf(const std::string& path);

    std::string root_;
    Deduper& deduper_;
    Cursor cursor_;
    std::map<std::string, Agent> agents_;
    std::optional<sqlite::DatabaseStamp> stamp_;
    std::optional<Identity> identity_;
    std::optional<std::string> lastPath_;
    std::int64_t sinceMs_ = 0;
    std::optional<std::int64_t> lastReadMs_;
    bool unsupported_ = false, unreadable_ = false;
    SessionClaims* claims_ = nullptr;
    int owner_ = 0;
    bool claim(const std::string& sessionId) { return !claims_ || claims_->claim(sessionId, owner_); }
};

class SourceSet {
public:
    SourceSet(const std::vector<std::string>& roots, Deduper& deduper);

    const std::vector<std::unique_ptr<Source>>& sources() const { return sources_; }
    bool available() const;
    bool unsupported() const;
    // The first root whose database exists, else the first root (the path the source reports).
    std::string displayRoot() const;
    std::optional<std::string> cwdOf(const std::string& id) const;

    Update seed(std::int64_t todayStartMs);
    Update refresh();

private:
    std::vector<std::string> roots_;
    SessionClaims claims_;
    std::vector<std::unique_ptr<Source>> sources_;
};

}  // namespace agentspeed::alma
