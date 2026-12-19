#include <algorithm>

#include "agentspeed/actions.hpp"
#include "agentspeed/json.hpp"
#include "agentspeed/minimax.hpp"
#include "agentspeed/text.hpp"

// METRICS 4.24 Message rows and Advisor calls.
namespace agentspeed::minimax {

namespace {

constexpr std::size_t kMaxResultBytes = 1U << 20;

std::optional<std::string> trimmedText(const json::Value& value) {
    const auto raw = value.string();
    if (!raw) return std::nullopt;
    auto trimmed = text::strip(*raw);
    if (trimmed.empty()) return std::nullopt;
    return trimmed;
}

std::optional<AdvisorCall> advisorCall(const std::string& id, const json::Value& result) {
    // One decoded byte can take up to six bytes in the outer JSON string.
    if (!result.isString() || result.raw().size() > 6 * kMaxResultBytes) return std::nullopt;
    const auto data = result.string();
    json::Document doc;
    if (data->size() > kMaxResultBytes || !doc.parse(*data) || !doc.root().isObject()) return std::nullopt;
    const auto details = doc.root()["details"];
    if (!details.isObject()) return std::nullopt;

    AdvisorCall call;
    auto& tokens = call.tokens;
    tokens.input = details["inputTokens"].count();
    tokens.output = details["outputTokens"].count();
    if (tokens.input == 0 && tokens.output == 0) return std::nullopt;
    // The advisor's input already includes both caches.
    tokens.cachedInput = std::min(details["cacheReadTokens"].count(), tokens.input);
    tokens.cacheWriteInput = std::min(details["cacheWriteTokens"].count(), tokens.input - tokens.cachedInput);
    call.callId = id;
    call.model = trimmedText(details["modelId"]);
    if (call.model) call.provider = trimmedText(details["providerId"]);
    if (const auto ms = details["durationMs"].truncated(); ms && *ms > 0) call.durationMs = ms;
    return call;
}

void readTools(Message& message, const json::Value& tools) {
    if (!tools.isArray()) return;
    const bool review = message.kind == Message::Kind::Review;
    message.hasTools = !review && tools.size() > 0;
    for (const auto& element : tools.elements()) {
        if (!element.isObject()) continue;
        ToolCall call;
        call.id = element["tool_call_id"].string();
        call.name = element["tool_name"].string();
        if (!call.id || !call.name) continue;
        if (*call.name == (review ? "advisor_review" : "advisor")) {
            if (auto advisor = advisorCall(*call.id, element["tool_call_result_data"])) message.advisors.push_back(std::move(*advisor));
        }
        if (review) continue;
        const auto parent = element["parent_tool_call_id"];
        call.hasParent = parent.valid() && !parent.isNull();
        const auto args = element["tool_call_args"];
        call.digest = work::inputDigest(args.isString() ? args : json::Value());
        if (const auto status = element["tool_call_status"].number(); status && (*status == 2 || *status == 3)) {
            call.done = true;
            call.failed = *status == 3;
        }
        message.tools.push_back(std::move(call));
    }
}

}  // namespace

std::optional<Message> Message::parse(const std::optional<std::string>& role, std::string_view text) {
    json::Document doc;
    if (text.size() > kMaxRowBytes || !doc.parse(text) || !doc.root().isObject()) return std::nullopt;
    const auto obj = doc.root();
    const auto kind = obj["kind"];
    Message message;
    if (role != "assistant") {
        if (role == "user" && !kind.isString()) message.kind = Kind::User;
        return message;
    }
    if (kind.isString()) {
        if (kind.equals("advisor_review")) {
            message.kind = Kind::Review;
            readTools(message, obj["tool_calls"]);
        }
        return message;
    }
    const auto usage = obj["usage"];
    if (!usage.isObject()) {
        message.kind = Kind::Pending;
        return message;
    }
    message.kind = Kind::Step;
    message.counts = {usage["input_tokens"].count(), usage["output_tokens"].count(), usage["cache_read"].count(), usage["cache_write"].count()};
    if (const auto r = usage["request_duration_ms"].truncated(); r && *r > 0) message.requestMs = r;
    if (const auto d = usage["decode_duration_ms"].truncated(); d && *d >= 0) message.decodeMs = d;
    readTools(message, obj["tool_calls"]);
    return message;
}

}  // namespace agentspeed::minimax
