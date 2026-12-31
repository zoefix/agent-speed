#include "agentspeed/alma_state.hpp"

#include <algorithm>
#include <tuple>

#include "agentspeed/path_text.hpp"

namespace agentspeed::alma {

// Events are applied by time; ties: op starts, steps, usage rows, op ends, each by `rowid`.
struct State::Event {
    std::int64_t ms = 0;
    int order = 0;
    std::int64_t rowid = 0;
    AgentState* agent = nullptr;
    Phase phase = Phase::Idle;
    std::string op;
};

// An event earlier than the one that last set the phase changes nothing but the last line.
void State::AgentState::apply(const Event& event) {
    lastLineMs = std::max(event.ms, lastLineMs.value_or(event.ms));
    if (phaseSinceMs && event.ms < *phaseSinceMs) return;
    phase = event.phase;
    phaseSinceMs = event.ms;
    phaseOp = event.op;
}

std::set<std::string> State::busyOps() const {
    std::set<std::string> out;
    for (const auto& [name, state] : agents_) {
        if (state.phase != Phase::Idle) out.insert(state.phaseOp);
    }
    return out;
}

std::vector<ParsedResponse> State::apply(const Batch& batch, const Owns& owns, std::set<std::string>& touched) {
    std::vector<ParsedResponse> calls;
    std::vector<Event> events;
    std::map<std::string, const Op*> known;
    for (const auto& op : batch.ops) {
        if (batch.providers.isOtherAgent(op.providerId) || !owns(op.agent())) continue;
        known[op.id] = &op;
        touched.insert(op.agent());
        auto& state = agents_[op.agent()];
        describe(state, op, batch);
        if (ops_.insert(op.id).second) {
            if (op.startedMs) {
                events.push_back({*op.startedMs, 0, op.rowid, &state, Phase::Generating, op.id});
            } else {
                ++state.malformed;
            }
        }
        if (!op.isRunning && op.endedMs) events.push_back({*op.endedMs, 3, op.rowid, &state, Phase::Idle, op.id});
    }
    for (const auto& step : batch.steps) {
        const auto found = known.find(step.op);
        if (found == known.end()) continue;
        const auto& op = *found->second;
        auto& state = agents_.at(op.agent());
        if (!step.createdMs) {
            ++state.malformed;
            continue;
        }
        events.push_back({*step.createdMs, 1, step.rowid, &state, step.type == "call_tool" ? Phase::Generating : Phase::Idle, op.id});
        if (auto call = callOf(step, op, batch.providers, path_)) calls.push_back(std::move(*call));
    }
    for (const auto& row : batch.rows) {
        if (batch.providers.isOtherAgent(splitModel(row.model).second) || (row.thread && !owns(*row.thread))) continue;
        if (auto call = callOf(row, batch.providers, path_)) calls.push_back(std::move(*call));
        // The end of a steered turn, whose op stays `running`.
        if (!row.thread || !row.writtenMs) continue;
        const auto thread = agents_.find(*row.thread);
        if (thread == agents_.end()) continue;
        touched.insert(*row.thread);
        events.push_back({*row.writtenMs, 2, row.rowid, &thread->second, Phase::Idle, {}});
    }
    std::stable_sort(events.begin(), events.end(),
                     [](const Event& a, const Event& b) { return std::tie(a.ms, a.order, a.rowid) < std::tie(b.ms, b.order, b.rowid); });
    for (const auto& event : events) event.agent->apply(event);
    std::sort(calls.begin(), calls.end(), [](const ParsedResponse& a, const ParsedResponse& b) {
        return std::tie(a.endMs, a.key) < std::tie(b.endMs, b.key);
    });
    return calls;
}

// Its thread's project and side chat, and the model of its latest op that names one.
void State::describe(AgentState& state, const Op& op, const Batch& batch) const {
    const auto thread = op.thread ? batch.threads.find(*op.thread) : batch.threads.end();
    const bool exists = thread != batch.threads.end();
    state.isSubagent = op.isSubagent;
    state.thread = op.thread;
    state.folder = exists ? thread->second.folder : std::nullopt;
    state.sideParent = exists ? thread->second.sideParent : std::nullopt;
    auto model = modelOf(op, batch.providers).first;
    if (!model || !op.startedMs) return;
    const auto from = std::make_pair(*op.startedMs, op.rowid);
    if (state.modelOp && *state.modelOp > from) return;
    state.model = std::move(model);
    state.modelOp = from;
}

Agent State::agent(const std::string& name) const {
    const auto& state = agents_.at(name);
    Agent a;
    a.id = agentId(name);
    a.project = state.folder ? path_text::basename(*state.folder) : std::string();
    if (a.project.empty()) a.project = kNoProject;
    a.cwdPath = state.folder;
    a.model = state.model;
    if (const auto& parent = state.isSubagent ? state.thread : state.sideParent; parent && *parent != name) a.parentAgentId = agentId(*parent);
    a.isSubagent = state.isSubagent;
    a.phase = state.phase;
    if (state.phase == Phase::Generating) a.inFlightStartMs = state.phaseSinceMs;
    a.lastLineMs = state.lastLineMs;
    a.malformedRows = state.malformed;
    return a;
}

std::vector<Agent> State::agents() const {
    std::vector<Agent> out;
    for (const auto& [name, state] : agents_) out.push_back(agent(name));
    return out;
}

std::vector<std::string> State::agentIds() const {
    std::vector<std::string> out;
    for (const auto& [name, state] : agents_) out.push_back(agentId(name));
    return out;
}

int State::malformedRows() const {
    int total = 0;
    for (const auto& [name, state] : agents_) total += state.malformed;
    return total;
}

std::optional<std::string> State::cwdOf(const std::string& id) const {
    const auto prefix = path_ + "#";
    if (!id.starts_with(prefix)) return std::nullopt;
    const auto found = agents_.find(id.substr(prefix.size()));
    return found == agents_.end() ? std::nullopt : found->second.folder;
}

int State::activeSessionCount(std::int64_t todayStartMs) const {
    return static_cast<int>(std::count_if(agents_.begin(), agents_.end(), [&](const auto& entry) {
        return !entry.second.isSubagent && entry.second.lastLineMs && *entry.second.lastLineMs >= todayStartMs;
    }));
}

}  // namespace agentspeed::alma
