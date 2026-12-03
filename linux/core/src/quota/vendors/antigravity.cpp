#include <algorithm>
#include <array>
#include <cctype>

#include "agentspeed/quota/vendors/parsers.hpp"
#include "agentspeed/quota/vendors/values.hpp"

// QUOTAS 9.4: the language server's quota summary, the IDE server's user status and agy's usage report.
namespace agentspeed::quota::vendors {

namespace {

std::string lower(std::string text) {
    for (char& c : text) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return text;
}

bool containsAny(const std::string& text, std::initializer_list<std::string_view> words) {
    return std::any_of(words.begin(), words.end(), [&](std::string_view w) { return text.find(w) != std::string::npos; });
}

// agy's report names members in snake case; the camel-case member wins where both appear.
json::Value member(const json::Value& object, std::string_view camel, std::string_view snake, bool snakeCase) {
    const auto value = object[camel];
    return value.valid() || !snakeCase ? value : object[snake];
}

std::optional<Kind> bucketKind(const json::Value& bucket, bool snake) {
    std::string joined = text(bucket["window"]) + " " + text(member(bucket, "bucketId", "id", snake)) + " " +
                         text(member(bucket, "displayName", "name", snake));
    joined = lower(std::move(joined));
    std::replace(joined.begin(), joined.end(), '_', '-');
    if (containsAny(joined, {"weekly", "week", "7d"})) return Kind::SevenDay;
    if (containsAny(joined, {"5h", "5-hour", "five-hour", "five hour", "session"})) return Kind::FiveHour;
    return std::nullopt;
}

std::optional<double> remainingFraction(const json::Value& bucket, bool snake) {
    const auto direct = member(bucket, "remainingFraction", "remaining_fraction", snake);
    if (auto n = strictNumber(direct)) return n;
    if (direct.isObject() && direct["case"].equals("remainingFraction")) {
        if (auto n = strictNumber(direct["value"])) return n;
    }
    const auto nested = bucket["remaining"];
    if (nested.isObject()) return strictNumber(nested["remainingFraction"]);
    return std::nullopt;
}

// QUOTAS 9.4 Names from ids: the id lowercased, `gemini…` → Gemini, `3p…` → Claude/GPT.
std::optional<std::string> idName(const json::Value& bucket, bool snake) {
    const auto id = member(bucket, "bucketId", "id", snake).string();
    if (!id) return std::nullopt;
    const auto folded = lower(*id);
    if (folded.rfind("gemini", 0) == 0) return "Gemini";
    if (folded.rfind("3p", 0) == 0) return "Claude/GPT";
    return std::nullopt;
}

std::optional<Window> bucketWindow(const json::Value& bucket, bool snake, std::optional<std::string> name) {
    if (!bucket.isObject() || bucket["disabled"].isTrue()) return std::nullopt;
    const auto kind = bucketKind(bucket, snake);
    const auto remaining = remainingFraction(bucket, snake);
    if (!kind || !remaining) return std::nullopt;
    return makeWindow(*kind, (1 - *remaining) * 100, timeMs(member(bucket, "resetTime", "reset_time", snake)), std::move(name));
}

bool blank(const std::optional<std::string>& text) {
    return !text || std::all_of(text->begin(), text->end(), [](unsigned char c) { return std::isspace(c) != 0; });
}

// The summary's rules; `snake`: agy's report, whose own groups and buckets (not those under `response`) are in snake
// case. A group with a blank name names each bucket from its id; the root's buckets follow, named from their ids.
std::vector<Window> summaryWindows(const json::Value& body, bool snake) {
    const bool nested = body["response"].isObject();
    const auto root = nested ? body["response"] : body;
    snake = snake && !nested;
    std::vector<Window> out;
    for (const auto& group : root["groups"].elements()) {
        if (!group.isObject()) continue;
        const auto display = member(group, "displayName", "name", snake);
        const bool fromIds = blank(display.string());
        const auto name = fromIds ? std::optional<std::string>() : antigravityGroupName(display);
        for (const auto& bucket : group["buckets"].elements()) {
            if (auto window = bucketWindow(bucket, snake, fromIds && bucket.isObject() ? idName(bucket, snake) : name)) {
                out.push_back(std::move(*window));
            }
        }
    }
    for (const auto& bucket : root["buckets"].elements()) {
        if (!bucket.isObject()) continue;
        auto name = idName(bucket, snake);
        if (!name) continue;
        auto window = bucketWindow(bucket, snake, name);
        if (!window) continue;
        const bool given = std::any_of(out.begin(), out.end(), [&](const Window& w) { return w.name == name && w.kind == window->kind; });
        if (!given) out.push_back(std::move(*window));
    }
    return out;
}

}  // namespace

std::optional<std::string> antigravityGroupName(const json::Value& displayName) {
    const auto display = displayName.string().value_or("");
    const auto folded = lower(display);
    if (folded.find("gemini") != std::string::npos && folded.find("argon") != std::string::npos) return "Gemini Argon";
    if (folded.find("gemini") != std::string::npos) return "Gemini";
    if (containsAny(folded, {"claude", "gpt", "third"})) return "Claude/GPT";
    if (display.empty()) return std::nullopt;
    return display;
}

std::vector<Window> antigravitySummaryWindows(const json::Value& body) { return summaryWindows(body, false); }

std::optional<std::vector<Window>> antigravityCliWindows(std::string_view output) {
    json::Document doc;
    if (!doc.parse(output) || !doc.root().isObject()) return std::nullopt;
    const auto root = doc.root();
    const auto command = root["command"];
    if (!root["status"].equals("SUCCESS") || !command.isObject() || !command["name"].equals("usage") || !command["data"].isObject()) {
        return std::nullopt;
    }
    auto windows = summaryWindows(command["data"], true);
    if (windows.empty()) return std::nullopt;
    return windows;
}

std::vector<Window> antigravityKeep(const Snapshot* previous, std::vector<Window> windows, std::int64_t observedMs) {
    if (!previous || windows.empty()) return windows;
    auto out = ordered(windows);
    const auto sameName = [](const Window& a) { return [&a](const Window& w) { return w.name == a.name; }; };
    std::size_t after = 0;
    for (const auto& window : ordered(previous->windows)) {
        const bool present =
            std::any_of(windows.begin(), windows.end(), [&](const Window& w) { return w.name == window.name && w.kind == window.kind; });
        if (!present) {
            const auto time = timeOf(window, *previous);
            if (window.resetsAtMs && observedMs >= *window.resetsAtMs) continue;
            if (observedMs - time >= kAntigravityKeepMs) continue;
            auto kept = window;
            kept.observedMs = time;
            const auto last = std::find_if(out.rbegin(), out.rend(), sameName(window));
            const auto at = last == out.rend() ? after : static_cast<std::size_t>(out.rend() - last);
            out.insert(out.begin() + static_cast<std::ptrdiff_t>(at), std::move(kept));
        }
        const auto last = std::find_if(out.rbegin(), out.rend(), sameName(window));
        after = static_cast<std::size_t>(out.rend() - last);
    }
    return ordered(out);
}

std::vector<Window> antigravityStatusWindows(const json::Value& body) {
    const auto configs = body["userStatus"]["cascadeModelConfigData"]["clientModelConfigs"];
    std::vector<Window> out;
    for (const auto& config : configs.elements()) {
        const auto info = config["quotaInfo"];
        if (!info.isObject()) continue;
        const auto remaining = strictNumber(info["remainingFraction"]);
        if (!remaining) continue;
        out.push_back(makeWindow(Kind::FiveHour, (1 - *remaining) * 100, timeMs(info["resetTime"]),
                                 config["label"].nonEmptyString()));
    }
    return out;
}

}  // namespace agentspeed::quota::vendors
