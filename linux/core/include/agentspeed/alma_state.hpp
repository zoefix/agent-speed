#pragma once

#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/alma.hpp"
#include "agentspeed/model.hpp"

// METRICS 4.25 Agents and phase: one database's threads and sub-agent runs as agents, from the rows each read hands over.
namespace agentspeed::alma {

// A thread or a sub-agent's run as the engine sees it.
struct Agent {
    std::string id, project;
    // The folder of the thread's project (METRICS 10.6).
    std::optional<std::string> cwdPath, model;
    // The agent of a sub-agent's thread, or of the thread a side chat is beside; the monitor links it when it is tracked.
    std::optional<std::string> parentAgentId;
    bool isSubagent = false;
    Phase phase = Phase::Idle;
    std::optional<std::int64_t> inFlightStartMs, lastLineMs;
    int malformedRows = 0;
    bool operator==(const Agent&) const = default;
};

// The rows of one read, fetched in one snapshot before anything is applied.
struct Batch {
    // Ops read for the first time and ops read again.
    std::vector<Op> ops;
    std::vector<Step> steps;
    // Aux rows and usage rows.
    std::vector<UsageRow> rows;
    std::map<std::string, Thread> threads;
    Providers providers;
};

class State {
public:
    // Whether this database reads a thread or a sub-agent's run (METRICS 2.1 Databases).
    using Owns = std::function<bool(const std::string&)>;

    explicit State(std::string path) : path_(std::move(path)) {}

    std::string agentId(const std::string& name) const { return path_ + "#" + name; }
    // The ops that set the phase of the agents that are not idle.
    std::set<std::string> busyOps() const;

    // Applies one read and returns its calls in time order; `touched` gains the agents it read, by their id's last part.
    std::vector<ParsedResponse> apply(const Batch& batch, const Owns& owns, std::set<std::string>& touched);

    Agent agent(const std::string& name) const;
    std::vector<Agent> agents() const;
    std::vector<std::string> agentIds() const;
    int malformedRows() const;
    std::optional<std::string> cwdOf(const std::string& agentId) const;
    // Threads with a turn or a step today (DESIGN 5).
    int activeSessionCount(std::int64_t todayStartMs) const;

private:
    struct Event;
    struct AgentState {
        bool isSubagent = false;
        // The thread it is, or that started it.
        std::optional<std::string> thread;
        std::optional<std::string> folder, sideParent, model;
        // Start and `rowid` of the op that `model` is from.
        std::optional<std::pair<std::int64_t, std::int64_t>> modelOp;
        Phase phase = Phase::Idle;
        // The time of the event that last set the phase, and its op.
        std::optional<std::int64_t> phaseSinceMs;
        std::string phaseOp;
        std::optional<std::int64_t> lastLineMs;
        int malformed = 0;

        void apply(const Event& event);
    };

    void describe(AgentState& agent, const Op& op, const Batch& batch) const;

    std::string path_;
    std::map<std::string, AgentState> agents_;
    std::set<std::string> ops_;
};

}  // namespace agentspeed::alma
