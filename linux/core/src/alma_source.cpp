#include "agentspeed/alma_source.hpp"

#include <algorithm>
#include <iterator>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/pricing.hpp"

namespace agentspeed::alma {

// MARK: - Reader

void Reader::reset() {
    release();
    state_ = State(path_);
    positions_.clear();
    stamp_.reset();
    identity_.reset();
}

std::optional<Update> Reader::refresh(std::int64_t todayStartMs, Deduper& keys) {
    Update update;
    if (!isDatabaseFile(path_)) {
        if (!exists()) return std::nullopt;
        update.removed = state_.agentIds();
        reset();
        status_ = Status::Missing;
        return update;
    }
    const auto stamp = sqlite::stampOf(path_);
    std::optional<Identity> identity;
    if (const auto s = fsx::statOf(path_)) identity = Identity{s->device, s->inode};
    const bool settled = status_ == Status::Ready || status_ == Status::Unsupported;
    if (settled && stamp && stamp == stamp_ && identity == identity_) return std::nullopt;

    // Another file at the path starts over. A file that only shrank does not: Alma returns free pages to the disk while it
    // is idle.
    if (identity_ && identity && *identity_ != *identity) {
        update.removed = state_.agentIds();
        reset();
    }
    try {
        const auto database = Database::open(path_);
        auto found = database.snapshot([&] { return read(database, todayStartMs - kStartupWindowMs); });
        status_ = Status::Ready;
        positions_ = std::move(found.newest);
        update.seeded = found.seeded;
        std::set<std::string> touched;
        for (auto& call : state_.apply(found.batch, [&](const std::string& name) { return claims_.claim(name, position_); }, touched)) {
            if (keys.ownedByOther(call.key, path_)) continue;
            // Only the key's first emission counts a request. Reading it again updates the response.
            const bool completion = keys.tryClaim(call.key, path_);
            update.responses.emplace_back(std::move(call), completion);
        }
        for (const auto& name : touched) update.agents[state_.agentId(name)] = state_.agent(name);
        stamp_ = stamp;
        identity_ = identity;
    } catch (const UnsupportedSchema&) {
        status_ = Status::Unsupported;
        stamp_ = stamp;
        identity_ = identity;
    } catch (const sqlite::Error&) {
        // Tried again at the next check.
        status_ = Status::Unreadable;
    }
    // Removed agents read again in the same pass stay.
    std::erase_if(update.removed, [&](const std::string& id) { return update.agents.contains(id); });
    return update;
}

// One snapshot's rows, and the newest row of each table for the next read.
Reader::Read Reader::read(const Database& database, std::int64_t since) const {
    Read out;
    out.seeded = positions_.empty() ||
                 !std::all_of(positions_.begin(), positions_.end(), [&](const auto& seen) { return database.holds(seen.first, seen.second); });
    const auto window = pricing::UtcDay(since).label();
    const auto selection = [&](Table table) { return out.seeded ? Selection::since(window) : Selection::after(positions_.at(table).rowid); };
    // The query compares dates. A row without a valid time is read: it counts as malformed.
    const auto isEarly = [&](const std::optional<std::int64_t>& ms) { return out.seeded && ms && *ms < since; };

    auto& batch = out.batch;
    batch.steps = database.steps(selection(Table::Steps));
    std::erase_if(batch.steps, [&](const Step& step) { return isEarly(step.createdMs); });
    batch.ops = database.ops(selection(Table::Ops));
    std::erase_if(batch.ops, [&](const Op& op) { return isEarly(op.startedMs); });
    batch.rows = database.auxRows(selection(Table::Aux));
    auto usage = database.usageRows(selection(Table::Usage));
    std::move(usage.begin(), usage.end(), std::back_inserter(batch.rows));
    std::erase_if(batch.rows, [&](const UsageRow& row) { return isEarly(row.timeMs); });

    std::set<std::string> others;
    if (!out.seeded) others = state_.busyOps();
    for (const auto& step : batch.steps) others.insert(step.op);
    for (const auto& op : batch.ops) others.erase(op.id);
    auto again = database.opsOf(others);
    std::move(again.begin(), again.end(), std::back_inserter(batch.ops));

    std::set<std::string> threads;
    for (const auto& op : batch.ops) {
        if (op.thread) threads.insert(*op.thread);
    }
    batch.threads = database.threads(threads);
    batch.providers = database.providers();
    for (const auto table : kTables) out.newest[table] = database.newest(table);
    return out;
}

// MARK: - Source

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
    for (const auto& reader : readers_) total += reader->state().malformedRows();
    return total;
}

std::vector<Agent> Source::agents() const {
    std::vector<Agent> out;
    for (const auto& reader : readers_) {
        for (auto& agent : reader->state().agents()) out.push_back(std::move(agent));
    }
    return out;
}

std::optional<std::string> Source::cwdOf(const std::string& agentId) const {
    for (const auto& reader : readers_) {
        if (auto cwd = reader->state().cwdOf(agentId)) return cwd;
    }
    return std::nullopt;
}

int Source::activeSessionCount(std::int64_t todayStartMs) const {
    int total = 0;
    for (const auto& reader : readers_) total += reader->state().activeSessionCount(todayStartMs);
    return total;
}

std::vector<Update> Source::seed(std::int64_t todayStartMs) {
    todayStartMs_ = todayStartMs;
    std::vector<Update> updates;
    if (auto removed = sync(databases(roots_), true)) updates.push_back(std::move(*removed));
    for (auto& update : refresh()) updates.push_back(std::move(update));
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
    const bool same = std::equal(databaseList.begin(), databaseList.end(), readers_.begin(), readers_.end(),
                                 [](const std::string& path, const auto& reader) { return reader->path() == path; });
    if (!force && same) return std::nullopt;
    Update removed;
    for (const auto& reader : readers_) {
        for (auto& id : reader->state().agentIds()) removed.removed.push_back(std::move(id));
        removedMalformedRows_ += reader->state().malformedRows();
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

}  // namespace agentspeed::alma
