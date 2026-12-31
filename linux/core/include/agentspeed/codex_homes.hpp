#pragma once

#include <cstddef>
#include <functional>
#include <map>
#include <optional>
#include <string>
#include <vector>

// METRICS 4.2 Orca's Codex homes: Orca runs Codex with a home of its own for every account signed in there; older versions
// had one home for all. The homes are only read, and no symbolic link below Orca's folders is followed.
namespace agentspeed::paths {

// Of each `codex-accounts` folder this many accounts count, in ordinal order of their names.
inline constexpr std::size_t kMaxOrcaAccounts = 256;

// What Orca keeps at one moment.
struct OrcaCodexHomes {
    // The `codex-accounts` folders that hold an account's home.
    std::vector<std::string> accountFolders;
    // Every account's home, also one whose `sessions` is a link: its `auth.json` counts (QUOTAS 6).
    std::vector<std::string> accounts;
    // The Codex roots Orca adds, in list order.
    std::vector<std::string> roots;
    // The `sessions` of an account's home is a link: its rollouts lie under `~/.codex` with everybody's.
    bool sharedHistory = false;
    bool operator==(const OrcaCodexHomes&) const = default;
};

// Where Orca keeps them, found or not.
struct OrcaCodexFolders {
    // The `codex-accounts` folders of the desktop app and of the headless runtime, and the folder of the shared home.
    std::string desktop, headless, shared;
    // `~/.codex/sessions`, through which Orca shares history, and Codex's default root.
    std::string store, defaultRoot;

    static OrcaCodexFolders of(const std::function<std::optional<std::string>(const std::string&)>& environment, const std::string& home);
    // The first three.
    std::vector<std::string> all() const;
    // The path lies in one of them.
    bool holds(const std::string& path) const;
    // Lists the account folders and nothing below their homes; without Orca it is three failed look-ups.
    OrcaCodexHomes homesNow() const;
};

}  // namespace agentspeed::paths

namespace agentspeed::quota {

// What the quota needs to know of Codex's homes (QUOTAS 3 Several accounts, 10.1 Codex history); nothing with one home.
struct CodexHomes {
    // Several accounts may be at work: Orca keeps an account's home, or more than one Codex root exists.
    bool several = false;
    bool sharedHistory = false;
    std::vector<std::string> orcaFolders;
    // The other names of linked rollouts, each with the name in use (METRICS 4.2 Same file).
    std::map<std::string, std::string> names;
    bool operator==(const CodexHomes&) const = default;
};

}  // namespace agentspeed::quota
