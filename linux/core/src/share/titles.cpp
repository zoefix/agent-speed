#include "agentspeed/share/titles.hpp"

#include <algorithm>
#include <set>

#include "agentspeed/json.hpp"

namespace agentspeed::share {

std::optional<TitlePool> TitlePool::decode(std::string_view text) {
    json::Document doc;
    if (!doc.parse(text)) return std::nullopt;
    const auto root = doc.root();
    if (!root.isObject() || !root["format"].equals(kFormat) || !root["version"].isIntegerLiteral() ||
        root["version"].truncated() != 1 || !root["titles"].isObject()) {
        return std::nullopt;
    }
    std::map<std::string, std::vector<Title>> titles;
    for (const auto& [language, pairs] : root["titles"].members()) {
        auto& list = titles[language];
        if (!pairs.isArray()) continue;
        for (const auto& pair : pairs.elements()) {
            if (!pair.isArray() || pair.size() != 2) continue;
            auto title = pair.at(0).nonEmptyString();
            auto motto = pair.at(1).nonEmptyString();
            if (title && motto) list.push_back({std::move(*title), std::move(*motto)});
        }
    }
    return TitlePool(std::move(titles));
}

const std::vector<Title>& TitlePool::pool(const std::string& language) const {
    static const std::vector<Title> none;
    if (const auto it = titles_.find(language); it != titles_.end() && !it->second.empty()) return it->second;
    const auto en = titles_.find("en");
    return en != titles_.end() ? en->second : none;
}

TitleDeck::TitleDeck(TitlePool pool, Storage storage, std::uint64_t seed)
    : pool_(std::move(pool)), storage_(std::move(storage)), generator_(seed) {}

std::optional<Title> TitleDeck::draw(const std::string& language) {
    const auto& titles = pool_.pool(language);
    if (titles.empty()) return std::nullopt;
    const auto count = static_cast<int>(titles.size());
    const std::string key = std::string(kStorageKey) + "." + language;
    std::vector<int> recent;
    if (storage_.load) {
        for (const int index : storage_.load(key)) {
            if (index >= 0 && index < count) recent.push_back(index);
        }
    }
    const int memory = count / 2;
    const std::set<int> blocked(recent.end() - std::min<std::ptrdiff_t>(memory, static_cast<std::ptrdiff_t>(recent.size())), recent.end());
    std::vector<int> open;
    for (int i = 0; i < count; ++i) {
        if (!blocked.count(i)) open.push_back(i);
    }
    const auto pick = [&](int n) { return std::uniform_int_distribution<int>(0, n - 1)(generator_); };
    const int index = open.empty() ? pick(count) : open[static_cast<std::size_t>(pick(static_cast<int>(open.size())))];
    recent.push_back(index);
    const auto keep = static_cast<std::ptrdiff_t>(std::max(memory, 1));
    if (static_cast<std::ptrdiff_t>(recent.size()) > keep) recent.erase(recent.begin(), recent.end() - keep);
    if (storage_.save) storage_.save(key, recent);
    return titles[static_cast<std::size_t>(index)];
}

}  // namespace agentspeed::share
