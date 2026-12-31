#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

#include "agentspeed/quota/codex_line.hpp"

// QUOTAS 10.1 Codex history: a token count line does not name its account, but its windows tell which lines are one
// account's (Chains), and a rollout's creator or a sign-in names it (Keys). The estimate and the relay share the rules.
namespace agentspeed::quota {

// A token count line as the rules see it. What it points to outlives the call.
struct ChainLine {
    std::int64_t ts = 0;
    // Those with a reset time, at least one.
    const std::vector<Window>* windows = nullptr;
    // The key of its rollout's creator, and whether the line is the rollout's first, the only one certain to be the
    // creator's; null when it is unknown.
    const std::string* creator = nullptr;
    bool first = false;
    // The key of the sign-in that covers the line: its home's, or the default one in force; null when none does.
    const std::string* signIn = nullptr;
};

struct LineAccount {
    // The creator's or the sign-in's key; nullopt when nothing names the account.
    std::optional<std::string> key;
    // What tells the account apart then: the id of its own key, vendor `codex-chain`.
    std::string chain;
    bool operator==(const LineAccount&) const = default;
};

// The account of every line, by index. `several`: Codex has several homes (codex::Homes). With one home every window of a
// line links and creators do not count, as before Orca's homes were read.
std::vector<LineAccount> lineAccounts(const std::vector<ChainLine>& lines, bool several);

}  // namespace agentspeed::quota
