#include "agentspeed/quota/codex_chains.hpp"

#include <algorithm>
#include <functional>
#include <map>
#include <set>
#include <tuple>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/quota/estimate/accounts.hpp"
#include "agentspeed/quota/estimate/model.hpp"

namespace agentspeed::quota {

namespace {

constexpr auto kJoinMs = static_cast<std::uint64_t>(estimate::kInstanceJoinMs);

// A window instance (QUOTAS 10.4): the resets of one window within 2 minutes of the first, which ends its span.
struct Instance {
    std::string tag;
    std::int64_t start = 0, end = 0;
};

// The instances of the lines' windows; by line, those of its windows and the one of its longest window.
struct Named {
    std::vector<Instance> instances;
    std::vector<std::vector<std::size_t>> windows;
    std::vector<std::size_t> own;
};

struct Chain {
    // The creators of the rollouts that began in it, each with the time of its newest first line.
    std::map<std::string, std::int64_t> creators;
    // The sign-in at its newest line that has one.
    const std::string* signIn = nullptr;
    // The smallest instance that its lines alone name, and that other chains' lines name too.
    const std::string* alone = nullptr;
    const std::string* shared = nullptr;
};

// `b - a` for `a` not above `b`, whatever the values.
std::uint64_t apart(std::int64_t a, std::int64_t b) { return static_cast<std::uint64_t>(b) - static_cast<std::uint64_t>(a); }

bool runTogether(const Instance& a, const Instance& b) {
    const auto start = std::max(a.start, b.start), end = std::min(a.end, b.end);
    return start < end && apart(start, end) > kJoinMs;
}

Named namedInstances(const std::vector<ChainLine>& lines) {
    using WindowKey = std::tuple<Kind, std::optional<std::string>, std::int64_t>;
    const auto keyOf = [](const Window& w) { return WindowKey(w.kind, w.name, w.minutes.value_or(defaultMinutes(w.kind).value_or(0))); };
    std::map<WindowKey, std::map<std::int64_t, std::size_t>> resets;
    for (const auto& line : lines) {
        for (const auto& w : *line.windows) resets[keyOf(w)].emplace(*w.resetsAtMs, 0);
    }
    Named named;
    for (auto& [window, instanceOf] : resets) {
        const auto& [kind, name, minutes] = window;
        const auto id = estimate::windowId(kindId(kind), name, minutes);
        const auto before = named.instances.size();
        for (auto& [reset, instance] : instanceOf) {
            if (named.instances.size() == before || apart(named.instances.back().end, reset) > kJoinMs) {
                named.instances.push_back({id + '@' + std::to_string(reset), startOf(reset, minutes), reset});
            }
            instance = named.instances.size() - 1;
        }
    }
    named.windows.reserve(lines.size());
    named.own.reserve(lines.size());
    for (const auto& line : lines) {
        auto& windows = named.windows.emplace_back();
        for (const auto& w : *line.windows) windows.push_back(resets.at(keyOf(w)).at(*w.resetsAtMs));
        named.own.push_back(windows[longestOf(*line.windows)]);
    }
    return named;
}

// Links the longest instances whose lines name the same shorter one, and that one where it is a line's only window: the
// long window was reset while the short one ran. Two that run at the same time are two accounts that began the short window
// together, and it links nothing.
void linkByShorter(const Named& named, const std::function<void(const std::vector<std::size_t>&)>& link) {
    const std::set<std::size_t> longest(named.own.begin(), named.own.end());
    std::map<std::size_t, std::vector<std::size_t>> owners;
    for (std::size_t i = 0; i < named.own.size(); ++i) {
        for (const auto shorter : named.windows[i]) {
            if (shorter == named.own[i]) continue;
            auto& list = owners[shorter];
            if (std::find(list.begin(), list.end(), named.own[i]) == list.end()) list.push_back(named.own[i]);
        }
    }
    for (auto& [shorter, list] : owners) {
        bool together = false;
        for (std::size_t a = 0; a < list.size() && !together; ++a) {
            for (std::size_t b = a + 1; b < list.size() && !together; ++b) {
                together = runTogether(named.instances[list[a]], named.instances[list[b]]);
            }
        }
        if (together) continue;
        if (longest.contains(shorter)) list.push_back(shorter);
        link(list);
    }
}

// The number of the chain every instance is in.
std::vector<std::size_t> chainsOf(const Named& named, bool several) {
    estimate::Chains chains;
    const auto link = [&](const std::vector<std::size_t>& instances) {
        std::vector<std::string> tags;
        for (const auto i : instances) tags.push_back(named.instances[i].tag);
        chains.link(tags);
    };
    if (several) {
        linkByShorter(named, link);
    } else {
        for (const auto& windows : std::set<std::vector<std::size_t>>(named.windows.begin(), named.windows.end())) link(windows);
    }
    std::map<std::string, std::size_t> numbers;
    std::vector<std::size_t> out;
    for (const auto& instance : named.instances) {
        const auto number = numbers.size();
        out.push_back(numbers.try_emplace(chains.find(instance.tag), number).first->second);
    }
    return out;
}

}  // namespace

CodexSignIns::CodexSignIns(const CodexHomes& homes, const std::map<std::string, std::string>& homeKeys) : homes_(homes), homeKeys_(homeKeys) {
    for (const auto& [name, used] : homes.names) {
        linked_.insert(name);
        linked_.insert(used);
    }
}

CodexSignIns::Cover CodexSignIns::covering(const std::string& rollout) const {
    if (!homes_.several) return {By::Default, nullptr};
    if (linked_.contains(rollout)) return {By::Nobody, nullptr};
    for (const auto& [home, key] : homeKeys_) {
        if (fsx::isBelow(rollout, home)) return {By::Home, &key};
    }
    const auto& folders = homes_.orcaFolders;
    const bool isOrcas = std::any_of(folders.begin(), folders.end(), [&](const std::string& folder) { return fsx::isBelow(rollout, folder); });
    return {isOrcas || homes_.sharedHistory ? By::Nobody : By::Default, nullptr};
}

std::vector<LineAccount> lineAccounts(const std::vector<ChainLine>& lines, bool several) {
    const auto named = namedInstances(lines);
    const auto chainOf = chainsOf(named, several);
    std::vector<std::size_t> byTime(lines.size());
    for (std::size_t i = 0; i < byTime.size(); ++i) byTime[i] = i;
    std::stable_sort(byTime.begin(), byTime.end(), [&](std::size_t a, std::size_t b) { return lines[a].ts < lines[b].ts; });
    std::map<std::size_t, Chain> chains;
    std::vector<std::set<std::size_t>> namedBy(named.instances.size());
    for (const auto i : byTime) {
        const auto& line = lines[i];
        const auto number = chainOf[named.own[i]];
        auto& chain = chains[number];
        if (several && line.first && line.creator) chain.creators[*line.creator] = line.ts;
        if (line.signIn && !line.signIn->empty()) chain.signIn = line.signIn;
        for (const auto instance : named.windows[i]) namedBy[instance].insert(number);
    }
    for (std::size_t i = 0; i < namedBy.size(); ++i) {
        const auto& tag = named.instances[i].tag;
        for (const auto number : namedBy[i]) {
            auto& chain = chains[number];
            auto& smallest = namedBy[i].size() == 1 ? chain.alone : chain.shared;
            if (!smallest || tag < *smallest) smallest = &tag;
        }
    }
    std::vector<LineAccount> out;
    out.reserve(lines.size());
    for (std::size_t i = 0; i < lines.size(); ++i) {
        const auto& chain = chains.at(chainOf[named.own[i]]);
        LineAccount account;
        account.chain = *(chain.alone ? chain.alone : chain.shared);
        if (!chain.creators.empty()) {
            // Creators that disagree are accounts whose windows began together: the rollout's own, else the newest.
            const auto own = lines[i].creator ? chain.creators.find(*lines[i].creator) : chain.creators.end();
            const auto newest = std::max_element(chain.creators.begin(), chain.creators.end(),
                                                 [](const auto& a, const auto& b) { return a.second < b.second; });
            account.key = (own != chain.creators.end() ? own : newest)->first;
        } else if (chain.signIn) {
            account.key = *chain.signIn;
        }
        out.push_back(std::move(account));
    }
    return out;
}

}  // namespace agentspeed::quota
