#pragma once

#include <filesystem>
#include <optional>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/sqlite.hpp"
#include "devin_test_support.hpp"

// MiniMax Code runtime databases for the MiniMax Code tests (METRICS 4.24), written with the tables of `mcode` (commit
// 83d6ef82, as spec/tools/minimax_fixtures.py writes them).
namespace minimax_test {

namespace fs = std::filesystem;
using devin_test::TempDir;

inline std::string usage(int input, int output, int read = 0, int write = 0, std::optional<int> requestMs = std::nullopt,
                         std::optional<int> decodeMs = std::nullopt) {
    std::string out = "{\"total_tokens\":" + std::to_string(input + output + read + write) + ",\"input_tokens\":" + std::to_string(input) +
                      ",\"output_tokens\":" + std::to_string(output);
    if (read) out += ",\"cache_read\":" + std::to_string(read);
    if (write) out += ",\"cache_write\":" + std::to_string(write);
    if (requestMs) out += ",\"request_duration_ms\":" + std::to_string(*requestMs);
    if (decodeMs) out += ",\"decode_duration_ms\":" + std::to_string(*decodeMs);
    return out + "}";
}

// One element of `tool_calls`.
inline std::string tool(const std::string& name, const std::string& id, int status = 2, const std::string& parent = "") {
    std::string out = "{\"tool_name\":\"" + name + "\",\"tool_call_id\":\"" + id + "\",\"tool_call_status\":" + std::to_string(status) +
                      ",\"tool_call_args\":\"{\\\"path\\\":\\\"src/app.ts\\\"}\",\"tool_call_result_data\":\"(never read)\"";
    if (!parent.empty()) out += ",\"parent_tool_call_id\":\"" + parent + "\"";
    return out + "}";
}

inline std::string step(const std::string& usageJson, const std::vector<std::string>& tools = {}) {
    std::string out = "{\"role\":\"assistant\",\"msg_content\":\"(never read)\",\"usage\":" + usageJson;
    if (!tools.empty()) {
        out += ",\"tool_calls\":[";
        for (std::size_t i = 0; i < tools.size(); ++i) out += (i ? "," : "") + tools[i];
        out += "]";
    }
    return out + "}";
}

// The snapshot of a step whose `run_code` runs: tool calls, no usage.
inline std::string pending(const std::vector<std::string>& tools) {
    std::string out = "{\"role\":\"assistant\",\"tool_calls\":[";
    for (std::size_t i = 0; i < tools.size(); ++i) out += (i ? "," : "") + tools[i];
    return out + "]}";
}

inline const std::string kUser = R"json({"role":"user","msg_type":1,"msg_content":"(never read)"})json";

class RuntimeDatabase {
public:
    // `wal`: kept in WAL mode, as the runtime keeps it while it runs.
    explicit RuntimeDatabase(std::string path, bool wal = true) : path_(std::move(path)) {
        fs::create_directories(fs::path(path_).parent_path());
        connection_.emplace(agentspeed::sqlite::Connection::open(path_, agentspeed::sqlite::OpenMode::ReadWrite));
        if (wal) connection_->execute("PRAGMA journal_mode=WAL");
        connection_->execute(
            "CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL, updated_at_ms INTEGER NOT NULL, "
            "agent_name TEXT, session_kind TEXT NOT NULL DEFAULT 'unknown', parent_session_id TEXT, workspace_dir TEXT, title TEXT, "
            "extra_data_json TEXT NOT NULL DEFAULT '{}');"
            "CREATE TABLE local_runtime_message_rows (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL, msg_id TEXT NOT NULL, "
            "role TEXT, turn_id TEXT, created_at_ms INTEGER NOT NULL, data_json TEXT NOT NULL, source TEXT, source_context_json TEXT, "
            "UNIQUE(session_id, msg_id));"
            "CREATE INDEX idx_local_runtime_message_rows_session_id ON local_runtime_message_rows(session_id, id);"
            "CREATE TABLE local_runtime_token_usage (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL, agent_name TEXT NOT NULL, "
            "framework_type TEXT NOT NULL, turn_id TEXT, model TEXT, ts INTEGER NOT NULL, input_tokens INTEGER NOT NULL, "
            "output_tokens INTEGER NOT NULL, reasoning_tokens INTEGER NOT NULL, cache_read_tokens INTEGER NOT NULL, "
            "cache_write_tokens INTEGER NOT NULL, cost_usd REAL, raw TEXT);"
            "CREATE TABLE local_runtime_turn_ingress (turn_id TEXT PRIMARY KEY, session_id TEXT NOT NULL, source TEXT NOT NULL, "
            "input_json TEXT NOT NULL, status TEXT NOT NULL CHECK (status IN ('accepted', 'completed', 'failed', 'aborted')), "
            "accepted_at_ms INTEGER NOT NULL, completed_at_ms INTEGER);");
    }

