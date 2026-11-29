#include "agentspeed/openbitfun_session.hpp"

#include <algorithm>
#include <set>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/json.hpp"

namespace agentspeed::openbitfun {

namespace {

Loose looseOf(const json::Value& value) {
    if (!value.valid() || value.isNull()) return {};
    if (auto text = value.string()) return {Loose::Kind::String, std::move(*text)};
    return {Loose::Kind::Other, std::string(value.raw())};
}

std::optional<std::int64_t> integer(const json::Value& value) {
    return value.isIntegerLiteral() ? value.truncated() : std::nullopt;
}

std::optional<std::string> nonBlank(const json::Value& value) {
    auto text = value.string();
    if (!text || isBlank(*text)) return std::nullopt;
    return text;
}

std::optional<std::string> stringOf(const Loose& value) {
    return value.kind == Loose::Kind::String ? std::optional<std::string>(value.text) : std::nullopt;
}

}  // namespace

std::optional<Metadata> parseMetadata(std::string_view text) {
    json::Document doc;
    if (!doc.parse(text) || !doc.root().isObject()) return std::nullopt;
    const auto root = doc.root();
    Metadata m;
    m.sessionId = root["sessionId"].string();
    const auto relationship = root["relationship"];
    m.subagent = root["sessionKind"].equals("subagent") || (relationship.isObject() && relationship["kind"].equals("subagent"));
    if (relationship.isObject()) m.parentSessionId = nonBlank(relationship["parentSessionId"]);
    m.workspacePath = nonBlank(root["workspacePath"]);
    m.lastActiveAt = root["lastActiveAt"].truncated();
    m.lastFinishedAt = root["lastFinishedAt"].truncated();
    if (const auto last = root["lastTurn"]; last.isObject()) {
        m.lastTurn.turnId = looseOf(last["turnId"]);
        m.lastTurn.inProgress = last["status"].equals("inprogress");
        m.lastTurn.endTime = last["endTime"].truncated();
    }
    if (const auto usage = root["currentContextUsage"]; usage.isObject()) {
        Metadata::Usage u;
        u.fromModelRequest = usage["source"].equals("model_request");
        u.turnId = looseOf(usage["turnId"]);
        u.inputTokens = integer(usage["inputTokens"]);
        u.outputTokens = integer(usage["outputTokens"]);
        u.timestamp = usage["timestamp"].truncated();
        m.usage = std::move(u);
    }
    return m;
}

std::optional<Turn> parseTurn(std::string_view text) {
    json::Document doc;
    if (!doc.parse(text) || !doc.root().isObject()) return std::nullopt;
    const auto root = doc.root();
    Turn t;
    t.turnId = root["turnId"].string();
    t.startTime = root["startTime"].truncated();
    const auto rounds = root["modelRounds"];
    for (const auto& element : rounds.isArray() ? rounds.elements() : std::vector<json::Value>{}) {
        if (!element.isObject()) continue;
        Round r;
        r.id = element["id"].string();
        r.open = element["status"].equals("streaming") || element["status"].equals("pending");
        r.startTime = element["startTime"].truncated();
        r.endTime = element["endTime"].truncated();
        r.attemptCount = integer(element["attemptCount"]);
        r.ttftMs = element["ttftMs"].truncated();
        r.firstVisibleOutputMs = element["firstVisibleOutputMs"].truncated();
        r.streamDurationMs = element["streamDurationMs"].truncated();
        t.rounds.push_back(std::move(r));
    }
    return t;
}

std::shared_ptr<const Metadata> SessionFolder::metadata() {
    const auto path = metadataPath(folder_);
    const auto id = fileId(path);
    if (metadataRead_ && id == metadataId_) return metadata_;
    metadataRead_ = true;
    metadataId_ = id;
    metadataRegular_ = id.has_value();
    metadata_.reset();
    if (id) {
        if (const auto text = readWhole(path, kMaxMetadataBytes)) {
            if (auto parsed = parseMetadata(*text)) metadata_ = std::make_shared<const Metadata>(std::move(*parsed));
        }
    }
    return metadata_;
}

bool SessionFolder::isSession(const std::string& id) {
    const auto parsed = metadata();
    if (!metadataRegular_) return false;
    return !parsed || parsed->sessionId == id;
}

const Turn* SessionFolder::turn(const std::optional<std::string>& id) {
    if (!id) return nullptr;
    const auto folder = turnsPath(folder_);
    if (const auto name = turnNames_.find(*id); name != turnNames_.end()) {
        const auto cached = turns_.find(name->second);
        if (cached != turns_.end() && fileId(fsx::join(folder, name->second)) == cached->second.id && cached->second.turn &&
            cached->second.turn->turnId == id) {
            return &*cached->second.turn;
        }
    }
    // Links are never followed below a root: a linked `turns` folder has no turns.
    const auto names = fsx::isPlainDirectory(folder) ? turnFilesDescending(openbitfun::names(folder)) : std::vector<std::string>{};
    std::set<std::string> present;
    const Turn* found = nullptr;
    for (const auto& name : names) {
        const auto file = fileId(fsx::join(folder, name));
        if (!file) continue;
        present.insert(name);
        auto cached = turns_.find(name);
        if (cached == turns_.end() || cached->second.id != *file) {
            const auto text = readWhole(fsx::join(folder, name), kMaxTurnBytes);
            cached = turns_.insert_or_assign(name, Cached{*file, text ? parseTurn(*text) : std::nullopt}).first;
        }
        if (cached->second.turn && cached->second.turn->turnId == id) {
            turnNames_[*id] = name;
            present.insert(names.begin(), names.end());
            found = &*cached->second.turn;
            break;
        }
    }
    if (!found) turnNames_.erase(*id);
    std::erase_if(turns_, [&](const auto& entry) { return !present.contains(entry.first); });
    return found;
}

std::map<std::string, std::optional<FileId>> SessionFolder::turnIdentity() const {
    std::map<std::string, std::optional<FileId>> out;
    const auto folder = turnsPath(folder_);
    if (!fsx::isPlainDirectory(folder)) return out;
    for (const auto& name : names(folder)) {
        if (turnNumber(name)) out[name] = fileId(fsx::join(folder, name));
    }
    return out;
}

std::pair<Phase, std::optional<std::int64_t>> phaseOf(const Metadata* metadata, SessionFolder& folder) {
    const Metadata::LastTurn last = metadata ? metadata->lastTurn : Metadata::LastTurn{};
    Phase phase = Phase::Idle;
    std::optional<std::int64_t> at;
    if (last.inProgress) {
        const auto* turn = folder.turn(stringOf(last.turnId));
        const auto* rounds = turn ? &turn->rounds : nullptr;
        if (rounds && !rounds->empty() && rounds->back().open) {
            phase = Phase::Generating;
            at = rounds->back().startTime;
        } else if (rounds && !rounds->empty()) {
            phase = Phase::Tools;
            at = rounds->back().endTime;
        } else {
            phase = Phase::Generating;
            if (turn) at = turn->startTime;
            if (metadata && metadata->usage && metadata->usage->turnId == last.turnId && metadata->usage->timestamp &&
                (!at || *metadata->usage->timestamp > *at)) {
                at = metadata->usage->timestamp;
            }
        }
    } else {
        at = last.endTime;
        if (!at && metadata) at = metadata->lastFinishedAt;
    }
    if (!at && metadata) at = metadata->lastActiveAt;
    return {phase, at};
}

}  // namespace agentspeed::openbitfun
