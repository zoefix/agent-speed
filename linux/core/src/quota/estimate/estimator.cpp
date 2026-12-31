#include "agentspeed/quota/estimate/estimator.hpp"

#include <algorithm>
#include <iterator>
#include <string_view>

#include "agentspeed/json.hpp"
#include "agentspeed/quota/codex_line.hpp"
#include "agentspeed/quota/estimate/store_file.hpp"

namespace agentspeed::quota::estimate {

namespace {

std::string storeFile(const std::string& folder) { return folder + "/" + std::string(kStoreFileName); }

}  // namespace

Response responseOf(const history::EstimateResponse& e, const std::string& machine) {
    Response r;
    r.source = std::string(sourceId(e.source));
    r.machine = machine;
    r.file = e.agentId;
    r.startMs = e.startMs;
    r.endMs = e.endMs;
    r.model = e.model;
    r.cost = e.costMicroUsd;
    r.tokens = e.tokens;
    r.counts = e.counts;
    r.publicModel = e.publicModel;
    r.requests = e.requests;
    r.provider = e.provider;
    r.cloudRoute = e.cloudRoute;
    return r;
}

Response liveResponseOf(const ParsedResponse& response, const std::string& machine, std::optional<std::int64_t> cost,
                        const pricing::PriceTable& table) {
    return responseOf(history::estimateResponseOf(response, response.source, cost, table, table), machine);
}

std::optional<CodexLine> codexLineOf(const std::string& agentId, std::int64_t ts, const json::Value& rateLimits) {
    CodexLine line;
    line.file = agentId;
    line.ts = ts;
    line.windows = codexWindows(rateLimits, ts);
    std::erase_if(line.windows, [](const Window& w) { return !w.resetsAtMs; });
    if (line.windows.empty()) return std::nullopt;
    line.plan = cleanPlan(rateLimits["plan_type"]);
    return line;
}

std::optional<CodexLine> codexLineOf(const std::string& agentId, std::int64_t ts, std::string_view rateLimits) {
    json::Document doc;
    if (!doc.parse(rateLimits) || !doc.root().isObject()) return std::nullopt;
    return codexLineOf(agentId, ts, doc.root());
}

Estimator::Estimator(std::string folder) : folder_(std::move(folder)) {
    install_ = loadOrCreateInstallId(folder_);
    if (!install_) return;
    if (auto stored = readStore(storeFile(folder_)); stored && stored->version == kStoreVersion) stored_ = std::move(*stored);
    // The timeline's newest keys: a launch that reads the same sign-in adds no entry.
    std::optional<std::int64_t> codexAt, claudeAt;
    for (const auto& k : stored_.keys) {
        if (k.source == "codex" && (!codexAt || k.entry.at >= *codexAt)) {
            codexAt = k.entry.at;
            lastCodexKey_ = k.entry.key;
        } else if (k.source == "claudeCode" && (!claudeAt || k.entry.at >= *claudeAt)) {
            claudeAt = k.entry.at;
            lastClaude_ = SignedInAccount{k.entry.key, k.orgKey.value_or(""), k.entry.plan, k.entry.tier};
        }
    }
}

std::string Estimator::saltText() const { return install_ ? saltHex(accountSalt()) : std::string(); }

std::string Estimator::shownKey(const std::string& machine, const std::string& source) {
    return machine == kLocal ? source : source + "@" + machine;
}

void Estimator::setHistory(const history::EstimateFile& spend, std::int64_t cutMs) {
    std::vector<Response> responses;
    responses.reserve(spend.responses.size());
    for (const auto& r : spend.responses) {
        if (r.endMs < cutMs) responses.push_back(responseOf(r));
    }
    std::vector<CodexLine> lines;
    for (const auto& l : spend.lines) {
        if (l.ts >= cutMs) continue;
        if (auto line = codexLineOf(l.agentId, l.ts, std::string_view(l.rateLimits))) lines.push_back(std::move(*line));
    }
    const std::lock_guard lock(mutex_);
    history_ = std::move(responses);
    historyLines_ = std::move(lines);
    historyCreators_ = spend.creators;
    cutMs_ = cutMs;
}

void Estimator::putLive(std::vector<std::pair<std::string, Response>> responses) {
    const std::lock_guard lock(mutex_);
    for (auto& [key, r] : responses) live_[key] = std::move(r);
}

void Estimator::addCodexLine(CodexLine line) {
    const std::lock_guard lock(mutex_);
    if (codexEnabled_) liveLines_.push_back(std::move(line));
}

void Estimator::observe(const RateLimitLine& read) {
    CodexLine line;
    line.file = read.file;
    line.ts = read.ts;
    std::copy_if(read.windows.begin(), read.windows.end(), std::back_inserter(line.windows), [](const Window& w) { return w.resetsAtMs.has_value(); });
    line.plan = read.plan;
    const std::lock_guard lock(mutex_);
    if (!codexEnabled_) return;
    if (read.creator) liveCreators_.insert_or_assign(read.file, std::make_pair(*read.creator, read.ts));
    if (!line.windows.empty()) liveLines_.push_back(std::move(line));
}

void Estimator::setCodexEnabled(bool enabled) {
    const std::lock_guard lock(mutex_);
    codexEnabled_ = enabled;
}

void Estimator::setCodexHomes(const CodexHomes& homes) {
    auto next = std::make_shared<const CodexHomes>(homes);
    const std::lock_guard lock(mutex_);
    homes_ = std::move(next);
}

void Estimator::addCodexHomeKeys(const std::map<std::string, std::string>& keys) {
    const std::lock_guard lock(mutex_);
    for (const auto& [home, key] : keys) homeKeys_[home] = key;
}

void Estimator::setCodexAccount(std::int64_t at, const std::optional<SignedInAccount>& account) {
    if (!account || account->key.empty()) return;
    const std::lock_guard lock(mutex_);
    if (lastCodexKey_ == account->key) return;
    lastCodexKey_ = account->key;
    codexKeys_.emplace_back(at, account->key);
}

void Estimator::setClaudeAccount(std::int64_t at, const std::optional<SignedInAccount>& account) {
    if (!account || account->key.empty()) return;
    const std::lock_guard lock(mutex_);
    if (lastClaude_ == account) return;
    lastClaude_ = account;
    profiles_.push_back({at, account->key, account->orgKey, account->plan, account->tier});
}

void Estimator::addSnapshot(SnapshotEvent snapshot) {
    const std::lock_guard lock(mutex_);
    if (snapshot.source == "codex" && snapshot.machine != kLocal) {
        hostCodex_.insert_or_assign(snapshot.machine, Snapshot{SourceKind::Codex, snapshot.observedMs, snapshot.windows});
    }
    if (!feedsByWindow(snapshot.source)) {
        append(std::move(snapshot));
        return;
    }
    for (auto& event : windowFeed_.take(snapshot)) append(std::move(event));
}

void Estimator::append(SnapshotEvent snapshot) {
    const auto id = std::make_pair(snapshot.machine, snapshot.source);
    const auto same = [&](const SnapshotEvent& a) {
        return a.windows == snapshot.windows && a.orgKey == snapshot.orgKey && a.account == snapshot.account && a.plan == snapshot.plan &&
               a.tier == snapshot.tier;
    };
    // Of several Codex accounts at work on a host the relay sends one line at a time, now and then an earlier one again.
    const auto isAgain = [&](const SnapshotEvent& a) {
        return a.machine == snapshot.machine && a.source == snapshot.source && a.observedMs == snapshot.observedMs && same(a);
    };
    if (snapshot.source == "codex" && std::any_of(snapshots_.begin(), snapshots_.end(), isAgain)) return;
    if (const auto it = lastSnapshot_.find(id); it != lastSnapshot_.end() && it->second.index < snapshots_.size()) {
        auto& last = snapshots_[it->second.index];
        if (last.observedMs == snapshot.observedMs && same(last)) return;
        if (same(last) && it->second.repeated) {
            last.observedMs = std::max(last.observedMs, snapshot.observedMs);
            return;
        }
        const bool repeated = same(last);
        snapshots_.push_back(std::move(snapshot));
        it->second = {snapshots_.size() - 1, repeated};
        return;
    }
    snapshots_.push_back(std::move(snapshot));
    lastSnapshot_[id] = {snapshots_.size() - 1, false};
}

void Estimator::setPriceVersion(int version) {
    const std::lock_guard lock(mutex_);
    priceVersion_ = version;
}

void Estimator::prune(std::int64_t nowMs) {
    const auto keep = nowMs - kKeepMs;
    std::erase_if(live_, [&](const auto& item) { return item.second.endMs < keep; });
    std::erase_if(liveLines_, [&](const CodexLine& l) { return l.ts < keep; });
    std::erase_if(history_, [&](const Response& r) { return r.endMs < keep; });
    std::erase_if(historyLines_, [&](const CodexLine& l) { return l.ts < keep; });
    std::erase_if(liveCreators_, [&](const auto& item) { return item.second.second < keep; });
    if (std::any_of(snapshots_.begin(), snapshots_.end(), [&](const SnapshotEvent& s) { return s.observedMs < keep; })) {
        std::erase_if(snapshots_, [&](const SnapshotEvent& s) { return s.observedMs < keep; });
        lastSnapshot_.clear();
        for (std::size_t i = 0; i < snapshots_.size(); ++i) lastSnapshot_[{snapshots_[i].machine, snapshots_[i].source}] = {i, false};
    }
}

// The spend and the Codex lines of the history before the cut, those of the live engine after it. The history can hold a
// linked rollout (METRICS 4.2 Same file) under another of its names than the live reader: all go under the name in use, so
// that a line finds its response and counts once.
void Estimator::addSpendTo(Engine& engine) const {
    const auto& names = homes_->names;
    const auto nameOf = [&](const std::string& file) -> const std::string& {
        const auto used = names.find(file);
        return used == names.end() ? file : used->second;
    };
    const auto add = [&](auto item) {
        item.file = nameOf(item.file);
        engine.add(std::move(item));
    };
    for (const auto& r : history_) add(r);
    for (const auto& [_, r] : live_) {
        if (r.machine != kLocal || r.endMs >= cutMs_) add(r);
    }
    std::set<std::string_view> linked;
    for (const auto& [name, used] : names) linked.insert(used);
    std::set<std::pair<std::string_view, std::int64_t>> taken;
    const auto isTaken = [&](const CodexLine& line) {
        const std::string_view used = nameOf(line.file);
        return linked.contains(used) && !taken.emplace(used, line.ts).second;
    };
    for (const auto& l : historyLines_) {
        if (!isTaken(l)) add(l);
    }
    for (const auto& l : liveLines_) {
        if (l.ts >= cutMs_ && !isTaken(l)) add(l);
    }
    if (!homes_->several) return;
    engine.setCodexHomes(homes_, homeKeys_);
    for (const auto& [file, creator] : historyCreators_) engine.addCodexCreator(nameOf(file), creator);
    for (const auto& [file, live] : liveCreators_) engine.addCodexCreator(nameOf(file), live.first);
}

Estimator::Shown Estimator::build(std::int64_t nowMs, const std::set<std::pair<std::string, std::string>>& shown,
                                  const std::optional<Snapshot>& codex) {
    if (!install_) return {};
    std::shared_ptr<Engine> engine;
    std::map<std::string, Snapshot> codexShown;
    {
        const std::lock_guard lock(mutex_);
        prune(nowMs);
        engine = std::make_shared<Engine>(accountSalt(), priceVersion_, *install_);
        addSpendTo(*engine);
        for (const auto& [at, key] : codexKeys_) engine->addCodexKey(at, key);
        for (const auto& p : profiles_) engine->add(p);
        for (const auto& s : snapshots_) engine->add(s);
        engine->load(stored_);
        codexShown = hostCodex_;
    }
    if (codex) codexShown.insert_or_assign(std::string(kLocal), *codex);
    engine->build(nowMs);
    Shown out;
    std::set<std::string> accounts;
    for (const auto& [machine, source] : shown) {
        const auto line = codexShown.find(machine);
        const auto account = engine->accountOf(machine, source, line == codexShown.end() ? nullptr : &line->second);
        if (!account) continue;
        accounts.insert(*account);
        auto& list = out[shownKey(machine, source)];
        for (const auto& in : engine->current()) {
            if (in.account == *account) list.push_back(reportEntry(in, nowMs, engine->ledger(), engine->priceVersion()));
        }
        if (list.empty()) out.erase(shownKey(machine, source));
    }
    const std::lock_guard lock(mutex_);
    built_ = std::move(engine);
    shownAccounts_ = std::move(accounts);
    return out;
}

std::vector<Entry> Estimator::entries(std::int64_t nowMs, std::string_view origin) const {
    std::shared_ptr<const Engine> engine;
    std::set<std::string> accounts;
    {
        const std::lock_guard lock(mutex_);
        engine = built_;
        accounts = shownAccounts_;
    }
    if (!engine || origin.empty()) return {};
    return engine->entries(nowMs, origin, &accounts);
}

void Estimator::save(std::int64_t nowMs, bool force) {
    std::shared_ptr<const Engine> engine;
    {
        const std::lock_guard lock(mutex_);
        if (!install_ || !built_) return;
        if (!force && savedMs_ && nowMs - *savedMs_ < kMinute) return;
        savedMs_ = nowMs;
        engine = built_;
    }
    auto store = engine->store();
    if (!writeStore(storeFile(folder_), store)) return;
    const std::lock_guard lock(mutex_);
    stored_ = std::move(store);
}

}  // namespace agentspeed::quota::estimate