    const std::string& path() const { return path_; }
    void close() { connection_.reset(); }

    void session(const std::string& id, std::int64_t updated, const std::string& cwd = "/w/aurora", const std::string& parent = "",
                 const std::string& model = "minimax/MiniMax-M3") {
        auto insert = connection_->prepare(
            "INSERT OR REPLACE INTO local_runtime_sessions(session_id, record_json, updated_at_ms, parent_session_id, workspace_dir, "
            "title, extra_data_json) VALUES (?, '{}', ?, ?, ?, '(never read)', ?)");
        insert.bind(1, std::string_view(id)).bind(2, updated).bind(4, std::string_view(cwd));
        parent.empty() ? insert.bindNull(3) : insert.bind(3, std::string_view(parent));
        const auto extra = "{\"effectiveModel\":\"" + model + "\"}";
        insert.bind(5, std::string_view(extra));
        insert.step();
    }

    std::int64_t row(const std::string& session, const std::string& msg, const std::string& role, const std::string& turn, std::int64_t ms,
                     const std::string& data) {
        auto insert = connection_->prepare(
            "INSERT INTO local_runtime_message_rows(session_id, msg_id, role, turn_id, created_at_ms, data_json) VALUES (?, ?, ?, ?, ?, ?)");
        insert.bind(1, std::string_view(session)).bind(2, std::string_view(msg)).bind(4, std::string_view(turn)).bind(5, ms);
        insert.bind(6, std::string_view(data));
        role.empty() ? insert.bindNull(3) : insert.bind(3, std::string_view(role));
        insert.step();
        return connection_->scalarInt64("SELECT last_insert_rowid()");
    }

    // The runtime's upsert of a finished step over its snapshot row: same id, new time and data.
    void replace(std::int64_t id, std::int64_t ms, const std::string& data) {
        auto update = connection_->prepare("UPDATE local_runtime_message_rows SET created_at_ms = ?, data_json = ? WHERE id = ?");
        update.bind(1, ms).bind(2, std::string_view(data)).bind(3, id);
        update.step();
    }

    void token(const std::string& session, const std::string& turn, const std::string& model, std::int64_t ts, int input, int output,
               int read = 0, int write = 0) {
        auto insert = connection_->prepare(
            "INSERT INTO local_runtime_token_usage(session_id, agent_name, framework_type, turn_id, model, ts, input_tokens, output_tokens, "
            "reasoning_tokens, cache_read_tokens, cache_write_tokens) VALUES (?, 'mavis', 'pi-agent', ?, ?, ?, ?, ?, 0, ?, ?)");
        insert.bind(1, std::string_view(session)).bind(2, std::string_view(turn)).bind(3, std::string_view(model)).bind(4, ts);
        insert.bind(5, std::int64_t{input}).bind(6, std::int64_t{output}).bind(7, std::int64_t{read}).bind(8, std::int64_t{write});
        insert.step();
    }

    void ingress(const std::string& turn, const std::string& session, const std::string& status, std::int64_t accepted,
                 std::optional<std::int64_t> completed = std::nullopt) {
        auto insert = connection_->prepare(
            "INSERT OR REPLACE INTO local_runtime_turn_ingress(turn_id, session_id, source, input_json, status, accepted_at_ms, "
            "completed_at_ms) VALUES (?, ?, 'turn', '{}', ?, ?, ?)");
        insert.bind(1, std::string_view(turn)).bind(2, std::string_view(session)).bind(3, std::string_view(status)).bind(4, accepted);
        completed ? insert.bind(5, *completed) : insert.bindNull(5);
        insert.step();
    }

    void execute(const std::string& sql) { connection_->execute(sql); }

private:
    std::string path_;
    std::optional<agentspeed::sqlite::Connection> connection_;
};

// The files reading may never create next to a database.
inline std::vector<std::string> sideFiles(const fs::path& folder) {
    std::vector<std::string> out;
    for (const auto& entry : fs::recursive_directory_iterator(folder)) {
        const auto name = entry.path().filename().string();
        if (name.ends_with("-wal") || name.ends_with("-shm") || name.ends_with("-journal")) out.push_back(entry.path().string());
    }
    return out;
}

}  // namespace minimax_test
