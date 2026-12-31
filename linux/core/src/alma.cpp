#include "agentspeed/alma.hpp"

#include <sqlite3.h>
#include <sys/stat.h>

#include <algorithm>
#include <chrono>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/path_text.hpp"
#include "agentspeed/rfc3339.hpp"

namespace agentspeed::alma {

namespace {

// A trace header changes in place. Only the three append streams have rowid watermarks.
constexpr auto kEvents = R"sql(
WITH cutoff AS (SELECT coalesce(strftime('%Y-%m-%dT%H:%M:%fZ', ?1/1000.0, 'unixepoch'), '') AS stamp),
acp AS (SELECT lower(id) AS id FROM providers WHERE lower(type)='acp'
        UNION SELECT lower(name) FROM providers WHERE lower(type)='acp' AND name<>''),
events(kind, cursor, id, thread, model, provider, stamp, duration, input, output, cached, written, reasoning) AS (
    SELECT 'step', s.rowid, s.id, t.thread_id, t.model, t.provider_id, s.created_at,
           CASE WHEN s.step_type='call_llm' AND s.tool_call_count=0 THEN s.duration_ms END,
           s.input_tokens, s.output_tokens, s.cached_input_tokens, s.cache_write_input_tokens, s.reasoning_tokens
    FROM agent_op_trace_steps s JOIN agent_op_traces t ON t.id=s.op_id
    WHERE s.rowid>?2 AND s.created_at >= (SELECT stamp FROM cutoff)
    UNION ALL
    SELECT CASE WHEN status='running' THEN 'running' ELSE 'trace' END, 0, id, thread_id, model, provider_id,
           CASE WHEN status='running' THEN updated_at ELSE ended_at END, NULL,
           CASE WHEN status<>'running' AND NOT EXISTS (SELECT 1 FROM agent_op_trace_steps WHERE op_id=t.id)
                THEN input_tokens END, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
    FROM agent_op_traces t WHERE status='running' OR ended_at >= (SELECT stamp FROM cutoff)
    UNION ALL
    SELECT 'usage', u.rowid, id, thread_id, model, provider_id, timestamp, NULL,
           input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
    FROM usage_records u WHERE u.rowid>?3 AND timestamp >= (SELECT stamp FROM cutoff)
      AND NOT EXISTS (SELECT 1 FROM agent_op_traces WHERE message_id=u.message_id)
    UNION ALL
    SELECT 'aux', rowid, id, thread_id, model, provider_id, timestamp, NULL,
           input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
    FROM aux_usage_records WHERE rowid>?4 AND timestamp >= (SELECT stamp FROM cutoff)
      AND purpose NOT IN ('subagent','turn')
),
candidates AS (
    SELECT *, lower(trim(coalesce(provider,''))) AS p, lower(trim(coalesce(model,''))) AS m FROM events
)
SELECT kind, cursor, e.id, coalesce(nullif(thread,''),'@aux'), e.model, stamp, duration, input, output, cached, written, reasoning,
       w.path, nullif(c.parent_thread_id,'')
FROM candidates e LEFT JOIN chat_threads c ON c.id=e.thread LEFT JOIN workspaces w ON w.id=c.workspace_id
WHERE p NOT IN (SELECT id FROM acp WHERE id IS NOT NULL)
  AND substr(m,1,instr(m||':',':')-1) NOT IN (SELECT id FROM acp WHERE id IS NOT NULL)
  AND ':'||p||':'||m||':' NOT LIKE '%-acp:%'
  AND ':'||p||':'||m||':' NOT LIKE '%:acp-%'
  AND ':'||p||':'||m||':' NOT LIKE '%:acp:%'
ORDER BY stamp, kind='running', kind, e.id
)sql";

std::optional<std::string> modelOf(std::string_view raw) {
    if (const auto colon = raw.rfind(':'); colon != std::string_view::npos) raw.remove_prefix(colon + 1);
    constexpr auto spaces = " \t\n\r";
    const auto first = raw.find_first_not_of(spaces);
    if (first == std::string_view::npos) return std::nullopt;
    return std::string(raw.substr(first, raw.find_last_not_of(spaces) - first + 1));
}

}  // namespace

std::string databasePath(const std::string& root) {
    return root.ends_with("/chat_threads.db") ? root : fsx::join(root, "chat_threads.db");
}

