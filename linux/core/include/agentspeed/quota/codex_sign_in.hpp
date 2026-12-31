#pragma once

#include <cstdint>
#include <map>
#include <optional>
#include <string>
#include <utility>

#include "agentspeed/codex_homes.hpp"
#include "agentspeed/quota/estimate/accounts.hpp"
#include "agentspeed/quota/files.hpp"

// QUOTAS 6 and 10.1: the sign-ins of the homes Orca keeps for its Codex accounts (METRICS 4.2).
namespace agentspeed::quota {

// The `auth.json` of every account's home, looked for every 10 s and each read with SignInMarker's cadence, never through a
// symbolic link. Nothing of a file outlives its check but whether somebody is signed in there and the key of the account id;
// neither is ever logged. Not thread-safe.
class CodexHomeSignIns {
public:
    static constexpr std::int64_t kFindIntervalMs = 10'000;

    explicit CodexHomeSignIns(paths::OrcaCodexFolders folders) : folders_(std::move(folders)) {}

    // `enabled` false (Codex's quota off): nothing is read, nobody is signed in and no key is known. `salt` null: the ids
    // stay unused.
    void refresh(std::int64_t nowMs, bool enabled, const estimate::Salt* salt);
    bool signedIn() const;
    // By home, the key its `auth.json` named last. A home belongs to one account for its whole life, so the key stays when
    // the file or the home is gone.
    const std::map<std::string, std::string>& keys() const { return keys_; }

private:
    struct Home {
        std::optional<files::Stamp> stamp;
        std::optional<std::int64_t> readMs;
        bool signedIn = false;
    };
    void find(std::int64_t nowMs);
    void check(const std::string& path, Home& home, std::int64_t nowMs);

    paths::OrcaCodexFolders folders_;
    std::optional<std::int64_t> foundMs_;
    std::optional<estimate::Salt> salt_;
    std::map<std::string, Home> homes_;
    std::map<std::string, std::string> keys_;
};

}  // namespace agentspeed::quota
