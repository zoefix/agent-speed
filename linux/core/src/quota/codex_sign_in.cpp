#include "agentspeed/quota/codex_sign_in.hpp"

#include <string.h>

#include <algorithm>
#include <string_view>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/json.hpp"
#include "agentspeed/quota/presence.hpp"

namespace agentspeed::quota {

namespace {

void wipe(std::string& text) {
    if (!text.empty()) ::explicit_bzero(text.data(), text.size());
}

// The key of `tokens.account_id`; empty without one.
std::string accountKeyOf(std::string_view bytes, const estimate::Salt& salt) {
    json::Document doc;
    if (!doc.parse(bytes) || !doc.root().isObject()) return {};
    auto id = doc.root()["tokens"]["account_id"].nonEmptyString();
    if (!id) return {};
    auto key = estimate::accountKey(salt, "codex", *id);
    wipe(*id);
    return key;
}

}  // namespace

void CodexHomeSignIns::refresh(std::int64_t nowMs, bool enabled, const estimate::Salt* salt) {
    if (!enabled) {
        foundMs_.reset();
        homes_.clear();
        keys_.clear();
        return;
    }
    const auto next = salt ? std::optional<estimate::Salt>(*salt) : std::nullopt;
    if (next != salt_) {
        // Every file is read again for its key.
        salt_ = next;
        homes_.clear();
        keys_.clear();
        foundMs_.reset();
    }
    if (!foundMs_ || nowMs < *foundMs_ || nowMs - *foundMs_ >= kFindIntervalMs) find(nowMs);
    for (auto& [path, home] : homes_) check(path, home, nowMs);
}

void CodexHomeSignIns::find(std::int64_t nowMs) {
    foundMs_ = nowMs;
    const auto accounts = folders_.homesNow().accounts;
    std::map<std::string, Home> homes;
    for (const auto& path : accounts) {
        const auto known = homes_.find(path);
        homes.emplace(path, known == homes_.end() ? Home{} : known->second);
    }
    homes_ = std::move(homes);
}

void CodexHomeSignIns::check(const std::string& path, Home& home, std::int64_t nowMs) {
    const auto file = fsx::join(path, "auth.json");
    const auto stamp = files::stampOf(file, false);
    if (!stamp) {
        home.stamp.reset();
        home.signedIn = false;
        return;
    }
    if (home.stamp == stamp || (home.readMs && nowMs - *home.readMs < SignInMarker::kRereadAfterMs)) return;
    home.readMs = nowMs;
    home.stamp = stamp;
    auto read = files::readFile(file, SignInMarker::kFileLimit, false);
    const bool ok = read.status == files::ReadStatus::Ok;
    home.signedIn = ok && signedInMarker(SignInKind::Codex, read.bytes);
    auto key = ok && salt_ ? accountKeyOf(read.bytes, *salt_) : std::string();
    if (!key.empty()) keys_[path] = std::move(key);
    // The file holds tokens: nothing of it outlives the check.
    wipe(read.bytes);
}

bool CodexHomeSignIns::signedIn() const {
    return std::any_of(homes_.begin(), homes_.end(), [](const auto& home) { return home.second.signedIn; });
}

}  // namespace agentspeed::quota
