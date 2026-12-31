#pragma once

#include <cstddef>
#include <functional>
#include <map>
#include <optional>
#include <string>
#include <vector>

// METRICS 4.2 Orca's Codex homes: Orca runs Codex with a home of its own for every account signed in there; older versions
// had one home for all. The homes are only read, and no symbolic link below Orca's folders is followed.
namespace agentspeed::codex {

using Environment = std::function<std::optional<std::string>(const std::string&)>;

// Of each `codex-accounts` folder this many accounts count, in ordinal order of their names.
inline constexpr std::size_t kMaxAccounts = 256;

// What Orca keeps at one moment.
struct OrcaHomes {
    // The `codex-accounts` folders that hold an account's home.
    std::vector<std::string> accountFolders;
    // Every account's home, also one whose `sessions` is a link: its `auth.json` counts (QUOTAS 6).
    std::vector<std::string> accounts;
    // The home older versions shared between accounts; empty without one.
    std::string runtime;
    // The Codex roots these homes add, in list order.
    std::vector<std::string> roots;
    // The `sessions` of an account's home is a link: its rollouts lie under `~/.codex` with everybody's.
    bool sharedHistory = false;
    bool operator==(const OrcaHomes&) const = default;
};

// The folders Orca keeps its homes in, whether or not they exist.
struct OrcaFolders {
    // The `codex-accounts` folders of the desktop app and of the headless runtime, and the shared home of older versions.
    std::string desktop, headless, runtime;
    // `~/.codex/sessions`, through which Orca shares history, and Codex's default root.
    std::string store, defaultRoot;

    static OrcaFolders of(const Environment& environment, const std::string& home);
    // Lists the account folders and nothing below their homes; without Orca it is three failed look-ups.
    OrcaHomes homesNow() const;
};

// What the quota needs to know of Codex's homes (QUOTAS 3 Several accounts, 10.1 Codex history).
struct Homes {
    // Several accounts may be at work: Orca keeps an account's home, or more than one Codex root exists.
    bool several = false;
    bool sharedHistory = false;
    // Orca's homes, the accounts' and the shared one: the default sign-in names no account of a rollout in them.
    std::vector<std::string> orca;
    // Rollouts outside those homes that have another name in one, and that home.
    std::map<std::string, std::string> linked;

    // Orca's home a rollout lies in, under any of its names; null for every other rollout.
    const std::string* homeOf(const std::string& rollout) const;
    bool operator==(const Homes&) const = default;
};

}  // namespace agentspeed::codex
