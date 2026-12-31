#pragma once

#include <cstdint>
#include <functional>
#include <map>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/alma.hpp"
#include "agentspeed/model.hpp"
#include "agentspeed/sqlite.hpp"

// METRICS 4.25 History, 8: Alma's part of the daily history, one entry per UTC date of a chat database.
namespace agentspeed::history {

struct AlmaDate {
    // The entry's store key: `<database path>#<D>`.
    std::string key;
    // An op's with all its steps on the date it started, the aux and usage rows' on their own.
    std::vector<ParsedResponse> responses;
    // The date's row count, and a hash of all its counts.
    std::int64_t size = 0, modified = 0;
};

// Reads the dates whose identity changed since the store's, databases in list order. Not thread-safe: owned by the
// analyzer.
class AlmaPlanner {
public:
    // `unchanged(key, size, modified)` says whether the stored entry still holds.
    std::vector<AlmaDate> plan(const std::vector<std::string>& roots,
                               const std::function<bool(const std::string&, std::int64_t, std::int64_t)>& unchanged);
    int discovered() const { return discovered_; }
    int unreadable() const { return unreadable_; }

    static std::pair<std::int64_t, std::int64_t> identity(const alma::DateStats& stats);

private:
    struct Counted {
        sqlite::DatabaseStamp stamp;
        std::int64_t device = 0, inode = 0;
        std::map<std::string, alma::DateStats> dates;
    };
    // A database's row counts, read again only when its file or its `-wal` changed.
    const std::map<std::string, alma::DateStats>& datesOf(const alma::Database& database);

    std::map<std::string, Counted> counted_;
    int discovered_ = 0, unreadable_ = 0;
};

}  // namespace agentspeed::history
