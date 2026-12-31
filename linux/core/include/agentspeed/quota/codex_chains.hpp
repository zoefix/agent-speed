#pragma once

#include <cstdint>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <vector>

#include "agentspeed/codex_homes.hpp"
#include "agentspeed/quota/codex_line.hpp"

// QUOTAS 10.1 Codex history: a token count line does not name its account, but its windows tell which lines are one
// account's (Chains), and a rollout's creator or a sign-in names it (Keys). The estimate and the relay share the rules.
namespace agentspeed::quota {

// Whose sign-in covers a rollout (Keys, 2). `homes` and `homeKeys` outlive it.
class CodexSignIns {
public:
    enum class By : std::uint8_t {
        // One of Orca's account homes, whose key is known.
        Home,
        // `$CODEX_HOME/auth.json`, else `~/.codex/auth.json`.
        Default,
        // Elsewhere in Orca's folders, with several names or while an account's home shares its history: any of their
        // accounts may have written it.
        Nobody,
    };
    struct Cover {
        By by = By::Default;
        // The home's key.
        const std::string* key = nullptr;
    };

    // `homeKeys`: the account key the `auth.json` of each of Orca's account homes named last, also of homes that are gone.
    CodexSignIns(const CodexHomes& homes, const std::map<std::string, std::string>& homeKeys);
    Cover covering(const std::string& rollout) const;

private:
    const CodexHomes& homes_;
    const std::map<std::string, std::string>& homeKeys_;
    // Every name of the linked rollouts.
    std::set<std::string_view> linked_;
};

// A token count line as the rules see it. What it points to outlives the call.
struct ChainLine {
    std::int64_t ts = 0;
    // Those with a reset time, at least one.
    const std::vector<Window>* windows = nullptr;
    // The key of its rollout's creator, and whether the line is the rollout's first, the only one certain to be the
    // creator's; null when it is unknown.
    const std::string* creator = nullptr;
    bool first = false;
    // The key of the sign-in that covers it; null when none does.
    const std::string* signIn = nullptr;
};

struct LineAccount {
    // The creator's or the sign-in's key; nullopt when nothing names the account.
    std::optional<std::string> key;
    // What tells the account apart then: the id of its own key, vendor `codex-chain`.
    std::string chain;
    bool operator==(const LineAccount&) const = default;
};

// The account of every line, by index. `several`: Codex has several homes. With one home every window of a line links and
// creators do not count, as before Orca's homes were read.
std::vector<LineAccount> lineAccounts(const std::vector<ChainLine>& lines, bool several);

}  // namespace agentspeed::quota
