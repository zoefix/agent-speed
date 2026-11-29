#include "agentspeed/openbitfun_ledger.hpp"

#include <algorithm>
#include <set>

#include "agentspeed/openbitfun.hpp"
#include "agentspeed/rfc3339.hpp"
#include "agentspeed/text.hpp"

namespace agentspeed::openbitfun {

namespace {

std::optional<std::string> nonBlank(const json::Value& value) {
    auto text = value.string();
    if (!text || isBlank(*text)) return std::nullopt;
    return text;
}

// `token_details.openbitfunModelRequest` when it is an object with `version == 1` and a non-blank `attemptId`.
json::Value contextOf(const json::Value& details) {
    const auto context = details.isObject() ? details["openbitfunModelRequest"] : json::Value();
    if (!context.isObject() || !nonBlank(context["attemptId"])) return {};
    const auto version = context["version"].number();
    return version && *version == 1.0 ? context : json::Value();
}

std::optional<std::int64_t> integer(const json::Value& value) {
    return value.isIntegerLiteral() ? value.truncated() : std::nullopt;
}

std::optional<std::int64_t> timeOf(const json::Value& value) {
    const auto text = value.string();
    return text ? parseTimestamp(*text) : std::nullopt;
}

}  // namespace

std::optional<Record> parseRecord(const json::Value& element) {
    if (!element.isObject()) return std::nullopt;
    auto session = nonBlank(element["session_id"]);
    if (!session) return std::nullopt;
    const auto details = element["token_details"];
    const auto context = contextOf(details);
    const auto stamp = element["timestamp"].string();
    if (!context && !stamp) return std::nullopt;
    auto start = context ? timeOf(context["startedAt"]) : std::nullopt;
    if (!start) start = timeOf(element["timestamp"]);
    if (!start) return std::nullopt;

    Record r;
    r.sessionId = std::move(*session);
    r.hasContext = context.valid();
    r.key = "openbitfun:" + (context ? *context["attemptId"].string() : r.sessionId + "@" + *stamp);
    r.turnId = element["turn_id"].string();
    r.startMs = *start;
    r.rawInput = integer(element["input_tokens"]);
    r.rawOutput = integer(element["output_tokens"]);
    auto& t = r.tokens;
    t.input = element["input_tokens"].count();
    t.cachedInput = std::min(element["cached_tokens"].count(), t.input);
    t.cacheWriteInput = std::min(element["cache_write_tokens"].count(), t.input - t.cachedInput);
    t.output = element["output_tokens"].count();
    t.reasoning = std::min(details.isObject() ? details["reasoningTokenCount"].count() : std::int64_t{0}, t.output);
    if (context) {
        r.roundId = context["roundId"].string();
        if (const auto attempt = integer(context["attemptIndex"]); attempt && *attempt >= 1) r.attemptIndex = attempt;
        r.completed = context["outcome"].equals("completed");
    }
    const auto usage = context ? context["usageKnown"] : json::Value();
    r.empty = (usage.isBool() && !usage.isTrue()) || (t.input == 0 && t.output == 0);
    for (const auto& candidate : {context ? context["responseModel"] : json::Value(), context ? context["requestedModel"] : json::Value(),
                                  element["effective_model_name"]}) {
        if (const auto model = nonBlank(candidate)) {
            r.model = text::strip(*model);
            break;
        }
    }
    return r;
}

std::optional<LedgerDocument> parseLedger(std::string_view text) {
    json::Document doc;
    if (!doc.parse(text)) return std::nullopt;
    const auto root = doc.root();
    const auto records = root.isObject() ? root["records"] : json::Value();
    if (!records.isArray()) return std::nullopt;
    LedgerDocument out;
    std::set<std::string> seen;
    for (const auto& element : records.elements()) {
        if (element.isObject()) {
            if (auto id = nonBlank(element["session_id"]); id && seen.insert(*id).second) out.sessionIds.push_back(std::move(*id));
        }
        if (auto record = parseRecord(element)) {
            out.records.push_back(std::move(*record));
        } else {
            ++out.malformed;
        }
    }
    return out;
}

std::optional<LedgerDocument> readLedger(const std::string& path) {
    const auto text = readWhole(path, kMaxLedgerFileBytes);
    return text ? parseLedger(*text) : std::nullopt;
}

}  // namespace agentspeed::openbitfun
