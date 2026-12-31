#include <sqlite3.h>

#include <algorithm>
#include <cmath>
#include <initializer_list>
#include <limits>

#include "agentspeed/alma.hpp"
#include "agentspeed/json.hpp"
#include "agentspeed/pricing.hpp"
#include "agentspeed/rfc3339.hpp"
#include "agentspeed/text.hpp"

// METRICS 4.25 Opening and rows: Alma's trace and usage tables, read in one short transaction at a time.
namespace agentspeed::alma {

namespace {

constexpr std::int64_t kTokenCap = TokenCounts::kMax;

using Columns = std::set<std::string, std::less<>>;

const std::string kCounts = "r.input_tokens, r.output_tokens, r.cached_input_tokens, r.cache_write_input_tokens, r.reasoning_tokens";
const std::string kOpColumns = "SELECT r.rowid, r.id, r.thread_id, r.surface, r.model, r.provider_id, r.status, r.step_count, " + kCounts +
                               ", r.started_at, r.ended_at, r.updated_at";
const std::string kStepColumns = "SELECT r.rowid, r.id, r.op_id, r.step_type, " + kCounts + ", r.duration_ms, r.created_at";
const std::string kAuxColumns = "SELECT r.rowid, r.id, r.purpose, r.thread_id, r.model, " + kCounts + ", r.timestamp";
const std::string kUsageColumns = "SELECT r.rowid, r.id, NULL, r.thread_id, r.model, " + kCounts + ", r.timestamp, r.created_at";
// The requests of a usage row whose message has an op are the op's steps.
const std::string kWithoutOp = "NOT EXISTS (SELECT 1 FROM agent_op_traces o WHERE o.id = 'op_' || r.message_id)";

const char* nameOf(Table table) {
    switch (table) {
        case Table::Ops: return "agent_op_traces";
        case Table::Steps: return "agent_op_trace_steps";
        case Table::Aux: return "aux_usage_records";
        case Table::Usage: return "usage_records";
    }
    return "";
}

const char* timeColumnOf(Table table) {
    switch (table) {
        case Table::Ops: return "started_at";
        case Table::Steps: return "created_at";
        case Table::Aux:
        case Table::Usage: return "timestamp";
    }
    return "";
}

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

bool hasCounts(const Columns& columns) {
    return hasAll(columns, {"input_tokens", "output_tokens", "cached_input_tokens", "cache_write_input_tokens", "reasoning_tokens"});
}

std::optional<std::string> textOf(const sqlite::Statement& query, int column) {
    return query.columnType(column) == SQLITE_TEXT ? query.getString(column) : std::nullopt;
}

// Text that is not blank, as written.
std::optional<std::string> namedOf(const sqlite::Statement& query, int column) {
    auto value = textOf(query, column);
    return value && text::hasVisibleText(*value) ? value : std::nullopt;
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

Counts countsOf(const sqlite::Statement& query, int first) {
    return {tokenOf(query, first), tokenOf(query, first + 1), tokenOf(query, first + 2), tokenOf(query, first + 3), tokenOf(query, first + 4)};
}

// An integer or a finite real, truncated and saturated (METRICS 3.6).
std::optional<std::int64_t> millisecondsOf(const sqlite::Statement& query, int column) {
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

// A time as Unix ms; `date` gains its first ten characters, the UTC date Alma writes.
std::optional<std::int64_t> timeOf(const sqlite::Statement& query, int column, std::optional<std::string>* date = nullptr) {
    if (query.columnType(column) != SQLITE_TEXT) return std::nullopt;
    const auto written = query.getText(column);
    const auto ms = parseTimestamp(written);
    if (ms && date) *date = std::string(written.substr(0, 10));
    return ms;
}

// The selected rows of a table (`r`) in `rowid` order.
sqlite::Statement rowsQuery(const sqlite::Connection& connection, const std::string& columns, Table table, const Selection& selection,
                            const std::string& condition = {}) {
    std::string where;
    const auto require = [&where](const std::string& clause) { where += (where.empty() ? " WHERE " : " AND ") + clause; };
    if (!condition.empty()) require(condition);
    if (selection.kind == Selection::Kind::After) require("r.rowid > ?1");
    if (selection.kind == Selection::Kind::Since) require(std::string("r.") + timeColumnOf(table) + " >= ?1");
    auto query = connection.prepare(columns + " FROM " + nameOf(table) + " r" + where + " ORDER BY r.rowid");
    if (selection.kind == Selection::Kind::After) query.bind(1, selection.rowid);
    if (selection.kind == Selection::Kind::Since) query.bind(1, std::string_view(selection.date));
    return query;
}

void addOps(sqlite::Statement& query, std::vector<Op>& out) {
    while (query.step()) {
        auto id = textOf(query, 1);
        if (!id) continue;
        Op op;
        op.rowid = query.getInt64(0);
        op.id = std::move(*id);
        op.thread = namedOf(query, 2);
        op.isSubagent = textOf(query, 3) == "subagent";
        op.model = textOf(query, 4);
        op.providerId = textOf(query, 5);
        op.isRunning = textOf(query, 6) == "running";
        op.stepCount = tokenOf(query, 7);
        op.counts = countsOf(query, 8);
        op.startedMs = timeOf(query, 13, &op.date);
        op.endedMs = timeOf(query, 14);
        if (!op.endedMs) op.endedMs = timeOf(query, 15);
        out.push_back(std::move(op));
    }
}

std::vector<Step> stepsIn(sqlite::Statement query) {
    std::vector<Step> out;
    while (query.step()) {
        auto id = textOf(query, 1), op = textOf(query, 2);
        if (!id || !op) continue;
        Step step;
        step.rowid = query.getInt64(0);
        step.id = std::move(*id);
        step.op = std::move(*op);
        step.type = textOf(query, 3);
        step.counts = countsOf(query, 4);
        step.durationMs = millisecondsOf(query, 9);
        step.createdMs = timeOf(query, 10);
        out.push_back(std::move(step));
    }
    return out;
}

// `side.parent` of a thread's metadata, when it is a string that is not blank.
std::optional<std::string> sideParentOf(std::string_view metadata) {
    json::Document doc;
    if (!doc.parse(metadata)) return std::nullopt;
    auto parent = doc.root()["side"]["parent"].string();
    return parent && text::hasVisibleText(*parent) ? parent : std::nullopt;
}

}  // namespace

Database Database::open(const std::string& path) {
    if (!isDatabaseFile(path)) throw sqlite::Error(SQLITE_CANTOPEN, "no Alma database");
    bool immutable = false;
    auto connection = std::make_unique<sqlite::Connection>(sqlite::openReadOnly(path, immutable));
    const auto ops = columnsOf(*connection, nameOf(Table::Ops)), steps = columnsOf(*connection, nameOf(Table::Steps));
    if (!hasCounts(ops) || !hasCounts(steps) || !hasAll(steps, {"id", "op_id", "step_type", "duration_ms", "created_at"}) ||
        !hasAll(ops, {"id", "message_id", "thread_id", "surface", "model", "provider_id", "status", "step_count", "started_at", "ended_at", "updated_at"})) {
        throw UnsupportedSchema();
    }
    const auto aux = columnsOf(*connection, nameOf(Table::Aux)), usage = columnsOf(*connection, nameOf(Table::Usage));
    const auto workspaces = columnsOf(*connection, "workspaces");
    Present present;
    present.aux = hasCounts(aux) && hasAll(aux, {"id", "purpose", "model", "thread_id", "timestamp"});
    present.usage = hasCounts(usage) && hasAll(usage, {"id", "message_id", "thread_id", "model", "timestamp", "created_at"});
    present.providers = hasAll(columnsOf(*connection, "providers"), {"id", "type"});
    present.threads = hasAll(columnsOf(*connection, "chat_threads"), {"id", "workspace_id", "metadata"});
    present.workspaces = hasAll(workspaces, {"id", "path", "is_temporary"});
    present.sessionFolders = workspaces.contains("is_session");
    return Database(std::move(connection), path, present);
}

bool Database::has(Table table) const {
    switch (table) {
        case Table::Ops:
        case Table::Steps: return true;
        case Table::Aux: return present_.aux;
        case Table::Usage: return present_.usage;
    }
    return false;
}

std::vector<Op> Database::ops(const Selection& selection) const {
    std::vector<Op> out;
    auto query = rowsQuery(*connection_, kOpColumns, Table::Ops, selection);
    addOps(query, out);
    return out;
}

std::vector<Op> Database::opsOf(const std::set<std::string>& ids) const {
    std::vector<Op> out;
    if (ids.empty()) return out;
    auto query = connection_->prepare(kOpColumns + " FROM agent_op_traces r WHERE r.id = ?1");
    for (const auto& id : ids) {
        query.bind(1, std::string_view(id));
        addOps(query, out);
        query.reset();
    }
    std::sort(out.begin(), out.end(), [](const Op& a, const Op& b) { return a.rowid < b.rowid; });
    return out;
}

std::vector<Step> Database::steps(const Selection& selection) const {
    return stepsIn(rowsQuery(*connection_, kStepColumns, Table::Steps, selection));
}

std::vector<Step> Database::stepsOf(const std::string& op) const {
    auto query = connection_->prepare(kStepColumns + " FROM agent_op_trace_steps r WHERE r.op_id = ?1 ORDER BY r.rowid");
    query.bind(1, std::string_view(op));
    return stepsIn(std::move(query));
}

std::vector<UsageRow> Database::auxRows(const Selection& selection, const std::set<std::string>* dates) const {
    if (!has(Table::Aux)) return {};
    return rowsOf(rowsQuery(*connection_, kAuxColumns, Table::Aux, selection), false, dates);
}

std::vector<UsageRow> Database::usageRows(const Selection& selection, const std::set<std::string>* dates) const {
    if (!has(Table::Usage)) return {};
    return rowsOf(rowsQuery(*connection_, kUsageColumns, Table::Usage, selection, kWithoutOp), true, dates);
}

std::vector<UsageRow> Database::rowsOf(sqlite::Statement query, bool isReply, const std::set<std::string>* dates) const {
    std::vector<UsageRow> out;
    while (query.step()) {
        auto id = textOf(query, 1);
        const auto purpose = isReply ? std::optional<std::string>("turn") : textOf(query, 2);
        // The total of a sub-agent's run, whose requests are steps.
        if (!id || purpose == "subagent") continue;
        UsageRow row;
        row.timeMs = timeOf(query, 10, &row.date);
        if (dates && !(row.date && dates->contains(*row.date))) continue;
        row.rowid = query.getInt64(0);
        row.id = std::move(*id);
        row.thread = namedOf(query, 3);
        row.model = textOf(query, 4);
        row.counts = countsOf(query, 5);
        if (purpose == "turn" && row.timeMs) row.counts = untraced(row.counts, row.thread, std::string(query.getText(10)), isReply);
        if (isReply) row.writtenMs = timeOf(query, 11);
        out.push_back(std::move(row));
    }
    return out;
}

// The part of a turn total that no step holds (METRICS 4.25 Turn totals): against the thread's op that started last, at
// or before the total.
Counts Database::untraced(const Counts& total, const std::optional<std::string>& thread, const std::string& timestamp, bool isReply) const {
    if (!thread) return total;
    auto last = connection_->prepare("SELECT r.message_id, " + kCounts +
                                     " FROM agent_op_traces r WHERE r.thread_id = ?1 AND r.surface <> 'subagent' AND r.started_at <= ?2 "
                                     "ORDER BY r.started_at DESC, r.rowid DESC LIMIT 1");
    last.bind(1, std::string_view(*thread)).bind(2, std::string_view(timestamp));
    if (!last.step()) return total;
    if (const auto message = isReply ? textOf(last, 0) : std::nullopt) {
        // The op is another turn's: its own reply has a usage row.
        auto reply = connection_->prepare("SELECT 1 FROM usage_records WHERE message_id = ?1 LIMIT 1");
        reply.bind(1, std::string_view(*message));
        if (reply.step()) return total;
    }
    if (const auto rest = total.minus(countsOf(last, 1))) return *rest;
    return isReply ? total : Counts{};
}

Providers Database::providers() const {
    Providers out;
    if (!present_.providers) return out;
    auto query = connection_->prepare("SELECT id, type FROM providers");
    while (query.step()) {
        auto id = textOf(query, 0), type = textOf(query, 1);
        if (id && type) out.types.insert_or_assign(std::move(*id), std::move(*type));
    }
    return out;
}

std::map<std::string, Thread> Database::threads(const std::set<std::string>& ids) const {
    std::map<std::string, Thread> out;
    if (!present_.threads || ids.empty()) return out;
    // Folders Alma makes for one chat are no project.
    std::string folder = "NULL";
    if (present_.workspaces) {
        folder = "(SELECT w.path FROM workspaces w WHERE w.id = t.workspace_id AND coalesce(w.is_temporary, 0) = 0";
        if (present_.sessionFolders) folder += " AND coalesce(w.is_session, 0) = 0";
        folder += ")";
    }
    auto query = connection_->prepare("SELECT " + folder + ", CASE WHEN typeof(t.metadata) = 'text' AND length(CAST(t.metadata AS BLOB)) <= " +
                                      std::to_string(kMaxMetadataBytes) + " THEN t.metadata END FROM chat_threads t WHERE t.id = ?1");
    for (const auto& id : ids) {
        query.bind(1, std::string_view(id));
        if (query.step()) {
            auto& thread = out[id];
            thread.folder = namedOf(query, 0);
            if (query.columnType(1) == SQLITE_TEXT) thread.sideParent = sideParentOf(query.getText(1));
        }
        query.reset();
    }
    return out;
}

Position Database::newest(Table table) const {
    if (!has(table)) return {};
    auto query = connection_->prepare(std::string("SELECT rowid, id FROM ") + nameOf(table) + " ORDER BY rowid DESC LIMIT 1");
    if (!query.step()) return {};
    return {query.getInt64(0), textOf(query, 1)};
}

bool Database::holds(Table table, const Position& position) const {
    if (position.rowid == 0) return true;
    if (!has(table)) return false;
    auto query = connection_->prepare(std::string("SELECT id FROM ") + nameOf(table) + " WHERE rowid = ?1");
    query.bind(1, position.rowid);
    return query.step() && textOf(query, 0) == position.id;
}

std::map<std::string, DateStats> Database::dateStats() const {
    std::map<std::string, DateStats> out;
    const auto each = [&](const std::string& sql, auto note) {
        auto query = connection_->prepare(sql);
        while (query.step()) {
            const auto date = textOf(query, 0);
            if (date && pricing::UtcDay::isDateText(*date)) note(out[*date], query);
        }
    };
    each("SELECT substr(started_at, 1, 10), count(*), total(step_count) FROM agent_op_traces GROUP BY 1", [](DateStats& day, const auto& row) {
        day.ops = row.getInt64(1);
        day.stepCount = row.getInt64(2);
    });
    each("SELECT substr(o.started_at, 1, 10), count(*) FROM agent_op_trace_steps s JOIN agent_op_traces o ON o.id = s.op_id GROUP BY 1",
         [](DateStats& day, const auto& row) { day.steps = row.getInt64(1); });
    if (has(Table::Aux)) {
        each("SELECT substr(timestamp, 1, 10), count(*) FROM aux_usage_records GROUP BY 1",
             [](DateStats& day, const auto& row) { day.aux = row.getInt64(1); });
    }
    if (has(Table::Usage)) {
        each("SELECT substr(r.timestamp, 1, 10), count(*) FROM usage_records r WHERE " + kWithoutOp + " GROUP BY 1",
             [](DateStats& day, const auto& row) { day.usage = row.getInt64(1); });
    }
    return out;
}

}  // namespace agentspeed::alma
