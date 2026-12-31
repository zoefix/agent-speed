#pragma once

#include <array>
#include <cstdint>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "agentspeed/model.hpp"
#include "agentspeed/sqlite.hpp"

// METRICS 4.25: Alma's chat database `<data>/chat_threads.db`, read-only. Only token counts, times, model and provider
// ids and the folders of threads are read, never messages, titles, previews, tool names or the keys in `providers`.
namespace agentspeed::alma {

inline constexpr std::string_view kDatabaseName = "chat_threads.db";
inline constexpr std::int64_t kMaxMetadataBytes = 1LL << 20;
// Stands for the thread in the agent id of a call without one. No agent has this id.
inline constexpr std::string_view kBackground = "background";
// The project of a chat without one, never the thread's title.
inline constexpr std::string_view kNoProject = "Alma";

using Environment = std::function<std::optional<std::string>(const std::string&)>;

// The automatic entry's data folders: `$ALMA_DATA_DIR` alone when it is not empty, else the desktop app's
// `$XDG_CONFIG_HOME/alma` (`~/.config/alma`) and the server's `$XDG_DATA_HOME/alma` (`~/.local/share/alma`).
std::vector<std::string> automaticFolders(const Environment& environment, const std::string& home);
// `<folder>/chat_threads.db`.
std::string databaseOf(const std::string& folder);
// A regular file, never a symbolic link (the folders above it may be links).
bool isDatabaseFile(const std::string& path);
// The databases of these data folders now, in list order, each once (resolved).
std::vector<std::string> databases(const std::vector<std::string>& folders);
// The first folder that has a database now, else the first folder.
std::string displayRoot(const std::vector<std::string>& folders);

// A row's five counts, as METRICS 3.2 token values.
struct Counts {
    std::int64_t input = 0, output = 0, cached = 0, cacheWrite = 0, reasoning = 0;

    void add(const Counts& other);
    // Each count less the other's, at least 0.
    Counts remainderAfter(const Counts& other) const;
    // The same; nullopt when a count is below the other's.
    std::optional<Counts> minus(const Counts& other) const;
    bool operator==(const Counts&) const = default;
};

// A row of `agent_op_traces`: a turn of a thread or a sub-agent's run.
struct Op {
    std::int64_t rowid = 0;
    std::string id;
    // nullopt when blank.
    std::optional<std::string> thread;
    bool isSubagent = false, isRunning = false;
    std::optional<std::string> model, providerId;
    std::int64_t stepCount = 0;
    // Running totals of its steps, those Alma has deleted since included.
    Counts counts;
    std::optional<std::int64_t> startedMs;
    // `ended_at`, else `updated_at`.
    std::optional<std::int64_t> endedMs;
    // The UTC date of `started_at`; nullopt without a valid time.
    std::optional<std::string> date;

    // The part of its agent's id after `<database path>#`.
    const std::string& agent() const { return isSubagent || !thread ? id : *thread; }
};

// A row of `agent_op_trace_steps`: one finished model request of an op.
struct Step {
    std::int64_t rowid = 0;
    std::string id, op;
    // `call_tool` when the model called a tool, else `call_llm`.
    std::optional<std::string> type;
    Counts counts;
    // The time since the op's previous step, with the run time of a `call_tool` step's tools.
    std::optional<std::int64_t> durationMs, createdMs;
};

// An aux row, or a usage row whose message has no op.
struct UsageRow {
    std::int64_t rowid = 0;
    std::string id;
    // nullopt when blank.
    std::optional<std::string> thread;
    std::optional<std::string> model;
    // The part no step holds (METRICS 4.25 Turn totals); all 0 when nothing is left.
    Counts counts;
    std::optional<std::int64_t> timeMs;
    // A usage row's `created_at`: the end of its turn.
    std::optional<std::int64_t> writtenMs;
    // The UTC date of its time; nullopt without a valid one.
    std::optional<std::string> date;
};

// What the agents of a thread take from its row and its workspace.
struct Thread {
    // The folder of its project; nullopt for a chat without one.
    std::optional<std::string> folder;
    // The thread a side chat is beside.
    std::optional<std::string> sideParent;
};

// `providers`: the type of each id. The table also holds API keys, which are never selected.
struct Providers {
    std::map<std::string, std::string> types;

    // Another agent's turns, run over the Agent Client Protocol: its own source reads its transcripts. The id is `acp`,
    // ends in `-acp` (Alma's own entries, also after their provider was deleted) or names a provider of the type `acp`.
    bool isOtherAgent(const std::optional<std::string>& id) const;
    std::optional<std::string> typeOf(const std::optional<std::string>& id) const;
};

enum class Table : std::uint8_t { Ops, Steps, Aux, Usage };
inline constexpr std::array<Table, 4> kTables = {Table::Ops, Table::Steps, Table::Aux, Table::Usage};

// The newest row of a table. A `VACUUM` can renumber the rows: a `rowid` means the same only while it has the same id.
struct Position {
    std::int64_t rowid = 0;
    std::optional<std::string> id;
};
using Positions = std::map<Table, Position>;

// Which rows of a table a read takes.
struct Selection {
    enum class Kind : std::uint8_t { All, After, Since };
    Kind kind = Kind::All;
    std::int64_t rowid = 0;
    std::string date;

