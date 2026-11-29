#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

#include "agentspeed/model.hpp"
#include "agentspeed/openbitfun.hpp"
#include "agentspeed/openbitfun_ledger.hpp"
#include "agentspeed/openbitfun_session.hpp"

// METRICS 4.21: OpenBitFun's location list read as the source reads it — the ledgers' records, the session folders that
// time them, and one agent per tracked session. Not thread-safe.
namespace agentspeed::openbitfun {

// A tracked session folder, or the records of a session id no home has a folder for (`<ledger path>#<session id>`).
struct Agent {
    std::string id, sessionId;
    SessionFolder* folder = nullptr;
    // The metadata as the session was last tracked; null when it does not parse.
    std::shared_ptr<const Metadata> metadata;
    std::optional<std::string> parentId, model;
    Phase phase = Phase::Idle;
    std::optional<std::int64_t> phaseSinceMs, lastLineMs;
    // The latest end of its settled responses, and the end of each response that may still get exact timing.
    std::optional<std::int64_t> settledEndMs;
    std::map<std::string, std::int64_t> pendingEnds;

    std::optional<std::int64_t> latestEndMs() const;
    bool isSubagent() const { return metadata && metadata->subagent; }
    std::optional<std::string> cwdPath() const { return metadata ? metadata->workspacePath : std::nullopt; }
    std::string project() const;
    std::optional<std::int64_t> inFlightStartMs() const { return phase == Phase::Generating ? phaseSinceMs : std::nullopt; }
};

class Reader {
public:
    // The states of a record that may still change; a settled record (emitted exactly, emitted otherwise while it cannot
    // get exact timing any more, never emitted, or ended before today's window) keeps only its key.
    enum class State : std::uint8_t { Usage, Untimed, Waiting };
    struct Emission {
        ParsedResponse response;
        // Read from a ledger found after startup: it counts, but raises no live event.
        bool seeded = false;
        // Emitted before: exact timing replaces the stored response (METRICS 4.21 Updates).
        bool replaces = false;
    };
    // The 1-second check looks at ledger files written this recently, and at the turn files of sessions whose
    // `metadata.json` was.
    static constexpr std::int64_t kHotWindowMs = 2 * 60'000;
    // ... and at the `metadata.json` of tracked sessions active this recently (a killed OpenBitFun leaves its turn
    // `inprogress` for good).
    static constexpr std::int64_t kActiveWindowMs = 15 * 60'000;

    explicit Reader(std::vector<Root> roots) : roots_(std::move(roots)) {}

    // METRICS 4.21 Reading: the ledger files modified at `sinceMs` (todayStartMs − 15 min) or later, then the session
    // folders tracked by then; a response that ends before `sinceMs` is not emitted.
    void startup(std::int64_t sinceMs, std::int64_t nowMs);
    // The analysis (METRICS 8): every ledger file of every ledger, no waiting.
    void complete();
    // One read after startup; `sinceMs` is today's window. `full` (rediscovery): the roots and every session folder
    // again (a ledger or home found now is read as at startup), and every waiting record tried again. Otherwise the
    // 1-second check: the known ledgers' files new or written in the hot window, the tracked sessions active lately, and
    // the waiting records of a ledger that changed.
    void cycle(std::int64_t nowMs, std::int64_t sinceMs, bool full);

    // The responses the last call emitted, in order.
    const std::vector<Emission>& emitted() const { return emitted_; }
    const std::vector<std::string>& ledgers() const { return ledgers_; }
    const std::vector<std::string>& homes() const { return homes_; }
    bool detected() const { return !ledgers_.empty() || !homes_.empty(); }
    // Malformed elements per ledger with a file read (each file as last read), in the order they were first read.
    std::vector<std::pair<std::string, int>> malformed() const;
    std::int64_t malformedTotal() const;
    // Ledger files read that do not parse or have no `records` array, in the order they were last read.
    const std::vector<std::string>& unreadable() const { return unreadable_; }
    std::vector<std::string> waitingKeys() const;
    // Records that may still change, and records settled.
    std::size_t pendingCount() const { return entries_.size(); }
    std::size_t settledCount() const { return settled_.size(); }
    const std::vector<std::string>& agentIds() const { return agentOrder_; }
    const Agent* agent(const std::string& id) const;
    // Sessions with a response today, sub-agents not counted (METRICS 4.21 Detected).
    int sessionCount(std::int64_t todayStartMs) const;

private:
    struct Entry {
        std::string ledger, date;
        Record record;
        std::size_t order = 0;
        std::optional<State> state;
        // The agent that holds its response, when emitted.
        std::string agentId;
    };

    void discover();
    SessionFolder& folderAt(const std::string& folder);
    std::optional<std::string> folderOf(const std::string& sessionId, bool lookUp);
    Agent& agentOf(const std::string& ledger, const std::string& sessionId, bool lookUp);
    Agent& addAgent(std::string id, const std::string& sessionId, const std::optional<std::string>& folder);
    void track(const std::string& folder, const std::string& sessionId);
    std::vector<std::string> readFile(const std::string& ledger, const std::string& date, const std::string& path, bool lookUp);
    void evaluate(const std::string& key, std::optional<std::int64_t> nowMs, std::optional<std::int64_t> sinceMs, bool seeded);
    void setState(const std::string& key, Entry& entry, State state);
    // Keeps only the key: the response its agent holds, if any, is final.
    void settle(const std::string& key);
    void finish();
    std::vector<std::string> ordered(const std::set<std::string>& keys) const;

    std::vector<Root> roots_;
    std::vector<std::string> ledgers_, homes_;
    // Session id → its folder: the first home in list order, then the first `<key>` in ordinal order, has it.
    std::map<std::string, std::string> index_;
    std::map<std::string, std::string> indexByFolder_;
    std::vector<std::string> indexOrder_;
    // Session ids looked up without a folder since the last discovery.
    std::set<std::string> missing_;
    std::map<std::string, std::unique_ptr<SessionFolder>> folders_;
    // The ledgers and homes read so far: one found later is read as at startup.
    std::set<std::string> knownLedgers_, knownHomes_;
    // The records that may still change, by key; the keys of the others.
    std::unordered_map<std::string, Entry> entries_;
    std::unordered_set<std::string> settled_;
    std::size_t nextOrder_ = 0;
    std::map<std::string, std::set<std::string>> keysBySession_;
    std::set<std::string> waiting_;
    std::map<std::string, std::unique_ptr<Agent>> agents_;
    std::vector<std::string> agentOrder_;
    // Ledger file → its identity when last read or left unread at startup (nullopt: not a regular file then).
    std::map<std::string, std::optional<FileId>> files_;
    // Files the startup left unread: read with today's window when they change.
    std::set<std::string> unread_;
    std::map<std::string, std::pair<std::string, int>> fileMalformed_;
    std::vector<std::string> malformedLedgers_;
    std::vector<std::string> unreadable_;
    // The `metadata.json` of every session folder seen, and the turn files of every tracked one.
    std::map<std::string, std::optional<FileId>> sessionMeta_;
    std::map<std::string, std::map<std::string, std::optional<FileId>>> trackedTurns_;
    std::vector<Emission> emitted_;
};

}  // namespace agentspeed::openbitfun
