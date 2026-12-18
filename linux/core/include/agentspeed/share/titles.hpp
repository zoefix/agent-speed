#pragma once

#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <random>
#include <string>
#include <string_view>
#include <vector>

// SHARE 3: the champion's honorary titles (spec/assets/share-titles.json) and the draw that never repeats a recent one.
namespace agentspeed::share {

struct Title {
    std::string title, motto;
    bool operator==(const Title&) const = default;
};

class TitlePool {
public:
    static constexpr std::string_view kFormat = "agent-speed-share-titles";

    TitlePool() = default;
    explicit TitlePool(std::map<std::string, std::vector<Title>> titles) : titles_(std::move(titles)) {}
    // `{"format": "agent-speed-share-titles", "version": 1, "titles": {language: [[title, motto], ...]}}`; nullopt for
    // anything else. Pairs that are not two non-empty strings are skipped.
    static std::optional<TitlePool> decode(std::string_view json);

    // The language's pool; a language without one uses `en`.
    const std::vector<Title>& pool(const std::string& language) const;
    const std::map<std::string, std::vector<Title>>& titles() const { return titles_; }

private:
    std::map<std::string, std::vector<Title>> titles_;
};

// Draws titles at random without repeating one of the last ⌊pool ÷ 2⌋ draws of a language. The recent draws are kept
// by the caller's storage under `shareRecentTitles.<language>`.
class TitleDeck {
public:
    static constexpr std::string_view kStorageKey = "shareRecentTitles";

    struct Storage {
        std::function<std::vector<int>(const std::string& key)> load;
        std::function<void(const std::string& key, const std::vector<int>& recent)> save;
    };

    TitleDeck(TitlePool pool, Storage storage, std::uint64_t seed = std::random_device{}());

    std::optional<Title> draw(const std::string& language);
    const TitlePool& pool() const { return pool_; }

private:
    TitlePool pool_;
    Storage storage_;
    std::mt19937_64 generator_;
};

}  // namespace agentspeed::share
