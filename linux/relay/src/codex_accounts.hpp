#pragma once

#include <cstddef>
#include <cstdint>
#include <map>
#include <mutex>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/codex_homes.hpp"
#include "agentspeed/quota/codex_line.hpp"
#include "quota_accounts.hpp"

// REMOTE 11.1 while Codex has several homes on the host: whose the shown line is, by the rules of QUOTAS 10.1 Codex history
// (Chains; Keys, 1 and 2) over the lines this relay has read.
namespace agentspeed::relay {

// The account keys the sign-ins give, all with the app's salt.
struct CodexKeys {
    // The default sign-in's, and its account told apart without the salt (AccountFacts).
    std::optional<std::string> account, identity;
    // By home of Orca's, the key its `auth.json` named last.
    std::map<std::string, std::string> homes;
    // The app keys accounts with the salt every install shares, so the rollouts' creators, which the parser keys with it,
    // can be told too.
    bool creators = false;
    bool operator==(const CodexKeys&) const = default;
};

// Thread-safe, like the collector it is fed beside.
class CodexAccounts {
public:
    void setHomes(const quota::CodexHomes& homes);
    // The default sign-in counts for the lines that follow.
    void setKeys(CodexKeys keys);
    // Off, as the collector: lines are dropped and those held go.
    void setEnabled(bool enabled);
    void observe(const quota::RateLimitLine& line);

    bool severalHomes() const;
    // The account key and the plan of the shown snapshot's line; `account` is nullopt when neither a creator nor a sign-in
    // names it.
    AccountFacts factsOf(const quota::Snapshot& shown) const;

private:
    // The newest of a rollout's lines with the same windows under the same sign-in: more is not needed to tell accounts. A
    // rollout's first line stays apart, because only that one is certain to be its creator's.
    struct Line {
        std::string file;
        std::int64_t ts = 0;
        std::vector<quota::Window> windows;
        std::optional<std::string> creator;
        bool first = false;
        // The default sign-in's account when the line was read.
        std::optional<std::string> identity;
        // The newest plan its lines name, with its time.
        std::optional<std::pair<std::int64_t, std::string>> plan;
    };
    static constexpr std::size_t kMaxLines = 4096;

    void makeRoom(std::int64_t newestMs);
    std::optional<std::string> planOf(const std::vector<const Line*>& account, std::int64_t atMs) const;

    mutable std::mutex mutex_;
    bool enabled_ = false;
    quota::CodexHomes homes_;
    CodexKeys keys_;
    // The key of every default sign-in seen, by its identity.
    std::map<std::string, std::string> defaults_;
    std::map<std::string, Line> lines_;
};

}  // namespace agentspeed::relay
