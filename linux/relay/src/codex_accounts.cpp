#include "codex_accounts.hpp"

#include <algorithm>
#include <iterator>
#include <utility>

#include "agentspeed/quota/codex_chains.hpp"
#include "agentspeed/quota/estimate/model.hpp"

namespace agentspeed::relay {

namespace {

using quota::Window;

// What tells a rollout's lines apart for the rules.
std::string signatureOf(const std::string& file, const std::vector<Window>& windows, bool first, const std::optional<std::string>& identity) {
    std::string out = file;
    out += first ? "\n1\n" : "\n0\n";
    out += identity.value_or("");
    for (const auto& w : windows) {
        out += '\n' + std::to_string(static_cast<int>(w.kind)) + ':' + std::to_string(w.minutes.value_or(0)) + '@' + std::to_string(*w.resetsAtMs);
    }
    return out;
}

}  // namespace

void CodexAccounts::setHomes(const quota::CodexHomes& homes) {
    const std::lock_guard<std::mutex> lock(mutex_);
    homes_ = homes;
}

void CodexAccounts::setKeys(CodexKeys keys) {
    const std::lock_guard<std::mutex> lock(mutex_);
    // The same account under another key: the salt is another one, and the keys from before with it.
    if (keys.identity && keys.identity == keys_.identity && keys.account != keys_.account) defaults_.clear();
    if (keys.identity && keys.account) defaults_.insert_or_assign(*keys.identity, *keys.account);
    keys_ = std::move(keys);
}

void CodexAccounts::setEnabled(bool enabled) {
    const std::lock_guard<std::mutex> lock(mutex_);
    enabled_ = enabled;
    if (!enabled) lines_.clear();
}

void CodexAccounts::observe(const quota::RateLimitLine& read) {
    Line line;
    std::copy_if(read.windows.begin(), read.windows.end(), std::back_inserter(line.windows), [](const Window& w) { return w.resetsAtMs.has_value(); });
    if (line.windows.empty()) return;
    line.file = read.file;
    line.ts = read.ts;
    line.first = read.creator && read.creator->firstMs == read.ts;
    if (read.creator) line.creator = read.creator->key;
    if (read.plan) line.plan = std::make_pair(read.ts, *read.plan);
    const std::lock_guard<std::mutex> lock(mutex_);
    if (!enabled_) return;
    line.identity = keys_.identity;
    const auto signature = signatureOf(line.file, line.windows, line.first, line.identity);
    const auto known = lines_.find(signature);
    if (known == lines_.end()) {
        makeRoom(line.ts);
        lines_.emplace(signature, std::move(line));
        return;
    }
    auto& held = known->second;
    if (line.plan && (!held.plan || line.plan->first >= held.plan->first)) held.plan = std::move(line.plan);
    if (line.ts <= held.ts) return;
    held.ts = line.ts;
    held.creator = std::move(line.creator);
}

// Lines count for 8 days, as in the estimate, and a host cannot fill the memory with windows.
void CodexAccounts::makeRoom(std::int64_t newestMs) {
    std::erase_if(lines_, [&](const auto& item) { return item.second.ts < newestMs - quota::estimate::kKeepMs; });
    if (lines_.size() < kMaxLines) return;
    lines_.erase(std::min_element(lines_.begin(), lines_.end(), [](const auto& a, const auto& b) { return a.second.ts < b.second.ts; }));
}

bool CodexAccounts::severalHomes() const {
    const std::lock_guard<std::mutex> lock(mutex_);
    return homes_.several;
}

AccountFacts CodexAccounts::factsOf(const quota::Snapshot& shown) const {
    AccountFacts facts;
    if (shown.windows.empty()) return facts;
    const std::lock_guard<std::mutex> lock(mutex_);
    const quota::CodexSignIns signIns(homes_, keys_.homes);
    const auto& longest = shown.windows[quota::longestOf(shown.windows)];
    std::vector<const Line*> held;
    std::vector<quota::ChainLine> chained;
    std::optional<std::size_t> at;
    for (const auto& [_, line] : lines_) {
        quota::ChainLine c;
        c.ts = line.ts;
        c.windows = &line.windows;
        if (keys_.creators && line.creator) c.creator = &*line.creator;
        c.first = line.first;
        const auto cover = signIns.covering(line.file);
        if (cover.by == quota::CodexSignIns::By::Home) {
            c.signIn = cover.key;
        } else if (cover.by == quota::CodexSignIns::By::Default && line.identity) {
            if (const auto key = defaults_.find(*line.identity); key != defaults_.end()) c.signIn = &key->second;
        }
        // The shown line, else the newest one of its longest window.
        if (quota::isSameInstance(line.windows[quota::longestOf(line.windows)], longest)) {
            const auto rank = [&](std::int64_t ts) { return std::make_pair(ts == shown.observedMs, ts); };
            if (!at || rank(line.ts) > rank(chained[*at].ts)) at = chained.size();
        }
        held.push_back(&line);
        chained.push_back(c);
    }
    if (!at) return facts;
    const auto accounts = quota::lineAccounts(chained, true);
    const auto& own = accounts[*at];
    facts.account = own.key;
    std::vector<const Line*> account;
    for (std::size_t i = 0; i < held.size(); ++i) {
        if (own.key ? accounts[i].key == own.key : !accounts[i].key && accounts[i].chain == own.chain) account.push_back(held[i]);
    }
    facts.plan = planOf(account, shown.observedMs);
    return facts;
}

// QUOTAS 10.2: a line without a plan takes its account's nearest earlier one, else the first later one.
std::optional<std::string> CodexAccounts::planOf(const std::vector<const Line*>& account, std::int64_t atMs) const {
    const std::pair<std::int64_t, std::string>* before = nullptr;
    const std::pair<std::int64_t, std::string>* after = nullptr;
    for (const auto* line : account) {
        if (!line->plan) continue;
        const auto& plan = *line->plan;
        if (plan.first <= atMs) {
            if (!before || plan.first > before->first) before = &plan;
        } else if (!after || plan.first < after->first) {
            after = &plan;
        }
    }
    const auto* plan = before ? before : after;
    return plan ? std::optional<std::string>(plan->second) : std::nullopt;
}

}  // namespace agentspeed::relay
