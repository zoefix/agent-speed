#include "agentspeed/commandcode_parser.hpp"

#include <algorithm>

#include "agentspeed/json.hpp"
#include "agentspeed/rfc3339.hpp"

namespace agentspeed {

namespace commandcode {

namespace {

constexpr std::int64_t kCopiedHistoryMs = 2000;

bool hasBlock(const json::Value& content, std::string_view type) {
    if (!content.isArray()) return false;
    const auto blocks = content.elements();
    return std::any_of(blocks.begin(), blocks.end(), [&](const json::Value& b) { return b.isObject() && b["type"].equals(type); });
}

// METRICS 4.22 Tokens: `inputTokens` includes the cache reads and writes, and is kept at least their sum.
void readUsage(const json::Value& usage, Line& line) {
    if (!usage.isObject()) return;
    const auto input = usage["inputTokens"].count(), output = usage["outputTokens"].count();
    const auto cacheRead = usage["cacheReadTokens"].count(), cacheWrite = usage["cacheWriteTokens"].count();
    line.hasUsage = input > 0 || output > 0 || cacheRead > 0 || cacheWrite > 0;
    line.tokens.input = std::max(input, TokenCounts::saturatingAdd(cacheRead, cacheWrite));
    line.tokens.cachedInput = cacheRead;
    line.tokens.cacheWriteInput = cacheWrite;
    line.tokens.cacheWrite1hInput = std::min(usage["cacheWriteTokens1h"].count(), cacheWrite);
    line.tokens.output = output;
}

}  // namespace

std::optional<std::int64_t> createdMs(const json::Value& message) {
    const auto created = message["meta"]["createdAt"];
    if (const auto at = created.finiteNumber(); at && *at > 0) return created.truncated();
    return std::nullopt;
}

std::string responseKey(const std::string& id, std::int64_t timestampMs) { return "commandcode:" + id + ":" + std::to_string(timestampMs); }

Line readLine(const json::Value& root) {
    Line line;
    const auto type = root["type"];
    const auto message = root["message"];
    if (type.equals("session")) line.kind = Kind::Session;
    else if (type.equals("message")) line.kind = message.isObject() ? Kind::Message : Kind::Other;
    else if (type.equals("effort_change")) line.kind = Kind::EffortChange;
    else if (type.equals("model_change")) line.kind = Kind::ModelChange;
    line.id = root["id"].string();
    if (const auto ts = root["timestamp"]; ts.isString()) line.timestampMs = parseTimestamp(*ts.string());
    switch (line.kind) {
        case Kind::Session:
            line.supported = root["version"].number() == 3.0;
            line.cwd = root["cwd"].string();
            break;
        case Kind::Message: {
            const auto role = message["role"];
            line.role = role.equals("assistant") ? Role::Assistant : role.equals("user") ? Role::User : Role::Other;
            line.createdMs = createdMs(message);
            line.usesTools = hasBlock(message["content"], "tool_use");
            line.hasToolResults = hasBlock(message["content"], "tool_result");
            line.model = root["model"].nonEmptyString();
            line.effort = root["effort"].string();
            readUsage(root["usage"], line);
            break;
        }
        case Kind::EffortChange:
            line.effort = root["effort"].string();
            break;
        default:
            break;
    }
    return line;
}

}  // namespace commandcode

using namespace commandcode;

CommandCodeParser::CommandCodeParser(std::string agentId, Deduper& deduper)
    : TranscriptParser(std::move(agentId), deduper, SourceKind::CommandCode) {
    setSource(SourceKind::CommandCode);
}

void CommandCodeParser::reset() {
    TranscriptParser::reset();
    headerSeen_ = false;
    readsEntries_ = false;
    headerMs_.reset();
    pendingStartMs_.reset();
    setSource(SourceKind::CommandCode);
}

CopyFacts CommandCodeParser::copyFacts() const {
    CopyFacts facts;
    facts.createdMs = headerMs_;
    facts.readsEntries = readsEntries_;
    return facts;
}

void CommandCodeParser::feed(std::string_view text, ResponseSink& sink) {
    if (json::isBlank(text)) return;
    json::Document doc;
    if (!doc.parse(text) || !doc.root().isObject()) {
        countMalformed();
        return;
    }
    apply(readLine(doc.root()), sink);
    observe(doc.root(), text);
}

void CommandCodeParser::apply(const Line& line, ResponseSink& sink) {
    if (line.kind == Kind::Session) {
        if (headerSeen_) return;
        headerSeen_ = true;
        // Command Code refuses a newer format; another version's layout is not guessed.
        readsEntries_ = line.supported;
        if (!readsEntries_) return;
        headerMs_ = line.timestampMs;
        setProjectFromCwd(line.cwd);
        markChanged();
        if (line.timestampMs) touch(*line.timestampMs);
        return;
    }
    // Forks and clones copy entries with their own timestamps (METRICS 4.22 Deduplication and copied history).
    if (!readsEntries_ || !line.id || !line.timestampMs || (headerMs_ && *line.timestampMs < *headerMs_ - kCopiedHistoryMs)) return;
    const std::int64_t ts = *line.timestampMs;
    touch(ts);
    switch (line.kind) {
        case Kind::Message:
            if (line.role == Role::Assistant) {
                applyAssistant(line, ts, sink);
            } else if (line.role == Role::User && line.hasToolResults) {
                pendingStartMs_ = ts;
                setPhase(Phase::Generating, ts, ts);
            } else if (line.role == Role::User) {
                pendingStartMs_ = line.createdMs;
                // The notice of a failed run has no `createdAt`: the run is over.
                if (!line.createdMs) setPhase(Phase::Idle, ts, std::nullopt);
            }
            break;
        case Kind::EffortChange:
            setModes(ExecutionModes::of(native::effort(line.effort, ModeEvidence::Selected, ModeScope::Session)));
            break;
        // Command Code keeps an effort per model; the new model's is written with its first call (EXECUTION-MODES).
        case Kind::ModelChange:
            setModes(ExecutionModes());
            break;
        default:
            break;
    }
}

void CommandCodeParser::applyAssistant(const Line& line, std::int64_t ts, ResponseSink& sink) {
    const auto key = responseKey(*line.id, ts);
    if (deduper().ownedByOther(key, agentId())) return;
    const auto startMs = pendingStartMs_;
    pendingStartMs_.reset();
    if (line.hasUsage) {
        // The call's own effort, or none, is both its only fact and the context (EXECUTION-MODES, Command Code).
        const auto modes = ExecutionModes::of(native::effort(line.effort, ModeEvidence::Recorded, ModeScope::Request));
        setModes(modes);
        ParsedResponse r;
        r.key = key;
        r.source = SourceKind::CommandCode;
        r.agentId = agentId();
        r.model = line.model;
        r.startMs = startMs;
        r.endMs = line.createdMs.value_or(ts);
        r.tokens = line.tokens;
        r.modes = modes;
        // A repeat in the same file is an update (METRICS 4.4).
        const bool completion = deduper().tryClaim(key, agentId());
        sink.onResponse(r, completion);
        // A response without a model leaves the agent's model as it was.
        setModel(line.model);
    }
    setPhase(line.usesTools ? Phase::Tools : Phase::Idle, ts, std::nullopt);
}

}  // namespace agentspeed
