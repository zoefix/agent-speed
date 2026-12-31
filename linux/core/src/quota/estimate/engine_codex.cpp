#include <algorithm>
#include <map>
#include <set>

#include "agentspeed/quota/codex_chains.hpp"
#include "agentspeed/quota/estimate/engine.hpp"

// QUOTAS 10.1 Codex history: token count lines, the response each follows, their accounts and plans, and whose the shown
// line is, on this computer and on hosts.
namespace agentspeed::quota::estimate {

void Engine::codexHistory() {
    parsedLines_.clear();
    responseLine_.assign(responses_.size(), std::nullopt);
    std::map<std::string, std::vector<std::size_t>> byFile;
    for (std::size_t i = 0; i < responses_.size(); ++i) {
        const auto& r = responses_[i];
        if (r.source == "codex" && r.machine == kLocal) byFile[r.file].push_back(i);
    }
    for (auto& [_, list] : byFile) {
        std::stable_sort(list.begin(), list.end(), [&](std::size_t a, std::size_t b) { return responses_[a].endMs < responses_[b].endMs; });
    }
    std::vector<std::size_t> order(lines_.size());
    for (std::size_t i = 0; i < order.size(); ++i) order[i] = i;
    std::stable_sort(order.begin(), order.end(), [&](std::size_t a, std::size_t b) {
        return lines_[a].file != lines_[b].file ? lines_[a].file < lines_[b].file : lines_[a].ts < lines_[b].ts;
    });
    for (const auto i : order) {
        Line ln;
        ln.line = lines_[i];
        for (const auto& w : ln.line.windows) {
            if (w.resetsAtMs) ln.windows.push_back(w);
        }
        if (!ln.windows.empty()) parsedLines_.push_back(std::move(ln));
    }
    std::vector<bool> used(responses_.size(), false);
    for (std::size_t li = 0; li < parsedLines_.size(); ++li) {
        auto& ln = parsedLines_[li];
        const auto ts = ln.line.ts;
        ln.tLo = ts;
        const auto found = byFile.find(ln.line.file);
        if (found == byFile.end()) continue;
        const auto& list = found->second;
        auto it = std::lower_bound(list.begin(), list.end(), ts - kLineMatchMs, [&](std::size_t r, std::int64_t v) { return responses_[r].endMs < v; });
        for (; it != list.end() && responses_[*it].endMs <= ts; ++it) {
            if (used[*it]) continue;
            used[*it] = true;
            responseLine_[*it] = li;
            const auto& start = responses_[*it].startMs;
            ln.tLo = std::min(ts, start && *start ? *start : ts);
            break;
        }
    }
    codexAccounts();
    codexPlans();
}

void Engine::codexAccounts() {
    const CodexSignIns signIns(*homes_, homeKeys_);
    const auto& timeline = tl_["codex"];
    std::vector<ChainLine> chained;
    chained.reserve(parsedLines_.size());
    const std::string* file = nullptr;
    CodexSignIns::Cover cover;
    for (const auto& ln : parsedLines_) {
        // The lines come by file.
        if (!file || *file != ln.line.file) cover = signIns.covering(ln.line.file);
        file = &ln.line.file;
        ChainLine line;
        line.ts = ln.line.ts;
        line.windows = &ln.windows;
        if (const auto creator = creators_.find(ln.line.file); creator != creators_.end()) {
            line.creator = &creator->second.key;
            line.first = creator->second.firstMs == ln.line.ts;
        }
        if (cover.by == CodexSignIns::By::Home) {
            line.signIn = cover.key;
        } else if (cover.by == CodexSignIns::By::Default && !timeline.empty() && ln.line.ts >= timeline.front().at) {
            line.signIn = &inForce(timeline, ln.line.ts)->key;
        }
        chained.push_back(line);
    }
    const auto accounts = lineAccounts(chained, homes_->several);
    std::map<std::string, std::string> ownKeys;
    for (std::size_t i = 0; i < parsedLines_.size(); ++i) {
        if (accounts[i].key) {
            parsedLines_[i].account = *accounts[i].key;
            continue;
        }
        const auto [own, added] = ownKeys.try_emplace(accounts[i].chain);
        if (added) own->second = accountKey(salt_, "codex-chain", accounts[i].chain);
        parsedLines_[i].account = own->second;
    }
}

// QUOTAS 10.2: a null plan takes the account's nearest earlier one, else its first later one.
void Engine::codexPlans() {
    std::vector<std::size_t> byTs(parsedLines_.size());
    for (std::size_t i = 0; i < byTs.size(); ++i) byTs[i] = i;
    std::stable_sort(byTs.begin(), byTs.end(), [&](std::size_t a, std::size_t b) { return parsedLines_[a].line.ts < parsedLines_[b].line.ts; });
    std::map<std::string, std::vector<std::pair<std::int64_t, std::string>>> plans;
    for (const auto i : byTs) {
        auto& ln = parsedLines_[i];
        ln.plan = ln.line.plan;
        if (ln.plan) plans[ln.account].emplace_back(ln.line.ts, *ln.plan);
    }
    for (auto& ln : parsedLines_) {
        if (ln.plan) continue;
        const auto known = plans.find(ln.account);
        if (known == plans.end() || known->second.empty()) continue;
        std::optional<std::string> before;
        for (const auto& [t, p] : known->second) {
            if (t <= ln.line.ts) before = p;
        }
        ln.plan = before ? before : known->second.front().second;
    }
}

// QUOTAS 10.1 Remote hosts: of several accounts at work on a host the relay may know none for a line. It is then of the
// account whose lines have the same longest window.
std::vector<std::optional<std::string>> Engine::hostKeys() const {
    std::map<std::string, std::vector<std::pair<Window, std::string>>> known;
    const auto findIn = [](std::vector<std::pair<Window, std::string>>& windows, const Window& longest) {
        return std::find_if(windows.begin(), windows.end(), [&](const auto& w) { return isSameInstance(w.first, longest); });
    };
    const auto isHostsCodex = [](const SnapshotEvent& s) { return s.machine != kLocal && s.source == "codex" && !s.windows.empty(); };
    for (const auto& s : snapshots_) {
        if (!isHostsCodex(s) || !s.account) continue;
        auto& windows = known[s.machine];
        const auto& longest = s.windows[longestOf(s.windows)];
        if (const auto at = findIn(windows, longest); at != windows.end()) {
            at->second = *s.account;
        } else {
            windows.emplace_back(longest, *s.account);
        }
    }
    std::vector<std::optional<std::string>> keys;
    keys.reserve(snapshots_.size());
    for (const auto& s : snapshots_) {
        auto& key = keys.emplace_back(s.account);
        if (key || !isHostsCodex(s)) continue;
        auto& windows = known[s.machine];
        if (const auto at = findIn(windows, s.windows[longestOf(s.windows)]); at != windows.end()) key = at->second;
    }
    return keys;
}

// The account of the line `shown` is of, by its longest window: the estimate may not have read that line yet.
std::optional<std::string> Engine::shownCodexAccount(const std::string& machine, const Snapshot& shown) const {
    if (shown.windows.empty()) return std::nullopt;
    const auto& longest = shown.windows[longestOf(shown.windows)];
    const std::string* account = nullptr;
    std::int64_t at = 0;
    const auto consider = [&](const std::vector<Window>& windows, std::int64_t ts, const std::string& of) {
        if (windows.empty() || !isSameInstance(windows[longestOf(windows)], longest)) return;
        if (account && at == shown.observedMs && ts != at) return;
        if (account && ts != shown.observedMs && ts < at) return;
        account = &of;
        at = ts;
    };
    if (machine != kLocal) {
        for (const auto& [index, of] : hostCodex_) {
            const auto& s = snapshots_[index];
            if (s.machine == machine) consider(s.windows, s.observedMs, of);
        }
    } else if (homes_->several) {
        for (const auto& ln : parsedLines_) consider(ln.windows, ln.line.ts, ln.account);
    }
    return account ? std::optional<std::string>(*account) : std::nullopt;
}

}  // namespace agentspeed::quota::estimate
