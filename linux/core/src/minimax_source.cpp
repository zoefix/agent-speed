#include "agentspeed/minimax_source.hpp"

#include <algorithm>
#include <limits>

#include "agentspeed/fs_util.hpp"

namespace agentspeed::minimax {

namespace {

constexpr std::int64_t kMinMs = std::numeric_limits<std::int64_t>::min();

std::int64_t saturatingMinus(std::int64_t value, std::int64_t delta) { return value < kMinMs + delta ? kMinMs : value - delta; }

}  // namespace

// MARK: - Reader

void Reader::reset() {
    release();
    state_.reset();
    foreign_.clear();
    maxMessage_ = 0;
    maxToken_ = 0;
    stamp_.reset();
    identity_.reset();
    needsSeed_ = true;
}

std::optional<Update> Reader::refresh(std::int64_t todayStartMs, Deduper& keys) {
    if (!isDatabaseFile(path_)) {
        if (!exists()) return std::nullopt;
        Update gone;
        gone.removed = agentIds();
        reset();
        status_ = Status::Missing;
        return gone;
    }
    const auto stamp = sqlite::stampOf(path_);
    std::optional<Identity> identity;
    if (const auto s = fsx::statOf(path_)) identity = Identity{s->device, s->inode};
    // File times have the kernel clock's resolution: a replaced database can keep the stamp, so its identity counts too.
    if (stamp && stamp == stamp_ && identity == identity_ && (status_ == Status::Unsupported || (status_ == Status::Ready && !needsSeed_))) {
        return std::nullopt;
    }

    // Another file at the path or a database that shrank is read again like at startup; its keys update their responses.
    const bool replaced = stamp_ && stamp &&
                          ((identity_ && identity && *identity_ != *identity) || stamp->databaseLength < stamp_->databaseLength);
    Update update;
    if (replaced) {
        update.removed = agentIds();
        reset();
    }
    try {
        const auto database = Database::open(path_);
        const bool seeding = needsSeed_;
        if (seeding || !state_) {
            release();
            foreign_.clear();
            state_ = std::make_unique<State>(path_, keys);
        }
        const auto batch = database.snapshot([&] { return readSnapshot(database, seeding, todayStartMs); });
        status_ = Status::Ready;
        needsSeed_ = false;
        update.seeded = seeding;
        std::set<std::string> touched;
        update.emitted = state_->apply(batch, touched);
        for (const auto& session : touched) update.agents[state_->agentId(session)] = state_->agent(session);
        stamp_ = stamp;
        identity_ = identity;
    } catch (const UnsupportedSchema&) {
        status_ = Status::Unsupported;
        stamp_ = stamp;
        identity_ = identity;
    } catch (const sqlite::Error&) {
        status_ = Status::Unreadable;
    }
    // Removed agents read again in the same pass stay.
    std::erase_if(update.removed, [&](const std::string& id) { return update.agents.contains(id); });
    return update;
}

// One snapshot's reads. Startup: every session listed (each claimed unless an earlier database has it), the owner of
// every message, and every row of the sessions updated since the startup window began. Later: the rows above the highest
// ids seen, the pending rows again, the sessions of new rows, the ingress rows of the sessions not idle and of sessions
// read for the first time, and the status of the pending rows' turns.
Batch Reader::readSnapshot(const Database& database, bool seeding, std::int64_t todayStartMs) {
    Batch batch;
    auto& state = *state_;
    if (seeding) {
        const auto listed = database.sessions();
        claimSessions(listed);
        database.addOwners(state.owners());
        const auto since = saturatingMinus(todayStartMs, kStartupWindowMs);
        std::set<std::string> chosen;
        for (const auto& session : listed) {
            if (state.knows(session.id) && session.updatedMs && *session.updatedMs >= since) chosen.insert(session.id);
        }
        for (const auto& session : chosen) {
            for (auto& row : database.messagesOf(session)) batch.messages.push_back(std::move(row));
        }
        std::sort(batch.messages.begin(), batch.messages.end(), [](const MessageRow& a, const MessageRow& b) { return a.id < b.id; });
        batch.tokens = database.tokensOf(chosen);
        batch.turns = database.ingressOf(chosen);
        maxMessage_ = database.maxMessageId();
        maxToken_ = database.maxTokenId();
        return batch;
    }
    batch.messages = database.messagesAfter(maxMessage_);
    for (const auto& row : batch.messages) {
        if (row.msgId && row.sessionId) state.owners().add(*row.msgId, *row.sessionId);
    }
    batch.again = database.messagesIn(state.pendingIds());
    batch.tokens = database.tokensAfter(maxToken_);
    std::set<std::string> unknown, busy = state.busySessions();
    const auto note = [&](const std::optional<std::string>& session) {
        if (!session) return;
        if (!state.knows(*session) && !foreign_.contains(*session)) unknown.insert(*session);
        if (!state.tracks(*session)) busy.insert(*session);
    };
    for (const auto& row : batch.messages) note(row.sessionId);
    for (const auto& row : batch.tokens) note(row.sessionId);
    if (!unknown.empty()) claimSessions(database.sessions(unknown));
    batch.turns = database.ingressOf(busy);
    batch.status = database.turnStatus(state.pendingTurns());
    if (!batch.messages.empty()) maxMessage_ = std::max(maxMessage_, batch.messages.back().id);
    if (!batch.tokens.empty()) maxToken_ = std::max(maxToken_, batch.tokens.back().id);
    return batch;
}

void Reader::claimSessions(const std::vector<SessionRow>& listed) {
    for (const auto& session : listed) {
        if (state_->knows(session.id) || foreign_.contains(session.id)) continue;
        if (claims_.claim(session.id, position_)) {
            state_->addSession(session);
        } else {
            foreign_.insert(session.id);
        }
    }
}

// MARK: - Source

std::string Source::displayRoot() const { return minimax::displayRoot(roots_); }

bool Source::available() const {
    return std::any_of(readers_.begin(), readers_.end(), [](const auto& r) { return r->exists(); }) || !databases(roots_).empty();
}

bool Source::unsupported() const {
    return std::any_of(readers_.begin(), readers_.end(), [](const auto& r) { return r->status() == Status::Unsupported; });
}

int Source::unreadableCount() const {
    return static_cast<int>(std::count_if(readers_.begin(), readers_.end(), [](const auto& r) { return r->status() == Status::Unreadable; }));
}

std::int64_t Source::malformedRows() const {
    std::int64_t total = removedMalformedRows_;
    for (const auto& reader : readers_) total += reader->malformedRows();
    return total;
}

std::vector<Agent> Source::agents() const {
    std::vector<Agent> out;
    for (const auto& reader : readers_) {
        for (auto& agent : reader->agents()) out.push_back(std::move(agent));
    }
    return out;
}

std::optional<std::string> Source::cwdOf(const std::string& agentId) const {
    for (const auto& reader : readers_) {
        if (auto cwd = reader->cwdOf(agentId)) return cwd;
    }
    return std::nullopt;
}

int Source::activeSessionCount(std::int64_t todayStartMs) const {
    int total = 0;
    for (const auto& reader : readers_) total += reader->activeSessionCount(todayStartMs);
    return total;
}

std::vector<Update> Source::seed(std::int64_t todayStartMs) {
    todayStartMs_ = todayStartMs;
    std::vector<Update> updates;
    if (auto removed = sync(databases(roots_), true)) updates.push_back(std::move(*removed));
    for (auto& reader : readers_) {
        if (auto update = reader->refresh(todayStartMs, keys_)) updates.push_back(std::move(*update));
    }
    return updates;
}

std::vector<Update> Source::refresh() {
    std::vector<Update> updates;
    for (auto& reader : readers_) {
        if (auto update = reader->refresh(todayStartMs_, keys_)) updates.push_back(std::move(*update));
    }
    return updates;
}

std::vector<Update> Source::rediscover(std::int64_t todayStartMs) {
    todayStartMs_ = todayStartMs;
    std::vector<Update> updates;
    if (auto removed = sync(databases(roots_), false)) updates.push_back(std::move(*removed));
    for (auto& update : refresh()) updates.push_back(std::move(update));
    return updates;
}

std::optional<Update> Source::sync(const std::vector<std::string>& databaseList, bool force) {
    const bool same = databaseList.size() == readers_.size() &&
                      std::equal(databaseList.begin(), databaseList.end(), readers_.begin(),
                                 [](const std::string& path, const auto& reader) { return reader->path() == path; });
    if (!force && same) return std::nullopt;
    Update removed;
    for (const auto& reader : readers_) {
        for (auto& id : reader->agentIds()) removed.removed.push_back(std::move(id));
        removedMalformedRows_ += reader->malformedRows();
        reader->release();
    }
    readers_.clear();
    for (std::size_t i = 0; i < databaseList.size(); ++i) {
        readers_.push_back(std::make_unique<Reader>(databaseList[i], claims_, static_cast<int>(i)));
    }
    if (!removed.changed()) return std::nullopt;
    removed.seeded = true;
    return removed;
}

}  // namespace agentspeed::minimax
