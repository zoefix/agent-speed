#pragma once

#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <initializer_list>
#include <optional>
#include <string>
#include <variant>

#include "agentspeed/pricing.hpp"
#include "agentspeed/sqlite.hpp"
#include "devin_test_support.hpp"

// Alma chat databases for the Alma tests (METRICS 4.25), written the way Alma writes them.
namespace alma_test {

namespace fs = std::filesystem;
using devin_test::TempDir;

// `2026-12-29T09:00:00.000Z`, as every time of the database.
inline std::string iso(std::int64_t ms) {
    const agentspeed::pricing::UtcDay day(ms);
    char clock[64];
    std::snprintf(clock, sizeof clock, "T%02d:%02d:%02d.%03dZ", static_cast<int>(day.msOfDay / 3'600'000), static_cast<int>(day.msOfDay / 60'000 % 60),
                  static_cast<int>(day.msOfDay / 1000 % 60), static_cast<int>(day.msOfDay % 1000));
    return day.label() + clock;
}

class ChatDatabase {
public:
    // `wal`: kept in WAL mode and never checkpointed, as Alma keeps it while it runs.
    explicit ChatDatabase(std::string path, bool wal = true) : path_(std::move(path)) {
        fs::create_directories(fs::path(path_).parent_path());
        connection_.emplace(agentspeed::sqlite::Connection::open(path_, agentspeed::sqlite::OpenMode::ReadWrite));
        if (wal) connection_->execute("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        const std::string counts =
            "input_tokens INTEGER NOT NULL DEFAULT 0, output_tokens INTEGER NOT NULL DEFAULT 0, cached_input_tokens INTEGER NOT NULL DEFAULT 0, "
            "cache_write_input_tokens INTEGER NOT NULL DEFAULT 0, reasoning_tokens INTEGER NOT NULL DEFAULT 0, ";
        connection_->execute(
            "CREATE TABLE agent_op_traces (id TEXT PRIMARY KEY, message_id TEXT NOT NULL, thread_id TEXT NOT NULL, "
            "surface TEXT NOT NULL DEFAULT 'chat', model TEXT, provider_id TEXT, status TEXT NOT NULL DEFAULT 'running', "
            "step_count INTEGER NOT NULL DEFAULT 0, " + counts + "started_at TEXT NOT NULL, ended_at TEXT, updated_at TEXT NOT NULL);"
            "CREATE TABLE agent_op_trace_steps (id TEXT PRIMARY KEY, op_id TEXT NOT NULL, step_type TEXT NOT NULL, " + counts +
            "duration_ms INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);"
            "CREATE TABLE aux_usage_records (id TEXT PRIMARY KEY, purpose TEXT NOT NULL, model TEXT, thread_id TEXT, " + counts +
            "timestamp TEXT NOT NULL);"
            "CREATE TABLE usage_records (id TEXT PRIMARY KEY, message_id TEXT NOT NULL, thread_id TEXT NOT NULL, model TEXT, " + counts +
            "timestamp TEXT NOT NULL, created_at TEXT NOT NULL);"
            "CREATE TABLE providers (id TEXT PRIMARY KEY, type TEXT NOT NULL, api_key TEXT NOT NULL);"
            "CREATE TABLE workspaces (id TEXT PRIMARY KEY, path TEXT NOT NULL, is_temporary INTEGER NOT NULL DEFAULT 0);"
            "CREATE TABLE chat_threads (id TEXT PRIMARY KEY, title TEXT NOT NULL, metadata TEXT, workspace_id TEXT);"
            "INSERT INTO providers VALUES ('p1', 'anthropic', '(never read)'), ('p2', 'acp', '(never read)');"
            "INSERT INTO workspaces(id, path) VALUES ('w1', '/w/atlas');");
    }

    const std::string& path() const { return path_; }
    void close() { connection_.reset(); }
    void execute(const std::string& sql) { connection_->execute(sql); }

    void thread(const std::string& id, const std::string& metadata = "{}") {
        run("INSERT INTO chat_threads VALUES (?1, '(never read)', ?2, 'w1')", {id, metadata});
    }

    void op(const std::string& message, const std::string& threadId, std::int64_t ms, const std::string& surface = "chat",
            const std::string& model = "p1:claude-opus-5-6", const std::string& provider = "p1") {
        run("INSERT INTO agent_op_traces(id, message_id, thread_id, surface, model, provider_id, started_at, updated_at) "
            "VALUES ('op_' || ?1, ?1, ?2, ?3, ?4, ?5, ?6, ?6)",
            {message, threadId, surface, model, provider, iso(ms)});
    }

    // A finished request, added to its op's running totals.
    void step(const std::string& message, std::int64_t number, std::int64_t ms, const std::string& type = "call_llm", std::int64_t input = 1000,
              std::int64_t output = 100, std::int64_t duration = 2000) {
        run("INSERT INTO agent_op_trace_steps(id, op_id, step_type, input_tokens, output_tokens, duration_ms, created_at) "
            "VALUES ('op_' || ?1 || '__' || ?2, 'op_' || ?1, ?3, ?4, ?5, ?6, ?7)",
            {message, number, type, input, output, duration, iso(ms)});
        run("UPDATE agent_op_traces SET step_count = step_count + 1, input_tokens = input_tokens + ?2, output_tokens = output_tokens + ?3, "
            "updated_at = ?4 WHERE id = 'op_' || ?1",
            {message, input, output, iso(ms)});
    }

    void end(const std::string& message, const std::string& status, std::int64_t ms) {
        run("UPDATE agent_op_traces SET status = ?2, ended_at = ?3, updated_at = ?3 WHERE id = 'op_' || ?1", {message, status, iso(ms)});
    }

    void usage(const std::string& message, const std::string& threadId, std::int64_t ms, std::int64_t input, std::int64_t output) {
        run("INSERT INTO usage_records(id, message_id, thread_id, model, input_tokens, output_tokens, timestamp, created_at) "
            "VALUES ('usage_' || ?1, ?1, ?2, 'p1:claude-opus-5-6', ?3, ?4, ?5, ?5)",
            {message, threadId, input, output, iso(ms)});
    }

    void aux(const std::string& id, std::int64_t ms, std::int64_t input, std::int64_t output, const std::string& purpose = "tool",
             const std::string& threadId = "") {
        run("INSERT INTO aux_usage_records(id, purpose, model, thread_id, input_tokens, output_tokens, timestamp) "
            "VALUES (?1, ?2, 'p1:claude-haiku-5-5', nullif(?3, ''), ?4, ?5, ?6)",
            {id, purpose, threadId, input, output, iso(ms)});
    }

private:
    using Value = std::variant<std::string, std::int64_t>;
    void run(const std::string& sql, std::initializer_list<Value> values) {
        auto statement = connection_->prepare(sql);
        int index = 0;
        for (const auto& value : values) {
            ++index;
            if (const auto* text = std::get_if<std::string>(&value)) {
                statement.bind(index, std::string_view(*text));
            } else {
                statement.bind(index, std::get<std::int64_t>(value));
            }
        }
        statement.step();
    }

    std::string path_;
    std::optional<agentspeed::sqlite::Connection> connection_;
};

}  // namespace alma_test
