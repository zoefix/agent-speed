#pragma once

#include <cstdint>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <tuple>
#include <vector>

#include "agentspeed/actions.hpp"
#include "agentspeed/dedupe.hpp"
#include "agentspeed/minimax.hpp"
#include "agentspeed/model.hpp"

// METRICS 4.24 Calls, Agents and phase: one database's sessions as agents, from the rows each read hands over. The live
// source and the history read their rows with the same rules.
namespace agentspeed::minimax {

inline constexpr std::string_view kKeyPrefix = "minimaxCode:";

// One session as the engine sees it.
struct Agent {
    std::string id, sessionId, project;
    // The session's working folder (METRICS 10.6).
    std::optional<std::string> cwdPath, model;
    // `<database path>#<parent_session_id>` of a sub-agent session; the monitor links it when that agent is tracked.
    std::optional<std::string> parentAgentId;
    bool isSubagent = false;
    Phase phase = Phase::Idle;
    std::optional<std::int64_t> inFlightStartMs, lastLineMs;
    int malformedRows = 0;
    bool operator==(const Agent&) const = default;
};

// A tool call the model made in a step (METRICS 6.10), with the key of the call that issued it.
struct Tool {
    std::string agentId, callId, responseKey;
    work::Action action;
};

// What one read emitted, in the order its rows were applied: a response (its key's first emission is a completion) or a
// tool call.
struct Emitted {
    std::optional<ParsedResponse> response;
    bool completion = false;
    std::optional<Tool> tool;
};

// One read's rows.
struct Batch {
    // New rows in `id` order, and the pending rows read again.
    std::vector<MessageRow> messages, again;
    std::vector<TokenRow> tokens;
    std::vector<IngressRow> turns;
    // The ingress status of the pending rows' turns.
    std::map<std::string, std::string> status;
};

class State {
public:
    // The calls' keys are claimed in `keys` for the database (METRICS 3.4): a key another database owns adds nothing.
    State(std::string path, Deduper& keys) : path_(std::move(path)), keys_(keys) {}

    const std::string& path() const { return path_; }
    std::string agentId(const std::string& session) const { return path_ + "#" + session; }
    Owners& owners() { return owners_; }

    // A session this database reads.
    void addSession(const SessionRow& session);
    bool knows(const std::string& session) const { return sessions_.contains(session); }
    bool tracks(const std::string& session) const { return agents_.contains(session); }
    // The pending rows (snapshots of steps whose `run_code` runs) and their turns.
    std::vector<std::int64_t> pendingIds() const;
    std::set<std::string> pendingTurns() const;
    // The sessions whose agents are not idle.
    std::set<std::string> busySessions() const;

    // Applies one read in time order; `touched` gains the sessions whose agents it read.
    std::vector<Emitted> apply(const Batch& batch, std::set<std::string>& touched);

    Agent agent(const std::string& session) const;
    std::vector<Agent> agents() const;
    std::vector<std::string> agentIds() const;
    int malformedRows() const;
    std::optional<std::string> cwdOf(const std::string& agentId) const;
    // Sessions that are not sub-agents with a row today (DESIGN 5).
    int activeSessionCount(std::int64_t todayStartMs) const;

private:
    struct Session {
        std::optional<std::string> parent, cwd, model;
    };
    struct TokenRecord {
        std::int64_t id = 0;
        std::string session;
        std::optional<std::string> turn, model;
        std::int64_t ts = 0;
        Counts counts;
    };
    struct AgentState {
        Phase phase = Phase::Idle;
        std::optional<std::int64_t> phaseSinceMs, inFlightStartMs, lastLineMs;
        std::optional<std::string> model;
        int malformed = 0;
        std::set<std::string> toolIds;

        void note(std::optional<std::int64_t> ms);
        bool setPhase(Phase next, std::int64_t ms);
    };
    struct Event;

    AgentState& agentOf(const std::string& session);
    void messageEvent(const MessageRow& row, bool first, const std::map<std::string, std::string>& status, std::vector<Event>& events);
    void applyToken(const TokenRecord& record);
    void applyRow(const MessageRow& row, std::vector<Emitted>& out);
    const TokenRecord* match(const std::string& session, const std::optional<std::string>& turn, const Counts& counts);
    std::optional<std::string> turnModel(const std::string& session, const std::optional<std::string>& turn) const;
    void prune();
    void stepCall(const std::string& session, AgentState& agent, const std::string& key, const MessageRow& row, const TokenRecord* matched,
                  std::vector<Emitted>& out);
    void emitResponse(const std::string& session, AgentState& agent, ParsedResponse response, std::vector<Emitted>& out,
                      bool setsModel = true);

    std::string path_;
    Deduper& keys_;
    Owners owners_;
    std::map<std::string, Session> sessions_;
    std::map<std::string, AgentState> agents_;
    std::map<std::int64_t, TokenRecord> tokens_;
    // Token row ids by (session, turn), in `id` order.
    std::map<std::pair<std::string, std::string>, std::vector<std::int64_t>> byTurn_;
    std::set<std::int64_t> paired_;
    // The steps applied, by (session, turn, counts), with the time of their row.
    std::map<std::tuple<std::string, std::string, Counts>, std::int64_t> applied_;
    // Pending row id → (session, turn).
    std::map<std::int64_t, std::pair<std::string, std::optional<std::string>>> pending_;
};

}  // namespace agentspeed::minimax
