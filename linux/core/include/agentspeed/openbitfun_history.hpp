#pragma once

#include <cstdint>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/model.hpp"
#include "agentspeed/openbitfun.hpp"
#include "agentspeed/openbitfun_session.hpp"

// METRICS 4.21 History, 8: OpenBitFun's part of the daily history, one entry per ledger date.
namespace agentspeed::history {

// One ledger date: its record file and projection together, with the responses of its records timed with every turn
// file they need and no waiting, each key once (the first copy read), in reading order.
struct OpenBitFunDate {
    struct Part {
        std::string path;
        std::int64_t size = 0, modifiedMs = 0;
        bool operator==(const Part&) const = default;
    };
    // The entry's store key: `<ledger path>#<D>`.
    std::string key, ledger, date;
    std::vector<ParsedResponse> responses;
    // The identity: the date's files, and the `metadata.json` of every session folder its records name (-1: missing).
    std::vector<Part> files, sessions;
    // The identity in the store's two numbers: the files' total size and a hash of every part.
    std::int64_t size = 0, modified = 0;
};

// Plans the ledger dates whose identity changed since the store's, and keeps each ledger file's session ids and each
// session folder's documents in memory so the next analysis of this run reads less. Not thread-safe: owned by the
// analyzer.
class OpenBitFunPlanner {
public:
    // `unchanged(key, size, modified)` says whether the stored entry still holds; ledgers in list order, dates in order.
    std::vector<OpenBitFunDate> plan(const std::vector<openbitfun::Root>& roots,
                                     const std::function<bool(const std::string&, std::int64_t, std::int64_t)>& unchanged);
    int discovered() const { return discovered_; }
    // Files of the dates read that do not parse or have no `records` array.
    int unreadable() const { return unreadable_; }

    static std::pair<std::int64_t, std::int64_t> identity(const std::vector<OpenBitFunDate::Part>& files,
                                                          const std::vector<OpenBitFunDate::Part>& sessions);

private:
    struct Named {
        openbitfun::FileId id;
        std::vector<std::string> sessionIds;
    };
    openbitfun::SessionFolder& folderAt(const std::string& folder);

    std::map<std::string, std::unique_ptr<openbitfun::SessionFolder>> folders_;
    std::map<std::string, Named> named_;
    int discovered_ = 0, unreadable_ = 0;
};

// The agent id of an OpenBitFun agent entry `<ledger path>#<D>|<agent id>`, and the date's key before it.
std::optional<std::pair<std::string, std::string>> openBitFunAgentEntry(const std::string& path);

}  // namespace agentspeed::history
