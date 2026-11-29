#include "agentspeed/openbitfun_reader.hpp"

#include <algorithm>
#include <tuple>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/openbitfun_timing.hpp"
#include "agentspeed/path_text.hpp"

namespace agentspeed::openbitfun {

namespace {

struct LedgerFile {
    std::string date;
    int rank = 0;
    std::string path;
};

// A ledger's date-named files in reading order (by date, the record file first), whether they are regular or not.
std::vector<LedgerFile> ledgerFiles(const std::string& ledger) {
    std::vector<LedgerFile> found;
    const std::string folders[] = {fsx::join(ledger, kRecordFolder), ledger};
    for (int rank = 0; rank < 2; ++rank) {
        if (rank == 0 && !fsx::isPlainDirectory(folders[rank])) continue;
        for (const auto& name : names(folders[rank])) {
            if (auto date = dateKey(name)) found.push_back({std::move(*date), rank, fsx::join(folders[rank], name)});
        }
    }
    std::sort(found.begin(), found.end(),
              [](const LedgerFile& a, const LedgerFile& b) { return std::tie(a.date, a.rank) < std::tie(b.date, b.rank); });
    return found;
}

}  // namespace

std::optional<std::int64_t> Agent::latestEndMs() const {
    auto latest = settledEndMs;
    for (const auto& [key, end] : pendingEnds) {
        if (!latest || end > *latest) latest = end;
    }
    return latest;
}

std::string Agent::project() const {
    const auto cwd = cwdPath();
    auto name = cwd ? path_text::basename(*cwd) : std::string();
    return name.empty() ? sessionId : name;
}

// MARK: - State

std::vector<std::pair<std::string, int>> Reader::malformed() const {
    std::vector<std::pair<std::string, int>> out;
    for (const auto& ledger : malformedLedgers_) {
        int total = 0;
        for (const auto& [path, file] : fileMalformed_) total += file.first == ledger ? file.second : 0;
        out.emplace_back(ledger, total);
    }
    return out;
}

std::int64_t Reader::malformedTotal() const {
    std::int64_t total = 0;
    for (const auto& [path, file] : fileMalformed_) total += file.second;
    return total;
}

std::vector<std::string> Reader::waitingKeys() const { return ordered(waiting_); }

const Agent* Reader::agent(const std::string& id) const {
    const auto it = agents_.find(id);
    return it == agents_.end() ? nullptr : it->second.get();
}

int Reader::sessionCount(std::int64_t todayStartMs) const {
    int count = 0;
    for (const auto& [id, agent] : agents_) {
        const auto end = agent->latestEndMs();
        if (!agent->isSubagent() && end && *end >= todayStartMs) ++count;
    }
    return count;
}

// MARK: - Reading

void Reader::startup(std::int64_t sinceMs, std::int64_t nowMs) {
    discover();
    for (const auto& id : indexOrder_) {
        const auto& folder = index_.at(id);
        sessionMeta_[folder] = fileId(metadataPath(folder));
    }
    emitted_.clear();
    std::vector<std::string> keys;
    for (const auto& ledger : ledgers_) {
        for (const auto& file : ledgerFiles(ledger)) {
            const auto id = fileId(file.path);
            if (!id) continue;
            if (id->ms() >= sinceMs) {
                for (auto& key : readFile(ledger, file.date, file.path, false)) keys.push_back(std::move(key));
            } else {
                files_[file.path] = id;
                unread_.insert(file.path);
            }
        }
    }
    for (const auto& id : indexOrder_) {
        const auto& folder = index_.at(id);
        const auto& meta = sessionMeta_[folder];
        if (meta && meta->ms() >= sinceMs) track(folder, id);
    }
    knownLedgers_ = {ledgers_.begin(), ledgers_.end()};
    knownHomes_ = {homes_.begin(), homes_.end()};
    for (const auto& key : keys) evaluate(key, nowMs, sinceMs, false);
    finish();
}

void Reader::complete() {
    discover();
    emitted_.clear();
    std::vector<std::string> keys;
    for (const auto& ledger : ledgers_) {
        for (const auto& file : ledgerFiles(ledger)) {
            if (!fileId(file.path)) continue;
            for (auto& key : readFile(ledger, file.date, file.path, false)) keys.push_back(std::move(key));
        }
    }
    for (const auto& key : keys) evaluate(key, std::nullopt, std::nullopt, false);
    finish();
}

void Reader::cycle(std::int64_t nowMs, std::int64_t sinceMs, bool full) {
    emitted_.clear();
    // A response that ended before today's window keeps its times.
    std::vector<std::string> expired;
    for (const auto& [key, entry] : entries_) {
        const auto* holder = entry.agentId.empty() ? nullptr : agent(entry.agentId);
        if (!holder) continue;
        const auto end = holder->pendingEnds.find(key);
        if (end != holder->pendingEnds.end() && end->second < sinceMs) expired.push_back(key);
    }
    for (const auto& key : expired) settle(key);

    if (full) discover();
    const auto hotSinceNs = (nowMs - kHotWindowMs) * 1'000'000;
    std::set<std::string> newLedgers, newHomes;
    if (full) {
        for (const auto& ledger : ledgers_) {
            if (!knownLedgers_.contains(ledger)) newLedgers.insert(ledger);
        }
        for (const auto& home : homes_) {
            if (!knownHomes_.contains(home)) newHomes.insert(home);
        }
    }
    // A ledger found while running is read as at startup: its older files wait for a change.
    for (const auto& ledger : newLedgers) {
        for (const auto& file : ledgerFiles(ledger)) {
            const auto id = fileId(file.path);
            if (id && id->ms() < sinceMs) {
                files_[file.path] = id;
                unread_.insert(file.path);
            }
        }
    }
    std::vector<std::string> fresh;
    std::set<std::string> windowed, seeded, changedLedgers;
    for (const auto& ledger : ledgers_) {
        const bool found = newLedgers.contains(ledger);
        if (!full && !knownLedgers_.contains(ledger)) continue;
        for (const auto& file : ledgerFiles(ledger)) {
            const auto before = files_.find(file.path);
            bool skipped = false;
            if (found) {
                if (unread_.contains(file.path) || !fileId(file.path)) continue;
            } else {
                // The 1-second check leaves a file alone that has not been written for a while; rediscovery looks again.
                if (!full && before != files_.end() && before->second && before->second->writeNs < hotSinceNs) continue;
                const auto id = fileId(file.path);
                if (!id || (before != files_.end() && before->second == id)) continue;
                skipped = unread_.contains(file.path);
            }
            changedLedgers.insert(ledger);
            for (auto& key : readFile(ledger, file.date, file.path, !full)) {
                if (skipped || found) windowed.insert(key);
                if (found) seeded.insert(key);
                fresh.push_back(std::move(key));
            }
        }
    }

    // Session folders: every folder of the homes at rediscovery; every second the tracked ones active lately.
    std::set<std::string> metaChanged, changed;
    const auto look = [&](const std::string& folder, bool turns) {
        const auto id = fileId(metadataPath(folder));
        const auto before = sessionMeta_.find(folder);
        const bool metaDiffers = before == sessionMeta_.end() || before->second != id;
        if (metaDiffers) {
            metaChanged.insert(folder);
            changed.insert(folder);
        }
        sessionMeta_[folder] = id;
        const auto tracked = trackedTurns_.find(folder);
        if (tracked == trackedTurns_.end() || !(turns || metaDiffers || (id && id->writeNs >= hotSinceNs))) return;
        auto now = folderAt(folder).turnIdentity();
        if (now != tracked->second) {
            tracked->second = std::move(now);
            changed.insert(folder);
        }
    };
    if (full) {
        for (const auto& id : indexOrder_) look(index_.at(id), true);
    } else {
        const auto activeSinceNs = (nowMs - kActiveWindowMs) * 1'000'000;
        std::vector<std::string> active;
        for (const auto& [folder, turns] : trackedTurns_) {
            const auto meta = sessionMeta_.find(folder);
            const bool recent = meta == sessionMeta_.end() || (meta->second && meta->second->writeNs >= activeSinceNs);
            if (recent && indexByFolder_.contains(folder)) active.push_back(folder);
        }
        for (const auto& folder : active) look(folder, false);
    }
    const auto inNewHome = [&](const std::string& folder) {
        return std::any_of(newHomes.begin(), newHomes.end(), [&](const std::string& home) { return folder.starts_with(home + "/"); });
    };
    for (const auto& id : indexOrder_) {
        const auto& folder = index_.at(id);
        // A home found while running tracks its sessions as at startup.
        if (inNewHome(folder) && !agents_.contains(folder)) {
            const auto& meta = sessionMeta_[folder];
            if (!meta || meta->ms() < sinceMs) continue;
        }
        if (metaChanged.contains(folder) || (changed.contains(folder) && agents_.contains(folder))) track(folder, id);
    }
    if (full) {
        knownLedgers_ = {ledgers_.begin(), ledgers_.end()};
        knownHomes_ = {homes_.begin(), homes_.end()};
    }

    std::set<std::string> candidates(fresh.begin(), fresh.end());
    for (const auto& folder : changed) {
        const auto session = indexByFolder_.find(folder);
        if (session == indexByFolder_.end()) continue;
        if (const auto keys = keysBySession_.find(session->second); keys != keysBySession_.end()) {
            candidates.insert(keys->second.begin(), keys->second.end());
        }
    }
    for (const auto& key : waiting_) {
        if (full || changedLedgers.contains(entries_.at(key).ledger)) candidates.insert(key);
    }
    for (const auto& key : ordered(candidates)) {
        evaluate(key, nowMs, windowed.contains(key) ? std::optional<std::int64_t>(sinceMs) : std::nullopt, seeded.contains(key));
    }
    if (full || !candidates.empty() || !changed.empty() || !changedLedgers.empty() || !expired.empty()) finish();
}

// MARK: - Roots and sessions

void Reader::discover() {
    auto roots = rootsOf(roots_);
    ledgers_ = std::move(roots.ledgers);
    homes_ = std::move(roots.homes);
    index_.clear();
    indexByFolder_.clear();
    indexOrder_.clear();
    missing_.clear();
    for (const auto& home : homes_) {
        for (const auto& candidate : sessionCandidates(home)) {
            if (index_.contains(candidate.id) || !folderAt(candidate.folder).isSession(candidate.id)) continue;
            index_[candidate.id] = candidate.folder;
            indexByFolder_[candidate.folder] = candidate.id;
            indexOrder_.push_back(candidate.id);
        }
    }
    std::set<std::string> kept;
    for (const auto& [id, folder] : index_) kept.insert(folder);
    for (const auto& [id, agent] : agents_) {
        if (agent->folder) kept.insert(agent->folder->folder());
    }
    if (folders_.size() > kept.size()) std::erase_if(folders_, [&](const auto& entry) { return !kept.contains(entry.first); });
}

SessionFolder& Reader::folderAt(const std::string& folder) {
    auto& slot = folders_[folder];
    if (!slot) slot = std::make_unique<SessionFolder>(folder);
    return *slot;
}

std::optional<std::string> Reader::folderOf(const std::string& sessionId, bool lookUp) {
    if (const auto it = index_.find(sessionId); it != index_.end()) return it->second;
    if (!lookUp || missing_.contains(sessionId)) return std::nullopt;
    for (const auto& home : homes_) {
        for (const auto& folder : sessionCandidates(sessionId, home)) {
            if (!folderAt(folder).isSession(sessionId)) continue;
            index_[sessionId] = folder;
            indexByFolder_[folder] = sessionId;
            indexOrder_.push_back(sessionId);
            return folder;
        }
    }
    missing_.insert(sessionId);
    return std::nullopt;
}

Agent& Reader::addAgent(std::string id, const std::string& sessionId, const std::optional<std::string>& folder) {
    auto agent = std::make_unique<Agent>();
    agent->id = id;
    agent->sessionId = sessionId;
    if (folder) {
        auto& session = folderAt(*folder);
        agent->folder = &session;
        agent->metadata = session.metadata();
        trackedTurns_.try_emplace(*folder, session.turnIdentity());
    }
    auto& ref = *agent;
    agents_.emplace(id, std::move(agent));
    agentOrder_.push_back(std::move(id));
    return ref;
}

Agent& Reader::agentOf(const std::string& ledger, const std::string& sessionId, bool lookUp) {
    const auto folder = folderOf(sessionId, lookUp);
    auto id = folder ? *folder : ledger + "#" + sessionId;
    if (const auto it = agents_.find(id); it != agents_.end()) return *it->second;
    return addAgent(std::move(id), sessionId, folder);
}

void Reader::track(const std::string& folder, const std::string& sessionId) {
    auto& session = folderAt(folder);
    trackedTurns_.try_emplace(folder, session.turnIdentity());
    if (const auto it = agents_.find(folder); it != agents_.end()) {
        it->second->folder = &session;
        it->second->metadata = session.metadata();
        return;
    }
    addAgent(folder, sessionId, folder);
}

// MARK: - Ledger files

std::vector<std::string> Reader::readFile(const std::string& ledger, const std::string& date, const std::string& path, bool lookUp) {
    files_[path] = fileId(path);
    unread_.erase(path);
    if (std::find(malformedLedgers_.begin(), malformedLedgers_.end(), ledger) == malformedLedgers_.end()) malformedLedgers_.push_back(ledger);
    fileMalformed_.erase(path);
    std::erase(unreadable_, path);
    const auto document = readLedger(path);
    if (!document) {
        unreadable_.push_back(path);
        return {};
    }
    fileMalformed_[path] = {ledger, document->malformed};
    std::vector<std::string> fresh;
    for (const auto& record : document->records) {
        if (entries_.contains(record.key) || settled_.contains(record.key)) continue;
        entries_.emplace(record.key, Entry{ledger, date, record, nextOrder_++, std::nullopt, {}});
        keysBySession_[record.sessionId].insert(record.key);
        agentOf(ledger, record.sessionId, lookUp);
        fresh.push_back(record.key);
    }
    return fresh;
}

std::vector<std::string> Reader::ordered(const std::set<std::string>& keys) const {
    std::vector<std::pair<std::size_t, std::string>> found;
    for (const auto& key : keys) {
        if (const auto it = entries_.find(key); it != entries_.end()) found.emplace_back(it->second.order, key);
    }
    std::sort(found.begin(), found.end());
    std::vector<std::string> out;
    for (auto& [order, key] : found) out.push_back(std::move(key));
    return out;
}

// MARK: - Timing

void Reader::setState(const std::string& key, Entry& entry, State state) {
    entry.state = state;
    if (state == State::Waiting) {
        waiting_.insert(key);
    } else {
        waiting_.erase(key);
    }
}

void Reader::settle(const std::string& key) {
    const auto it = entries_.find(key);
    if (it == entries_.end()) return;
    auto& entry = it->second;
    if (const auto holder = agents_.find(entry.agentId); !entry.agentId.empty() && holder != agents_.end()) {
        auto& agent = *holder->second;
        if (const auto end = agent.pendingEnds.find(key); end != agent.pendingEnds.end()) {
            agent.settledEndMs = std::max(agent.settledEndMs.value_or(end->second), end->second);
            agent.pendingEnds.erase(end);
        }
    }
    if (const auto keys = keysBySession_.find(entry.record.sessionId); keys != keysBySession_.end()) {
        keys->second.erase(key);
        if (keys->second.empty()) keysBySession_.erase(keys);
    }
    waiting_.erase(key);
    settled_.insert(key);
    entries_.erase(it);
}

// METRICS 4.21 Updates: a record is emitted when it is new or gets exact timing; exact timing is final, and so is a
// response that can no longer get it (Settled).
void Reader::evaluate(const std::string& key, std::optional<std::int64_t> nowMs, std::optional<std::int64_t> sinceMs, bool seeded) {
    const auto it = entries_.find(key);
    if (it == entries_.end()) return;
    auto& entry = it->second;
    const auto before = entry.state;
    const auto& record = entry.record;
    if (record.empty) {
        settle(key);
        return;
    }
    auto& agent = agentOf(entry.ledger, record.sessionId, false);
    const SessionView view{agent.folder, agent.metadata.get()};
    const auto timing = timingOf(record, agent.folder ? &view : nullptr, nowMs);
    if (timing.kind == TimingKind::Waiting) {
        setState(key, entry, before.value_or(State::Waiting));
        return;
    }
    const bool unemitted = !before || *before == State::Waiting;
    if (!unemitted && timing.kind != TimingKind::Exact) return;
    if (unemitted && sinceMs && timing.endMs < *sinceMs) {
        settle(key);
        return;
    }
    // An earlier response of the key is replaced; one another agent holds stays with it, final.
    if (const auto holder = agents_.find(entry.agentId); !entry.agentId.empty() && holder != agents_.end()) {
        auto& previous = *holder->second;
        if (const auto end = previous.pendingEnds.find(key); end != previous.pendingEnds.end()) {
            if (&previous != &agent) previous.settledEndMs = std::max(previous.settledEndMs.value_or(end->second), end->second);
            previous.pendingEnds.erase(end);
        }
    }
    if (record.model) agent.model = record.model;
    emitted_.push_back({responseOf(record, agent.id, timing), seeded, !unemitted});
    const auto* last = agent.metadata ? &agent.metadata->lastTurn : nullptr;
    const bool canImprove = record.hasContext && last && last->inProgress &&
                            (record.turnId ? last->turnId.is(record.turnId) : last->turnId.kind == Loose::Kind::None);
    if (timing.kind == TimingKind::Exact || !canImprove) {
        agent.settledEndMs = std::max(agent.settledEndMs.value_or(timing.endMs), timing.endMs);
        settle(key);
        return;
    }
    entry.agentId = agent.id;
    agent.pendingEnds[key] = timing.endMs;
    setState(key, entry, timing.kind == TimingKind::Usage ? State::Usage : State::Untimed);
}

// Parents (METRICS 6.7; self references and cycles resolve to none) and every agent's phase and last line.
void Reader::finish() {
    std::map<std::string, const Agent*> bySession;
    for (const auto& id : agentOrder_) {
        const auto& agent = *agents_.at(id);
        if (agent.folder) bySession[agent.sessionId] = &agent;
    }
    std::map<std::string, std::optional<std::string>> parents;
    for (auto& [id, agent] : agents_) {
        const auto parent = agent->isSubagent() ? agent->metadata->parentSessionId : std::nullopt;
        const auto found = parent ? bySession.find(*parent) : bySession.end();
        agent->parentId = found != bySession.end() ? std::optional<std::string>(found->second->id) : std::nullopt;
        parents[id] = agent->parentId;
    }
    for (auto& [id, agent] : agents_) {
        std::set<std::string> seen;
        std::optional<std::string> current = id;
        while (current && seen.insert(*current).second) {
            const auto it = parents.find(*current);
            current = it == parents.end() ? std::nullopt : it->second;
        }
        if (current) agent->parentId.reset();
        if (agent->folder) std::tie(agent->phase, agent->phaseSinceMs) = phaseOf(agent->metadata.get(), *agent->folder);
        std::optional<std::int64_t> last = agent->phaseSinceMs;
        const auto note = [&](std::optional<std::int64_t> ms) {
            if (ms && (!last || *ms > *last)) last = ms;
        };
        if (agent->folder && agent->metadata) note(agent->metadata->lastActiveAt);
        note(agent->latestEndMs());
        agent->lastLineMs = last;
    }
}

}  // namespace agentspeed::openbitfun
