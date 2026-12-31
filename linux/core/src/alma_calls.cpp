#include <algorithm>
#include <limits>

#include "agentspeed/alma.hpp"
#include "agentspeed/text.hpp"

// METRICS 4.25 Calls: what the rows of Alma's database count, by rules that need no database.
namespace agentspeed::alma {

namespace {

using ModelAndProvider = std::pair<std::optional<std::string>, std::optional<std::string>>;

constexpr std::string_view kKeyPrefix = "alma:";
constexpr std::string_view kAgentProtocol = "acp";
// How the ids of the entries Alma offers itself for other agents end (`codex-acp`).
constexpr std::string_view kAgentSuffix = "-acp";
constexpr std::string_view kPluginPrefix = "plugin:";
// The most requests one response of deleted steps stands for.
constexpr std::int64_t kMaxRequests = 100'000;

std::int64_t saturatingMinus(std::int64_t a, std::int64_t b) {
    constexpr auto kMin = std::numeric_limits<std::int64_t>::min();
    return b > 0 && a < kMin + b ? kMin : a - b;
}

std::optional<std::string> trimmed(const std::optional<std::string>& value) {
    if (!value || !text::hasVisibleText(*value)) return std::nullopt;
    return text::strip(*value);
}

std::optional<ParsedResponse> responseOf(const std::string& id, std::string agentId, const Counts& counts, std::int64_t endMs,
                                         ModelAndProvider model) {
    const auto tokens = tokensOf(counts);
    if (tokens.input == 0 && tokens.output == 0) return std::nullopt;
    ParsedResponse response;
    response.key = std::string(kKeyPrefix) + id;
    response.source = SourceKind::Alma;
    response.agentId = std::move(agentId);
    response.model = std::move(model.first);
    response.provider = std::move(model.second);
    response.endMs = endMs;
    response.tokens = tokens;
    return response;
}

}  // namespace

void Counts::add(const Counts& other) {
    input = TokenCounts::saturatingAdd(input, other.input);
    output = TokenCounts::saturatingAdd(output, other.output);
    cached = TokenCounts::saturatingAdd(cached, other.cached);
    cacheWrite = TokenCounts::saturatingAdd(cacheWrite, other.cacheWrite);
    reasoning = TokenCounts::saturatingAdd(reasoning, other.reasoning);
}

Counts Counts::remainderAfter(const Counts& other) const {
    const auto rest = [](std::int64_t a, std::int64_t b) { return a > b ? a - b : 0; };
    return {rest(input, other.input), rest(output, other.output), rest(cached, other.cached), rest(cacheWrite, other.cacheWrite),
            rest(reasoning, other.reasoning)};
}

std::optional<Counts> Counts::minus(const Counts& other) const {
    if (input < other.input || output < other.output || cached < other.cached || cacheWrite < other.cacheWrite || reasoning < other.reasoning) {
        return std::nullopt;
    }
    return remainderAfter(other);
}

bool Providers::isOtherAgent(const std::optional<std::string>& id) const {
    if (!id) return false;
    if (*id == kAgentProtocol || id->ends_with(kAgentSuffix)) return true;
    const auto type = types.find(*id);
    return type != types.end() && type->second == kAgentProtocol;
}

std::optional<std::string> Providers::typeOf(const std::optional<std::string>& id) const {
    if (!id) return std::nullopt;
    const auto type = types.find(*id);
    return type == types.end() ? std::nullopt : trimmed(type->second);
}

ModelAndProvider splitModel(const std::optional<std::string>& raw) {
    auto value = trimmed(raw);
    if (!value) return {std::nullopt, std::nullopt};
    auto colon = value->find(':');
    for (int part = 1; part < 3 && colon != std::string::npos && value->starts_with(kPluginPrefix); ++part) colon = value->find(':', colon + 1);
    if (colon == std::string::npos || colon == 0 || colon + 1 == value->size()) return {std::move(value), std::nullopt};
    return {value->substr(colon + 1), value->substr(0, colon)};
}

ModelAndProvider modelOf(const Op& op, const Providers& providers) {
    auto type = providers.typeOf(op.providerId);
    if (!op.isSubagent) return {splitModel(op.model).first, std::move(type)};
    return {trimmed(op.model), type ? std::move(type) : trimmed(op.providerId)};
}

TokenCounts tokensOf(const Counts& counts) {
    TokenCounts tokens;
    const auto caches = counts.cached + counts.cacheWrite;
    tokens.input = caches > counts.input ? TokenCounts::saturatingAdd(counts.input, caches) : counts.input;
    tokens.cachedInput = std::min(counts.cached, tokens.input);
    tokens.cacheWriteInput = std::min(counts.cacheWrite, tokens.input - tokens.cachedInput);
    tokens.output = counts.output;
    tokens.reasoning = std::min(counts.reasoning, counts.output);
    return tokens;
}

// Only a request that called no tool has a start: the interval of the others includes the run time of their tools.
std::optional<ParsedResponse> callOf(const Step& step, const Op& op, const Providers& providers, const std::string& path) {
    if (!step.createdMs) return std::nullopt;
    auto call = responseOf(step.id, path + "#" + op.agent(), step.counts, *step.createdMs, modelOf(op, providers));
    if (call && step.type == "call_llm" && step.durationMs && *step.durationMs > 0) call->startMs = saturatingMinus(*step.createdMs, *step.durationMs);
    return call;
}

std::optional<ParsedResponse> callOf(const UsageRow& row, const Providers& providers, const std::string& path) {
    if (!row.timeMs) return std::nullopt;
    auto [model, providerId] = splitModel(row.model);
    return responseOf(row.id, path + "#" + row.thread.value_or(std::string(kBackground)), row.counts, *row.timeMs,
                      {std::move(model), providers.typeOf(providerId)});
}

std::optional<ParsedResponse> deletedStepsOf(const Op& op, const std::vector<Step>& steps, const Providers& providers, const std::string& path) {
    const auto missing = op.stepCount - static_cast<std::int64_t>(steps.size());
    if (missing <= 0 || !op.endedMs) return std::nullopt;
    Counts held;
    for (const auto& step : steps) held.add(step.counts);
    auto call = responseOf(op.id, path + "#" + op.agent(), op.counts.remainderAfter(held), *op.endedMs, modelOf(op, providers));
    if (call) call->requestCount = std::min(missing, kMaxRequests);
    return call;
}

bool isAgentId(std::string_view agentId) {
    return !(agentId.ends_with(kBackground) && agentId.substr(0, agentId.size() - kBackground.size()).ends_with('#'));
}

}  // namespace agentspeed::alma
