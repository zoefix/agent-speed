#include "agentspeed/pi_desktop.hpp"

#include <algorithm>
#include <limits>

#include "agentspeed/rfc3339.hpp"

namespace agentspeed::pi_desktop {

namespace {

constexpr std::string_view kKeyPrefix = "pi-desktop:";
// A fork is a new file with the time of the fork in its header and the original times in the rows it copied.
constexpr std::int64_t kCopiedHistoryMs = 2000;

std::optional<std::int64_t> timestampOf(const json::Value& value) {
    const auto text = value.string();
    return text ? parseTimestamp(*text) : std::nullopt;
}

// A finite number at or above 0 in whole milliseconds.
std::optional<std::int64_t> durationOf(const json::Value& value) {
    const auto number = value.finiteNumber();
    return number && *number >= 0 ? value.truncated() : std::nullopt;
}

std::int64_t later(std::int64_t at, std::int64_t ms) {
    constexpr auto kMax = std::numeric_limits<std::int64_t>::max();
    return at > kMax - ms ? kMax : at + ms;
}

std::int64_t earlier(std::int64_t at, std::int64_t ms) {
    constexpr auto kMin = std::numeric_limits<std::int64_t>::min();
    return at < kMin + ms ? kMin : at - ms;
}

// The time of a row that counts: one with an id and a time that is no copied history.
std::optional<std::int64_t> createdOf(const json::Value& line, std::optional<std::int64_t> headerMs) {
    if (!line["id"].isString()) return std::nullopt;
    const auto at = timestampOf(line["createdAt"]);
    return at && headerMs && *at < earlier(*headerMs, kCopiedHistoryMs) ? std::nullopt : at;
}

// PI-Desktop's counts, whose `inputTokens` has no cache in it; nullopt when all four are 0.
std::optional<TokenCounts> tokensOf(const json::Value& usage) {
    const auto fresh = usage["inputTokens"].count(), read = usage["cacheReadTokens"].count();
    const auto write = usage["cacheWriteTokens"].count(), output = usage["outputTokens"].count();
    if (fresh == 0 && read == 0 && write == 0 && output == 0) return std::nullopt;
    TokenCounts tokens;
    tokens.input = TokenCounts::saturatingAdd(TokenCounts::saturatingAdd(fresh, read), write);
    tokens.cachedInput = read;
    tokens.cacheWriteInput = write;
    tokens.output = output;
    tokens.reasoning = usage["reasoningTokens"].count();
    return tokens;
}

// The usage of a compaction, in Pi's names.
std::optional<TokenCounts> piTokensOf(const json::Value& usage) {
    const auto fresh = usage["input"].count(), read = usage["cacheRead"].count();
    const auto write = usage["cacheWrite"].count(), output = usage["output"].count();
    if (fresh == 0 && read == 0 && write == 0 && output == 0) return std::nullopt;
    TokenCounts tokens;
    tokens.input = TokenCounts::saturatingAdd(TokenCounts::saturatingAdd(fresh, read), write);
    tokens.cachedInput = read;
    tokens.cacheWriteInput = write;
    tokens.output = output;
    tokens.reasoning = usage["reasoning"].count();
    tokens.cacheWrite1hInput = std::min(usage["cacheWrite1h"].count(), write);
    return tokens;
}

// A row's calls: the identified operations of a rollup, whose own numbers are then not used, else the usage itself.
std::vector<json::Value> callsOf(const json::Value& meta) {
    const auto usage = meta["usage"];
    if (!usage.isObject()) return {};
    std::vector<json::Value> calls;
    for (const auto& operation : usage["operations"].elements()) {
        if (operation["operationId"].nonEmptyString()) calls.push_back(operation);
    }
    if (calls.empty()) calls.push_back(usage);
    return calls;
}

// The call's own stop reason, else the row's status when it failed; nullopt: unknown. A row without calls has the status.
std::optional<std::string> stopReasonOf(const json::Value& call, const json::Value& meta) {
    if (auto reason = call["modelCall"]["stopReason"].string()) return reason;
    const auto status = meta["status"];
    return status.equals("error") || status.equals("aborted") ? status.string() : std::nullopt;
}

bool hasFailed(const std::optional<std::string>& stopReason) {
    return stopReason == "error" || stopReason == "aborted" || stopReason == "deferred" || stopReason == "pending";
}

json::Value toolCallOf(const json::Value& line) {
    for (const auto& block : line["blocks"].elements()) {
        if (block["type"].equals("tool_call")) return block;
    }
    return {};
}

// When the tool ended: `completedAt`, else its duration after `createdAt`, else `createdAt`.
std::int64_t endOf(const json::Value& block, std::int64_t at) {
    if (const auto completed = timestampOf(block["completedAt"])) return *completed;
    return later(at, durationOf(block["durationMs"]).value_or(0));
}

}  // namespace

bool isHeader(const json::Value& line) {
    const auto type = line["type"];
    return type.equals("storage") || (type.equals("session") && line["sessionId"].isString());
}

// MARK: - Lanes

void Lanes::set(const std::string& lane, Phase phase, std::int64_t sinceMs) {
    if (!settled_.contains(lane)) open_[lane] = {phase, sinceMs};
}

void Lanes::end(const std::string& lane, std::int64_t atMs) {
    if (settled_.contains(lane)) return;
    open_.erase(lane);
    endedMs_ = std::max(atMs, endedMs_.value_or(atMs));
}

void Lanes::settle(const std::string& lane, std::int64_t atMs) {
    end(lane, atMs);
    settled_.insert(lane);
}

void Lanes::endSubagents() {
    std::erase_if(open_, [](const auto& entry) { return !entry.first.empty(); });
}

std::pair<Phase, std::optional<std::int64_t>> Lanes::state() const {
    for (const auto phase : {Phase::Generating, Phase::Tools}) {
        std::optional<std::int64_t> since;
        for (const auto& [name, lane] : open_) {
            if (lane.phase == phase) since = std::max(lane.sinceMs, since.value_or(lane.sinceMs));
        }
        if (since) return {phase, since};
    }
    return {Phase::Idle, endedMs_};
}

// MARK: - Transcript

Transcript::Transcript(const json::Value& header) {
    if (header["type"].equals("session")) headerMs_ = timestampOf(header["createdAt"]);
}

Row Transcript::read(const json::Value& line, const OwnedByOther& ownedByOther) {
    Row row;
    const auto type = line["type"];
    const bool isCompaction = type.equals("compaction");
    if (!isCompaction && !type.equals("message")) return row;
    const auto created = createdOf(line, headerMs_);
    if (!created) return row;
    row.lastMs = created;
    if (isCompaction) {
        const auto key = std::string(kKeyPrefix) + *line["id"].string();
        if (const auto tokens = piTokensOf(line["usage"]); tokens && !ownedByOther(key)) {
            row.calls.push_back({key, line["modelId"].nonEmptyString(), std::nullopt, std::nullopt, *created, *tokens, false});
        }
        return row;
    }
    const auto meta = line["meta"];
    const auto lane = meta["parentToolCallId"].string().value_or("");
    // A call made inside a code-mode tool that is still running changes no lane.
    const bool nested = meta["nestedParentToolCallId"].nonEmptyString().has_value();
    const auto role = line["role"];
    if (role.equals("user")) {
        if (nested) return row;
        if (lane.empty()) lanes_.endSubagents();
        lanes_.set(lane, Phase::Generating, *created);
    } else if (role.equals("assistant")) {
        assistant(line, *created, lane, nested, ownedByOther, row);
    } else if (role.equals("tool")) {
        tool(line, *created, lane, nested, ownedByOther, row);
    }
    return row;
}

// `createdAt` is the moment the stream opened: the stream's own length ends the row, the request's length starts it.
void Transcript::assistant(const json::Value& line, std::int64_t at, const std::string& lane, bool nested,
                           const OwnedByOther& ownedByOther, Row& row) {
    const auto meta = line["meta"];
    if (meta["status"].equals("streaming")) {
        // The unfinished part of a reply, saved because the user wrote into the running turn.
        if (!nested) lanes_.set(lane, Phase::Generating, at);
        return;
    }
    const auto calls = callsOf(meta);
    // A rollup has one time for all its calls, which then get none.
    const bool single = calls.size() == 1;
    const auto timing = single ? calls.front()["modelCall"] : json::Value();
    const auto measured = durationOf(timing["durationMs"]);
    const auto whole = measured ? measured : durationOf(meta["responseDurationMs"]);
    const auto stream = durationOf(meta["modelStreamDurationMs"]);
    const auto end = later(at, whole && stream ? std::min(*whole, *stream) : whole ? *whole : stream.value_or(0));
    std::optional<std::int64_t> start, first;
    if (whole) start = earlier(end, *whole);
    if (const auto token = durationOf(timing["firstTokenMs"]); measured && token && *token <= *measured) first = *start + *token;
    row.lastMs = std::max(at, end);

    bool isOwned = calls.empty();
    for (const auto& call : calls) {
        auto key = std::string(kKeyPrefix) + call["operationId"].nonEmptyString().value_or(*line["id"].string());
        if (ownedByOther(key)) continue;
        isOwned = true;
        const auto tokens = tokensOf(call);
        if (!tokens) continue;
        const bool timed = single && !hasFailed(stopReasonOf(call, meta));
        auto model = call["modelId"].nonEmptyString();
        if (!model) model = meta["modelId"].nonEmptyString();
        row.calls.push_back({std::move(key), std::move(model), timed ? start : std::nullopt, timed ? first : std::nullopt, end, *tokens, lane.empty()});
    }
    if (!isOwned || nested) return;
    if (stopReasonOf(calls.empty() ? json::Value() : calls.back(), meta) == "toolUse") {
        lanes_.set(lane, Phase::Tools, end);
    } else {
        lanes_.end(lane, end);
    }
}

void Transcript::tool(const json::Value& line, std::int64_t at, const std::string& lane, bool nested, const OwnedByOther& ownedByOther,
                      Row& row) {
    const auto block = toolCallOf(line);
    const auto end = endOf(block, at);
    row.lastMs = std::max(at, end);
    const auto details = block["result"]["details"];
    // Image requests, side usage: no times, and never the agent's model.
    for (const auto& operation : details["operations"].elements()) {
        const auto usage = operation["usage"];
        const auto id = usage["operationId"].nonEmptyString();
        const auto tokens = tokensOf(usage);
        if (!id || !tokens) continue;
        auto key = std::string(kKeyPrefix) + *id;
        if (ownedByOther(key)) continue;
        row.calls.push_back({std::move(key), usage["modelId"].nonEmptyString(), std::nullopt, std::nullopt, end, *tokens, false});
    }
    if (nested) return;
    // A `Task` row of the session also says how its sub-agent stands.
    const auto callId = block["callId"].nonEmptyString();
    if (const auto status = details["status"]; lane.empty() && block["name"].equals("Task") && callId && status.isString()) {
        if (status.equals("running")) {
            lanes_.set(*callId, Phase::Generating, end);
        } else {
            lanes_.settle(*callId, end);
        }
    }
    lanes_.set(lane, Phase::Generating, end);
}

std::optional<ToolRow> toolRow(const json::Value& line, std::optional<std::int64_t> headerMs) {
    if (!line["type"].equals("message") || !line["role"].equals("tool")) return std::nullopt;
    const auto created = createdOf(line, headerMs);
    const auto meta = line["meta"], block = toolCallOf(line);
    if (!created || meta["parentToolCallId"].nonEmptyString() || meta["nestedParentToolCallId"].nonEmptyString()) return std::nullopt;
    if (!timestampOf(block["completedAt"]) && !durationOf(block["durationMs"])) return std::nullopt;
    const auto status = block["status"];
    return ToolRow{block, *created, endOf(block, *created),
                   line["isError"].isTrue() || block["isError"].isTrue() || status.equals("error") || status.equals("denied")};
}

}  // namespace agentspeed::pi_desktop
