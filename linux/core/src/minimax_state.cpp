#include "agentspeed/minimax_state.hpp"

#include <algorithm>
#include <limits>

#include "agentspeed/path_text.hpp"
#include "agentspeed/text.hpp"

namespace agentspeed::minimax {

namespace {

constexpr std::int64_t kMaxMs = std::numeric_limits<std::int64_t>::max();
constexpr std::int64_t kMinMs = std::numeric_limits<std::int64_t>::min();
// A step meets its token row within hours: older token rows and applied steps are forgotten once there are many.
constexpr std::size_t kTokenLimit = 8192;
constexpr std::int64_t kTokenWindowMs = 6 * 3'600'000;

std::int64_t saturatingAdd(std::int64_t a, std::int64_t b) {
    if (b > 0 && a > kMaxMs - b) return kMaxMs;
    if (b < 0 && a < kMinMs - b) return kMinMs;
    return a + b;
}

std::int64_t saturatingMinus(std::int64_t a, std::int64_t b) {
    if (b > 0 && a < kMinMs + b) return kMinMs;
    if (b < 0 && a > kMaxMs + b) return kMaxMs;
    return a - b;
}

bool visible(const std::optional<std::string>& value) { return value && text::hasVisibleText(*value); }

}  // namespace

// A row applied in time order: message rows by their time, token rows by `ts`, ingress rows by `completed_at_ms`; ties
// message rows, then token rows, then ingress rows, each by `id` (ingress rows by `turn_id`).
struct State::Event {
    std::int64_t ms = 0;
    int order = 0;
    std::int64_t id = 0;
    std::string turn;
    const MessageRow* row = nullptr;
    const TokenRecord* token = nullptr;
    std::string session;
};

void State::AgentState::note(std::optional<std::int64_t> ms) {
    if (ms && (!lastLineMs || *ms > *lastLineMs)) lastLineMs = ms;
}

// A change earlier than the change that last set the phase changes nothing.
bool State::AgentState::setPhase(Phase next, std::int64_t ms) {
    if (phaseSinceMs && ms < *phaseSinceMs) return false;
    phase = next;
    phaseSinceMs = ms;
    inFlightStartMs = next == Phase::Generating ? std::optional<std::int64_t>(ms) : std::nullopt;
    return true;
}

void State::addSession(const SessionRow& session) { sessions_.insert_or_assign(session.id, Session{session.parentId, session.cwd, session.model}); }

std::vector<std::int64_t> State::pendingIds() const {
    std::vector<std::int64_t> out;
    for (const auto& [id, owner] : pending_) out.push_back(id);
    return out;
}

std::set<std::string> State::pendingTurns() const {
    std::set<std::string> out;
    for (const auto& [id, owner] : pending_) {
        if (owner.second) out.insert(*owner.second);
    }
    return out;
}

std::set<std::string> State::busySessions() const {
    std::set<std::string> out;
    for (const auto& [session, agent] : agents_) {
        if (agent.phase != Phase::Idle) out.insert(session);
    }
    return out;
}

State::AgentState& State::agentOf(const std::string& session) { return agents_[session]; }

std::vector<Emitted> State::apply(const Batch& batch, std::set<std::string>& touched) {
    std::set<std::int64_t> present;
    for (const auto& row : batch.again) present.insert(row.id);
    std::erase_if(pending_, [&](const auto& entry) { return !present.contains(entry.first); });

    std::vector<Event> events;
    for (const auto& row : batch.messages) {
        if (row.sessionId && knows(*row.sessionId)) messageEvent(row, true, batch.status, events);
    }
    for (const auto& row : batch.again) {
        if (row.sessionId && knows(*row.sessionId)) messageEvent(row, false, batch.status, events);
    }
    for (const auto& row : batch.tokens) {
        if (!row.sessionId || !knows(*row.sessionId) || !row.ts) continue;
        auto& record = tokens_[row.id] = TokenRecord{row.id, *row.sessionId, row.turnId, row.model, *row.ts, row.counts};
        if (record.turn) {
            auto& ids = byTurn_[{record.session, *record.turn}];
            if (std::find(ids.begin(), ids.end(), row.id) == ids.end()) ids.push_back(row.id);
        }
        agentOf(record.session);
        Event e;
        e.ms = record.ts;
        e.order = 1;
        e.id = row.id;
        e.token = &record;
        e.session = record.session;
        events.push_back(std::move(e));
    }
    for (const auto& row : batch.turns) {
        if (!row.sessionId || !agents_.contains(*row.sessionId) || !row.turnId || !row.completedMs || !row.status) continue;
        if (*row.status != "completed" && *row.status != "failed" && *row.status != "aborted") continue;
        Event e;
        e.ms = *row.completedMs;
        e.order = 2;
        e.turn = *row.turnId;
        e.session = *row.sessionId;
        events.push_back(std::move(e));
    }
    for (const auto& e : events) touched.insert(e.session);
    for (const auto& row : batch.messages) {
        if (row.sessionId && knows(*row.sessionId)) touched.insert(*row.sessionId);
    }
    for (const auto& row : batch.again) {
        if (row.sessionId && knows(*row.sessionId)) touched.insert(*row.sessionId);
    }
    std::stable_sort(events.begin(), events.end(),
                     [](const Event& a, const Event& b) { return std::tie(a.ms, a.order, a.id, a.turn) < std::tie(b.ms, b.order, b.id, b.turn); });

    std::vector<Emitted> out;
    for (const auto& e : events) {
        if (e.token) {
            applyToken(*e.token);
        } else if (e.row) {
            applyRow(*e.row, out);
        } else {
            auto& agent = agents_.at(e.session);
            if (agent.setPhase(Phase::Idle, e.ms)) agent.note(e.ms);
        }
    }
    prune();
    return out;
}

void State::prune() {
    if (tokens_.size() <= kTokenLimit) return;
    std::int64_t newest = kMinMs;
    for (const auto& [id, record] : tokens_) newest = std::max(newest, record.ts);
    const auto cutoff = saturatingMinus(newest, kTokenWindowMs);
    std::erase_if(tokens_, [&](const auto& entry) {
        if (entry.second.ts >= cutoff) return false;
        paired_.erase(entry.first);
        return true;
    });
    std::erase_if(byTurn_, [&](auto& entry) {
        std::erase_if(entry.second, [&](std::int64_t id) { return !tokens_.contains(id); });
        return entry.second.empty();
    });
    std::erase_if(applied_, [&](const auto& entry) { return entry.second < cutoff; });
}

void State::messageEvent(const MessageRow& row, bool first, const std::map<std::string, std::string>& status, std::vector<Event>& events) {
    const auto& session = *row.sessionId;
    auto& agent = agentOf(session);
    if (!row.timeMs || !row.message) {
        if (first) {
            ++agent.malformed;
            agent.note(row.timeMs);
        }
        return;
    }
    agent.note(row.timeMs);
    // A fork's copy: the session of the lowest row of its `msg_id` owns the message.
    if (row.msgId && owners_.ownedByOther(*row.msgId, session)) {
        pending_.erase(row.id);
        return;
    }
    switch (row.message->kind) {
        case Message::Kind::Pending: {
            const auto state = row.turnId ? status.find(*row.turnId) : status.end();
            if (first || state == status.end() || state->second == "accepted") {
                pending_[row.id] = {session, row.turnId};
            } else {
                pending_.erase(row.id);
            }
            return;
        }
        case Message::Kind::Other: pending_.erase(row.id); return;
        case Message::Kind::User:
        case Message::Kind::Review:
        case Message::Kind::Step: break;
    }
    pending_.erase(row.id);
    Event e;
    e.ms = *row.timeMs;
    e.id = row.id;
    e.row = &row;
    e.session = session;
    events.push_back(std::move(e));
}

// A token row whose step was not applied before it: the step ended and its tools run.
void State::applyToken(const TokenRecord& record) {
    auto& agent = agents_.at(record.session);
    if (record.turn && applied_.contains({record.session, *record.turn, record.counts})) return;
    if (agent.setPhase(Phase::Tools, record.ts)) agent.note(record.ts);
}

void State::applyRow(const MessageRow& row, std::vector<Emitted>& out) {
    const auto& session = *row.sessionId;
    auto& agent = agents_.at(session);
    const auto ms = *row.timeMs;
    const auto& message = *row.message;
    if (message.kind == Message::Kind::User) {
        agent.setPhase(Phase::Generating, ms);
        return;
    }
    if (!row.msgId) {
        if (message.kind == Message::Kind::Step) agent.setPhase(message.hasTools ? Phase::Generating : Phase::Idle, ms);
        return;
    }
    const auto key = std::string(kKeyPrefix) + *row.msgId;
    if (message.kind == Message::Kind::Step) {
        if (keys_.ownedByOther(key, path_)) return;
        if (row.turnId) {
            const auto [applied, added] = applied_.try_emplace({session, *row.turnId, message.counts}, ms);
            if (!added) applied->second = std::max(applied->second, ms);
        }
        const auto* matched = match(session, row.turnId, message.counts);
        // `input` includes both caches: a step is a call when its input or its output is above 0.
        if (message.counts.input > 0 || message.counts.output > 0 || message.counts.cacheRead > 0 || message.counts.cacheWrite > 0) {
            stepCall(session, agent, key, row, matched, out);
        }
        agent.setPhase(message.hasTools ? Phase::Generating : Phase::Idle, ms);
    }

    // Consultations have their own usage even when the step has none. They never match a token row or change phase.
    for (const auto& advisor : message.advisors) {
        ParsedResponse response;
        response.key = key + "#" + advisor.callId;
        if (keys_.ownedByOther(response.key, path_)) continue;
        response.model = advisor.model;
        response.provider = advisor.provider;
        response.endMs = ms;
        if (advisor.durationMs) response.startMs = saturatingMinus(ms, *advisor.durationMs);
        response.tokens = advisor.tokens;
        emitResponse(session, agent, std::move(response), out, false);
    }
}

const State::TokenRecord* State::match(const std::string& session, const std::optional<std::string>& turn, const Counts& counts) {
    if (!turn) return nullptr;
    const auto ids = byTurn_.find({session, *turn});
    if (ids == byTurn_.end()) return nullptr;
    for (const auto id : ids->second) {
        const auto& record = tokens_.at(id);
        if (paired_.contains(id) || record.counts != counts) continue;
        paired_.insert(id);
        return &record;
    }
    return nullptr;
}

std::optional<std::string> State::turnModel(const std::string& session, const std::optional<std::string>& turn) const {
    if (!turn) return std::nullopt;
    const auto ids = byTurn_.find({session, *turn});
    if (ids == byTurn_.end() || ids->second.empty()) return std::nullopt;
    return tokens_.at(ids->second.front()).model;
}

// An advisor call keeps its own model for its cost; the agent shows the main model's (METRICS 4.24).
void State::emitResponse(const std::string& session, AgentState& agent, ParsedResponse response, std::vector<Emitted>& out,
                         bool setsModel) {
    response.source = SourceKind::MiniMaxCode;
    response.agentId = agentId(session);
    // Only the key's first emission counts a request. Reading it again updates the response.
    const bool completion = keys_.tryClaim(response.key, path_);
    if (setsModel && response.model) agent.model = response.model;
    out.push_back({std::move(response), completion, std::nullopt});
}

void State::stepCall(const std::string& session, AgentState& agent, const std::string& key, const MessageRow& row, const TokenRecord* matched,
                     std::vector<Emitted>& out) {
    const auto& message = *row.message;
    const auto ms = *row.timeMs;
    const auto r = message.requestMs;
    std::optional<std::int64_t> start;
    std::int64_t end = ms;
    if (!message.hasTools) {
        if (r) {
            start = saturatingMinus(ms, *r);
        } else if (matched && matched->ts <= ms) {
            start = matched->ts;
        }
    } else if (matched && r) {
        start = matched->ts;
        end = saturatingAdd(matched->ts, *r);
    } else if (r) {
        start = saturatingMinus(ms, *r);
    }
    std::optional<std::int64_t> first;
    if (start && message.decodeMs && *message.decodeMs <= saturatingMinus(end, *start)) first = end - *message.decodeMs;

    auto raw = matched ? matched->model : std::nullopt;
    if (!visible(raw)) raw = turnModel(session, row.turnId);
    if (!visible(raw)) raw = sessions_.at(session).model;
    auto [model, provider] = splitModel(raw);

    const auto& c = message.counts;
    ParsedResponse response;
    response.key = key;
    response.model = model;
    response.provider = provider;
    response.startMs = start;
    response.endMs = end;
    response.firstMs = first;
    response.tokens.input = std::min(TokenCounts::kMax, c.input + c.cacheRead + c.cacheWrite);
    response.tokens.cachedInput = c.cacheRead;
    response.tokens.cacheWriteInput = c.cacheWrite;
    response.tokens.output = c.output;
    emitResponse(session, agent, std::move(response), out);

    for (const auto& element : message.tools) {
        if (!element.id || !element.name || element.hasParent || agent.toolIds.contains(*element.id)) continue;
        agent.toolIds.insert(*element.id);
        Tool tool;
        tool.agentId = agentId(session);
        tool.callId = *element.id;
        tool.responseKey = key;
        tool.action.callMs = end;
        tool.action.tool = *element.name;
        tool.action.digest = element.digest;
        tool.action.model = model;
        if (element.done) {
            tool.action.resultMs = ms;
            tool.action.failed = element.failed;
        }
        out.push_back({std::nullopt, false, std::move(tool)});
    }
}

Agent State::agent(const std::string& session) const {
    const auto& state = agents_.at(session);
    const auto& info = sessions_.at(session);
    Agent a;
    a.id = agentId(session);
    a.sessionId = session;
    const auto name = info.cwd ? path_text::basename(*info.cwd) : std::string();
    a.project = name.empty() ? session : name;
    a.cwdPath = info.cwd;
    a.model = state.model ? state.model : splitModel(info.model).first;
    if (info.parent) a.parentAgentId = agentId(*info.parent);
    a.isSubagent = info.parent.has_value();
    a.phase = state.phase;
    a.inFlightStartMs = state.inFlightStartMs;
    a.lastLineMs = state.lastLineMs;
    a.malformedRows = state.malformed;
    return a;
}

std::vector<Agent> State::agents() const {
    std::vector<Agent> out;
    for (const auto& [session, state] : agents_) out.push_back(agent(session));
    return out;
}

std::vector<std::string> State::agentIds() const {
    std::vector<std::string> out;
    for (const auto& [session, state] : agents_) out.push_back(agentId(session));
    return out;
}

int State::malformedRows() const {
    int total = 0;
    for (const auto& [session, state] : agents_) total += state.malformed;
    return total;
}

std::optional<std::string> State::cwdOf(const std::string& id) const {
    const auto prefix = path_ + "#";
    if (id.compare(0, prefix.size(), prefix) != 0) return std::nullopt;
    const auto session = id.substr(prefix.size());
    if (!agents_.contains(session)) return std::nullopt;
    const auto info = sessions_.find(session);
    return info == sessions_.end() ? std::nullopt : info->second.cwd;
}

int State::activeSessionCount(std::int64_t todayStartMs) const {
    int count = 0;
    for (const auto& [session, state] : agents_) {
        const auto info = sessions_.find(session);
        if (state.lastLineMs && *state.lastLineMs >= todayStartMs && info != sessions_.end() && !info->second.parent) ++count;
    }
    return count;
}

}  // namespace agentspeed::minimax
