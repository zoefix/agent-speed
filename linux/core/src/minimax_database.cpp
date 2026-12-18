#include <sqlite3.h>

#include <algorithm>
#include <cmath>
#include <limits>

#include "agentspeed/actions.hpp"
#include "agentspeed/json.hpp"
#include "agentspeed/minimax.hpp"
#include "agentspeed/text.hpp"

// METRICS 4.24 Opening and rows: the runtime's tables, read in one short transaction at a time.
namespace agentspeed::minimax {

namespace {

constexpr std::int64_t kTokenCap = 1'000'000'000'000;

using Columns = std::set<std::string, std::less<>>;

Columns columnsOf(const sqlite::Connection& connection, const std::string& table) {
    auto query = connection.prepare("PRAGMA table_info(" + table + ")");
    Columns columns;
    while (query.step()) {
        if (auto name = query.getString(1)) columns.insert(std::move(*name));
    }
    return columns;
}

bool hasAll(const Columns& columns, std::initializer_list<std::string_view> required) {
    return std::all_of(required.begin(), required.end(), [&](std::string_view c) { return columns.contains(c); });
}

// The column when it is text of at most 32 MiB, else NULL.
std::string bounded(const std::string& column) {
    return "CASE WHEN typeof(" + column + ") = 'text' AND length(CAST(" + column + " AS BLOB)) <= " + std::to_string(kMaxRowBytes) +
           " THEN " + column + " END";
}

std::optional<std::string> textOf(const sqlite::Statement& query, int column) {
    return query.columnType(column) == SQLITE_TEXT ? query.getString(column) : std::nullopt;
}

// Unix ms as an integer or a finite real, truncated and saturated (METRICS 3.6).
std::optional<std::int64_t> msOf(const sqlite::Statement& query, int column) {
    switch (query.columnType(column)) {
        case SQLITE_INTEGER: return query.getInt64(column);
        case SQLITE_FLOAT: {
            const double ms = std::trunc(query.getDouble(column));
            if (!std::isfinite(ms)) return std::nullopt;
            if (ms >= 9.223372036854775807e18) return std::numeric_limits<std::int64_t>::max();
            if (ms <= -9.223372036854775808e18) return std::numeric_limits<std::int64_t>::min();
            return static_cast<std::int64_t>(ms);
        }
        default: return std::nullopt;
    }
}

// A METRICS 3.2 token value of a column: any other type counts 0.
std::int64_t tokenOf(const sqlite::Statement& query, int column) {
    switch (query.columnType(column)) {
        case SQLITE_INTEGER: return std::clamp<std::int64_t>(query.getInt64(column), 0, kTokenCap);
        case SQLITE_FLOAT: {
            const double value = query.getDouble(column);
            if (std::isnan(value) || value <= 0) return 0;
            if (value >= static_cast<double>(kTokenCap)) return kTokenCap;
            return static_cast<std::int64_t>(value);
        }
        default: return 0;
    }
}

const std::string kMessageColumns = "SELECT id, session_id, msg_id, role, turn_id, created_at_ms, " + bounded("data_json") +
                                    " FROM local_runtime_message_rows";
const std::string kTokenColumns =
    "SELECT id, session_id, turn_id, model, ts, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens FROM local_runtime_token_usage";
const std::string kSessionColumns = "SELECT session_id, parent_session_id, workspace_dir, " + bounded("extra_data_json") +
                                    ", updated_at_ms FROM local_runtime_sessions";

MessageRow messageOf(const sqlite::Statement& query) {
    MessageRow row;
    row.id = query.getInt64(0);
    row.sessionId = textOf(query, 1);
    row.msgId = textOf(query, 2);
    row.turnId = textOf(query, 4);
    row.timeMs = msOf(query, 5);
    if (query.columnType(6) == SQLITE_TEXT) row.message = Message::parse(textOf(query, 3), query.getText(6));
    return row;
}

TokenRow tokenRowOf(const sqlite::Statement& query) {
    TokenRow row;
    row.id = query.getInt64(0);
    row.sessionId = textOf(query, 1);
    row.turnId = textOf(query, 2);
    row.model = textOf(query, 3);
    row.ts = msOf(query, 4);
    row.counts = {tokenOf(query, 5), tokenOf(query, 6), tokenOf(query, 7), tokenOf(query, 8)};
    return row;
}

SessionRow sessionOf(const sqlite::Statement& query) {
    SessionRow session;
    session.id = *query.getString(0);
    if (const auto parent = textOf(query, 1); parent && text::hasVisibleText(*parent)) session.parentId = text::strip(*parent);
    if (auto cwd = textOf(query, 2); cwd && !cwd->empty()) session.cwd = std::move(cwd);
    if (query.columnType(3) == SQLITE_TEXT) {
        json::Document doc;
        if (doc.parse(query.getText(3)) && doc.root().isObject()) {
            if (const auto model = doc.root()["effectiveModel"]; model.isString()) session.model = model.string();
        }
    }
    session.updatedMs = msOf(query, 4);
    return session;
}

std::vector<MessageRow> messagesWhere(const sqlite::Connection& connection, const std::string& where, std::int64_t value) {
    auto query = connection.prepare(kMessageColumns + " WHERE " + where + " ORDER BY id");
    query.bind(1, value);
    std::vector<MessageRow> rows;
    while (query.step()) rows.push_back(messageOf(query));
    return rows;
}

}  // namespace

std::optional<Message> Message::parse(const std::optional<std::string>& role, std::string_view text) {
    json::Document doc;
    if (!doc.parse(text) || !doc.root().isObject()) return std::nullopt;
    const auto obj = doc.root();
    Message message;
    const bool noKind = !obj["kind"].isString();
    if (role == "user" && noKind) {
        message.kind = Kind::User;
        return message;
    }
    if (role != "assistant" || !noKind) return message;
    const auto usage = obj["usage"];
    if (!usage.isObject()) {
        message.kind = Kind::Pending;
        return message;
    }
    message.kind = Kind::Step;
    message.counts = {usage["input_tokens"].count(), usage["output_tokens"].count(), usage["cache_read"].count(), usage["cache_write"].count()};
    if (const auto r = usage["request_duration_ms"].truncated(); r && *r > 0) message.requestMs = r;
    if (const auto d = usage["decode_duration_ms"].truncated(); d && *d >= 0) message.decodeMs = d;
    const auto tools = obj["tool_calls"];
    if (!tools.isArray()) return message;
    message.hasTools = tools.size() > 0;
    for (const auto& element : tools.elements()) {
        if (!element.isObject()) continue;
        ToolCall call;
        if (const auto id = element["tool_call_id"]; id.isString()) call.id = id.string();
        if (const auto name = element["tool_name"]; name.isString()) call.name = name.string();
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
    return message;
}

Database Database::open(const std::string& path) {
    if (!isDatabaseFile(path)) throw sqlite::Error(SQLITE_CANTOPEN, "no MiniMax Code database");
    bool immutable = false;
    auto connection = std::make_unique<sqlite::Connection>(sqlite::openReadOnly(path, immutable));
    if (!hasAll(columnsOf(*connection, "local_runtime_sessions"),
                {"session_id", "parent_session_id", "workspace_dir", "extra_data_json", "updated_at_ms"}) ||
        !hasAll(columnsOf(*connection, "local_runtime_message_rows"), {"id", "session_id", "msg_id", "role", "turn_id", "created_at_ms", "data_json"}) ||
        !hasAll(columnsOf(*connection, "local_runtime_token_usage"),
                {"id", "session_id", "turn_id", "model", "ts", "input_tokens", "output_tokens", "cache_read_tokens", "cache_write_tokens"})) {
        throw UnsupportedSchema();
    }
    const bool ingress = hasAll(columnsOf(*connection, "local_runtime_turn_ingress"), {"turn_id", "session_id", "status", "completed_at_ms"});
    return Database(std::move(connection), path, ingress);
}

std::vector<SessionRow> Database::sessions() const {
    std::vector<SessionRow> out;
    auto query = connection_->prepare(kSessionColumns);
    while (query.step()) {
        if (query.columnType(0) == SQLITE_TEXT) out.push_back(sessionOf(query));
    }
    return out;
}

std::vector<SessionRow> Database::sessions(const std::set<std::string>& ids) const {
    std::vector<SessionRow> out;
    auto query = connection_->prepare(kSessionColumns + " WHERE session_id = ?");
    for (const auto& id : ids) {
        query.bind(1, std::string_view(id));
        while (query.step()) {
            if (query.columnType(0) == SQLITE_TEXT && query.getText(0) == id) out.push_back(sessionOf(query));
        }
        query.reset();
    }
    return out;
}

void Database::addOwners(Owners& owners) const {
    auto query = connection_->prepare("SELECT msg_id, session_id FROM local_runtime_message_rows ORDER BY id");
    while (query.step()) {
        if (query.columnType(0) == SQLITE_TEXT && query.columnType(1) == SQLITE_TEXT) owners.add(query.getText(0), query.getText(1));
    }
}

std::vector<MessageRow> Database::messagesOf(const std::string& session) const {
    auto query = connection_->prepare(kMessageColumns + " WHERE session_id = ? ORDER BY id");
    query.bind(1, std::string_view(session));
    std::vector<MessageRow> rows;
    while (query.step()) {
        // `=` also matches a number stored as text; only the session's own text id is its row.
        if (query.columnType(1) == SQLITE_TEXT && query.getText(1) == session) rows.push_back(messageOf(query));
    }
    return rows;
}

std::vector<MessageRow> Database::messagesAfter(std::int64_t id) const { return messagesWhere(*connection_, "id > ?", id); }

std::vector<MessageRow> Database::messagesIn(const std::vector<std::int64_t>& ids) const {
    std::vector<MessageRow> rows;
    auto query = connection_->prepare(kMessageColumns + " WHERE id = ?");
    for (const auto id : ids) {
        query.bind(1, id);
        while (query.step()) rows.push_back(messageOf(query));
        query.reset();
    }
    std::sort(rows.begin(), rows.end(), [](const MessageRow& a, const MessageRow& b) { return a.id < b.id; });
    return rows;
}

std::vector<TokenRow> Database::tokensOf(const std::set<std::string>& sessions) const {
    std::vector<TokenRow> rows;
    if (sessions.empty()) return rows;
    auto query = connection_->prepare(kTokenColumns + " ORDER BY id");
    while (query.step()) {
        if (const auto session = textOf(query, 1); session && sessions.contains(*session)) rows.push_back(tokenRowOf(query));
    }
    return rows;
}

std::vector<TokenRow> Database::tokensAfter(std::int64_t id) const {
    auto query = connection_->prepare(kTokenColumns + " WHERE id > ? ORDER BY id");
    query.bind(1, id);
    std::vector<TokenRow> rows;
    while (query.step()) rows.push_back(tokenRowOf(query));
    return rows;
}

std::vector<IngressRow> Database::ingressOf(const std::set<std::string>& sessions) const {
    std::vector<IngressRow> rows;
    if (!ingress_ || sessions.empty()) return rows;
    auto query = connection_->prepare("SELECT turn_id, session_id, status, completed_at_ms FROM local_runtime_turn_ingress");
    while (query.step()) {
        auto session = textOf(query, 1);
        if (!session || !sessions.contains(*session)) continue;
        rows.push_back({textOf(query, 0), std::move(session), textOf(query, 2), msOf(query, 3)});
    }
    return rows;
}

std::map<std::string, std::string> Database::turnStatus(const std::set<std::string>& turns) const {
    std::map<std::string, std::string> out;
    if (!ingress_ || turns.empty()) return out;
    auto query = connection_->prepare("SELECT turn_id, status FROM local_runtime_turn_ingress WHERE turn_id = ?");
    for (const auto& turn : turns) {
        query.bind(1, std::string_view(turn));
        while (query.step()) {
            if (query.columnType(0) != SQLITE_TEXT || query.getText(0) != turn || query.columnType(1) == SQLITE_NULL) continue;
            // A status that is no text is no longer `accepted`.
            out[turn] = textOf(query, 1).value_or("");
        }
        query.reset();
    }
    return out;
}

std::int64_t Database::maxMessageId() const { return connection_->scalarInt64("SELECT coalesce(max(id), 0) FROM local_runtime_message_rows"); }

std::int64_t Database::maxTokenId() const { return connection_->scalarInt64("SELECT coalesce(max(id), 0) FROM local_runtime_token_usage"); }

std::map<std::string, SessionStats> Database::stats() const {
    std::map<std::string, SessionStats> out;
    auto messages = connection_->prepare("SELECT session_id, count(*), max(id) FROM local_runtime_message_rows GROUP BY session_id");
    while (messages.step()) {
        if (auto id = textOf(messages, 0)) {
            auto& stats = out[std::move(*id)];
            stats.messages += messages.getInt64(1);
            stats.maxMessageId = std::max(stats.maxMessageId, messages.getInt64(2));
        }
    }
    auto tokens = connection_->prepare("SELECT session_id, count(*), max(id) FROM local_runtime_token_usage GROUP BY session_id");
    while (tokens.step()) {
        if (auto id = textOf(tokens, 0)) {
            auto& stats = out[std::move(*id)];
            stats.tokens += tokens.getInt64(1);
            stats.maxTokenId = std::max(stats.maxTokenId, tokens.getInt64(2));
        }
    }
    return out;
}

}  // namespace agentspeed::minimax