    static Selection all() { return {Kind::All, 0, {}}; }
    static Selection after(std::int64_t seen) { return {Kind::After, seen, {}}; }
    // From a UTC date (`YYYY-MM-DD`) on, compared as text.
    static Selection since(std::string utcDate) { return {Kind::Since, 0, std::move(utcDate)}; }
};

// The row counts of one UTC date (METRICS 4.25 History).
struct DateStats {
    std::int64_t ops = 0, stepCount = 0, steps = 0, aux = 0, usage = 0;

    std::int64_t rows() const { return steps + aux + usage; }
    bool operator==(const DateStats&) const = default;
};

class UnsupportedSchema : public std::runtime_error {
public:
    UnsupportedSchema() : std::runtime_error("unsupported Alma database schema") {}
};

// Opened read-only with OpenCode's safeguards (METRICS 4.5): never written, never given a `-wal` or `-shm`.
class Database {
public:
    // Throws UnsupportedSchema when a column of the trace tables is missing, or sqlite::Error when it cannot be read.
    static Database open(const std::string& path);

    const std::string& path() const { return path_; }

    // Runs `body` in one read transaction, so every table comes from one snapshot.
    template <typename Body>
    auto snapshot(Body body) const -> decltype(body()) {
        connection_->execute("BEGIN");
        struct End {
            const sqlite::Connection& connection;
            ~End() {
                try {
                    connection.execute("COMMIT");
                } catch (const sqlite::Error&) {
                }
            }
        } end{*connection_};
        return body();
    }

    // Rows with a text id, in `rowid` order.
    std::vector<Op> ops(const Selection& selection) const;
    std::vector<Op> opsOf(const std::set<std::string>& ids) const;
    std::vector<Step> steps(const Selection& selection) const;
    std::vector<Step> stepsOf(const std::string& op) const;
    // The aux rows but the totals of sub-agent runs, and the usage rows whose message has no op; of these UTC dates when
    // given. Empty without their table.
    std::vector<UsageRow> auxRows(const Selection& selection, const std::set<std::string>* dates = nullptr) const;
    std::vector<UsageRow> usageRows(const Selection& selection, const std::set<std::string>* dates = nullptr) const;
    Providers providers() const;
    // Those of these threads that still exist.
    std::map<std::string, Thread> threads(const std::set<std::string>& ids) const;

    Position newest(Table table) const;
    // The row at the position is still the one seen there.
    bool holds(Table table, const Position& position) const;
    // The row counts of every UTC date.
    std::map<std::string, DateStats> dateStats() const;

private:
    struct Present {
        bool aux = false, usage = false, providers = false, threads = false, workspaces = false, sessionFolders = false;
    };
    Database(std::unique_ptr<sqlite::Connection> connection, std::string path, Present present)
        : connection_(std::move(connection)), path_(std::move(path)), present_(present) {}

    bool has(Table table) const;
    std::vector<UsageRow> rowsOf(sqlite::Statement query, bool isReply, const std::set<std::string>* dates) const;
    Counts untraced(const Counts& total, const std::optional<std::string>& thread, const std::string& timestamp, bool isReply) const;

    std::unique_ptr<sqlite::Connection> connection_;
    std::string path_;
    Present present_;
};

// MARK: - Calls

// `<provider id>:<model id>` as (model, provider id), where a plugin's provider id has three parts of its own; any other
// value is the model. Trimmed; blank is none.
std::pair<std::optional<std::string>, std::optional<std::string>> splitModel(const std::optional<std::string>& raw);
// An op's model and provider: a sub-agent's are the bare model id and the AI SDK's name of the provider.
std::pair<std::optional<std::string>, std::optional<std::string>> modelOf(const Op& op, const Providers& providers);
// METRICS 3.2 tokens: the input includes both caches, except in rows of old versions, where they are added.
TokenCounts tokensOf(const Counts& counts);
// The call of a step, of an aux or usage row, and of the steps Alma has deleted from an op; nullopt without a valid time
// or without tokens. `path` is the database's.
std::optional<ParsedResponse> callOf(const Step& step, const Op& op, const Providers& providers, const std::string& path);
std::optional<ParsedResponse> callOf(const UsageRow& row, const Providers& providers, const std::string& path);
std::optional<ParsedResponse> deletedStepsOf(const Op& op, const std::vector<Step>& steps, const Providers& providers, const std::string& path);
// False for `<database path>#background`, which counts in totals but is no agent.
bool isAgentId(std::string_view agentId);

}  // namespace agentspeed::alma