std::vector<Row> read(const std::string& path, std::int64_t sinceMs, Cursor* cursor) {
    if (fsx::isRegularFile(path + "-wal") && !fsx::isRegularFile(path + "-shm")) {
        throw sqlite::Error(SQLITE_BUSY, "Alma WAL index not ready");
    }
    bool immutable = false;
    auto db = sqlite::openReadOnly(path, immutable);
    auto rows = [&] {
        try {
            return db.prepare(kEvents);
        } catch (const sqlite::Error& error) {
            if (error.primaryCode() == SQLITE_ERROR) throw UnsupportedSchema();
            throw;
        }
    }();
    Cursor next = cursor ? *cursor : Cursor{};
    rows.bind(1, sinceMs).bind(2, next.step).bind(3, next.usage).bind(4, next.aux);
    std::vector<Row> result;
    while (rows.step()) {
        const auto kind = rows.getText(0);
        const auto index = rows.getInt64(1);
        if (kind == "step") next.step = std::max(next.step, index);
        if (kind == "usage") next.usage = std::max(next.usage, index);
        if (kind == "aux") next.aux = std::max(next.aux, index);
        const auto id = rows.getText(2);
        const auto session = rows.getText(3);
        const auto end = parseTimestamp(rows.getText(5));
        if (!end || id.empty() || session.empty()) continue;
        Row row;
        row.sessionId = session;
        row.parentId = rows.getString(13);
        row.directory = rows.getString(12);
        row.model = modelOf(rows.getText(4));
        row.timeMs = *end;
        row.running = kind == "running";
        const auto count = [&](int col) -> std::int64_t {
            const auto type = rows.columnType(col);
            if (type != SQLITE_INTEGER && type != SQLITE_FLOAT) return 0;
            return std::clamp<std::int64_t>(rows.getInt64(col), 0, TokenCounts::kMax);
        };
        const auto input = count(7), output = count(8), cached = std::min(input, count(9));
        if (!row.running && input + output > 0 &&
            (kind != "trace" || (!rows.isNull(7) && next.totals.emplace(id).second))) {
            ParsedResponse call;
            call.key = "alma:" + std::string(kind) + ":" + std::string(id);
            call.source = SourceKind::Alma;
            call.agentId = path + "#" + row.sessionId;
            call.model = row.model;
            const auto duration = rows.columnType(6) == SQLITE_INTEGER ? rows.getInt64(6) : 0;
            if (duration > 0 && duration <= 900'000) call.startMs = *end - duration;
            call.endMs = *end;
            call.tokens = {input, cached, std::min(input - cached, count(10)), output, std::min(output, count(11))};
            row.response = std::move(call);
        }
        result.push_back(std::move(row));
    }
    if (cursor) *cursor = std::move(next);
    return result;
}

std::string Source::databasePath() const { return alma::databasePath(root_); }

bool Source::available() const {
    struct stat st {};
    const auto path = databasePath();
    return !path.empty() && ::stat(path.c_str(), &st) == 0 && S_ISREG(st.st_mode);
}

std::vector<Agent> Source::agents() const {
    std::vector<Agent> result;
    for (const auto& [id, agent] : agents_) result.push_back(agent);
    return result;
}

std::optional<std::string> Source::cwdOf(const std::string& id) const {
    const auto it = agents_.find(id);
    return it == agents_.end() ? std::nullopt : it->second.cwd;
}

std::optional<std::string> SourceSet::cwdOf(const std::string& id) const {
    for (const auto& source : sources_) {
        if (auto path = source->cwdOf(id)) return path;
    }
    return std::nullopt;
}

int Source::activeSessionCount(std::int64_t todayStartMs) const {
    return static_cast<int>(std::count_if(agents_.begin(), agents_.end(), [&](const auto& entry) {
        return entry.second.sessionId != "@aux" && entry.second.lastMs >= todayStartMs && !entry.second.parentSessionId;
    }));
}

bool Source::isWatchedPath(const std::string& path) const {
    const auto database = databasePath();
    return path == database || path == database + "-wal";
}

std::optional<Source::Identity> Source::identityOf(const std::string& path) {
    struct stat st {};
    if (::stat(path.c_str(), &st) != 0) return std::nullopt;
    return Identity{static_cast<std::int64_t>(st.st_dev), static_cast<std::int64_t>(st.st_ino)};
}

Update Source::seed(std::int64_t todayStartMs) {
    sinceMs_ = std::max<std::int64_t>(0, todayStartMs - kBacklogWindowMs);
    auto update = refresh(true);
    lastReadMs_.reset();
    return update;
}

Update Source::refresh(bool force) {
    Update update;
    const auto path = databasePath();
    const auto stamp = sqlite::stampOf(path);
    const auto identity = identityOf(path);
    const bool replaced = path != lastPath_ || (identity_ && identity && *identity_ != *identity);
    if (!stamp || replaced) {
        for (const auto& [id, agent] : agents_) update.removed.push_back(id);
        agents_.clear();
        cursor_ = {};
        stamp_.reset();
        lastReadMs_.reset();
        if (claims_) claims_->releaseAll(owner_);
    }
    lastPath_ = path;
    identity_ = identity;
    if (!stamp || (!force && stamp == stamp_)) return update;

    const auto now = clockMs ? clockMs()
                             : std::chrono::duration_cast<std::chrono::milliseconds>(
                                   std::chrono::steady_clock::now().time_since_epoch())
                                   .count();
    if (!force && lastReadMs_ && now - *lastReadMs_ < 500) return update;
    lastReadMs_ = now;
    try {
        const auto rows = read(path, sinceMs_, &cursor_);
        std::map<std::string, const Row*> latest;
        for (const auto& row : rows) {
            if (row.sessionId != "@aux" && !claim(row.sessionId)) continue;
            latest[row.sessionId] = &row;
            if (row.response && deduper_.tryClaim(row.response->key, row.response->agentId)) {
                update.responses.emplace_back(*row.response, true);
            }
        }
        for (const auto& [session, row] : latest) {
            Agent agent;
            agent.id = path + "#" + session;
            agent.sessionId = session;
            agent.parentSessionId = row->parentId;
            agent.cwd = row->directory;
            if (row->directory) agent.project = path_text::basename(*row->directory);
            agent.model = row->model;
            agent.phase = row->running ? Phase::Generating : Phase::Idle;
            if (row->running) agent.startMs = row->timeMs;
            agent.lastMs = row->timeMs;
            const auto known = agents_.find(agent.id);
            if (known != agents_.end() && (agent.lastMs < known->second.lastMs || agent == known->second)) continue;
            agents_[agent.id] = agent;
            update.agents.push_back(std::move(agent));
        }
        unsupported_ = false;
        unreadable_ = false;
        stamp_ = stamp;
    } catch (const UnsupportedSchema&) {
        unsupported_ = true;
        stamp_ = stamp;
    } catch (const sqlite::Error&) {
        unreadable_ = true;
    }
    return update;
}

static void merge(Update& into, Update other) {
    for (auto& response : other.responses) into.responses.push_back(std::move(response));
    for (auto& agent : other.agents) into.agents.push_back(std::move(agent));
    for (auto& id : other.removed) {
        const bool back = std::any_of(into.agents.begin(), into.agents.end(), [&](const Agent& a) { return a.id == id; });
        if (!back) into.removed.push_back(std::move(id));
    }
}

SourceSet::SourceSet(const std::vector<std::string>& roots, Deduper& deduper) : roots_(roots) {
    for (std::size_t i = 0; i < roots_.size(); ++i) {
        auto source = std::make_unique<Source>(roots_[i], deduper);
        source->setClaims(&claims_, static_cast<int>(i));
        sources_.push_back(std::move(source));
    }
}

bool SourceSet::available() const {
    return std::any_of(sources_.begin(), sources_.end(), [](const auto& s) { return s->available(); });
}

bool SourceSet::unsupported() const {
    return std::any_of(sources_.begin(), sources_.end(), [](const auto& s) { return s->unsupported(); });
}

std::string SourceSet::displayRoot() const {
    for (std::size_t i = 0; i < sources_.size(); ++i) {
        if (sources_[i]->available()) return roots_[i];
    }
    return roots_.empty() ? std::string() : roots_.front();
}

Update SourceSet::seed(std::int64_t todayStartMs) {
    Update update;
    for (auto& source : sources_) merge(update, source->seed(todayStartMs));
    return update;
}

Update SourceSet::refresh() {
    Update update;
    for (auto& source : sources_) merge(update, source->refresh());
    return update;
}

}  // namespace agentspeed::alma
