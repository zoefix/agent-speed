#include "agentspeed/minimax_history.hpp"

#include <map>
#include <set>

#include "agentspeed/history.hpp"
#include "agentspeed/minimax_state.hpp"

namespace agentspeed::history {

std::pair<std::int64_t, std::int64_t> MiniMaxPlanner::identity(const minimax::SessionStats& stats, std::optional<std::int64_t> updatedMs) {
    // The "advisor" salt rereads sessions analyzed before advisor calls counted (METRICS 4.24), no other source.
    const auto text = "advisor|" + std::to_string(stats.maxMessageId) + "|" + std::to_string(stats.tokens) + "|" + std::to_string(stats.maxTokenId) + "|" +
                      (updatedMs ? std::to_string(*updatedMs) : std::string("-"));
    return {stats.messages, static_cast<std::int64_t>(fnv1a(text))};
}

std::vector<MiniMaxSession> MiniMaxPlanner::plan(const std::vector<minimax::Root>& roots,
                                                 const std::function<bool(const std::string&, std::int64_t, std::int64_t)>& unchanged) {
    discovered_ = 0;
    unreadable_ = 0;
    std::vector<MiniMaxSession> planned;
    std::set<std::string> claimed;
    Deduper keys;
    for (const auto& path : minimax::databases(roots)) {
        ++discovered_;
        try {
            const auto database = minimax::Database::open(path);
            database.snapshot([&] {
                const auto stats = database.stats();
                std::vector<std::pair<minimax::SessionRow, std::pair<std::int64_t, std::int64_t>>> changed;
                for (const auto& session : database.sessions()) {
                    if (!claimed.insert(session.id).second) continue;
                    const auto stat = stats.find(session.id);
                    if (stat == stats.end()) continue;
                    const auto id = identity(stat->second, session.updatedMs);
                    if (!unchanged(database.agentId(session.id), id.first, id.second)) changed.emplace_back(session, id);
                }
                if (changed.empty()) return;
                minimax::State state(path, keys);
                database.addOwners(state.owners());
                std::set<std::string> ids;
                for (const auto& [session, id] : changed) {
                    state.addSession(session);
                    ids.insert(session.id);
                }
                std::map<std::string, std::vector<minimax::TokenRow>> tokens;
                for (auto& row : database.tokensOf(ids)) tokens[*row.sessionId].push_back(std::move(row));
                // One session at a time: only its parsed rows are held.
                for (const auto& [session, id] : changed) {
                    minimax::Batch batch;
                    batch.messages = database.messagesOf(session.id);
                    batch.tokens = std::move(tokens[session.id]);
                    std::set<std::string> touched;
                    MiniMaxSession entry{database.agentId(session.id), path, {}, {}, id.first, id.second};
                    std::vector<std::string> order;
                    std::map<std::string, ParsedResponse> latest;
                    for (auto& emitted : state.apply(batch, touched)) {
                        if (emitted.response) {
                            const auto& key = emitted.response->key;
                            if (!latest.contains(key)) order.push_back(key);
                            if (emitted.completion) entry.completions.push_back({key, std::nullopt});
                            latest[key] = std::move(*emitted.response);
                        } else if (emitted.tool && emitted.tool->action.resultMs) {
                            entry.completions.push_back({emitted.tool->responseKey, emitted.tool->action});
                        }
                    }
                    for (const auto& key : order) entry.responses.push_back(std::move(latest[key]));
                    planned.push_back(std::move(entry));
                }
            });
        } catch (const minimax::UnsupportedSchema&) {
        } catch (const sqlite::Error&) {
            ++unreadable_;
        }
    }
    return planned;
}

}  // namespace agentspeed::history
