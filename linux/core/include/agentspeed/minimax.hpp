#pragma once

#include <compare>
#include <cstdint>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <stdexcept>
#include <string>
#include <string_view>
#include <unordered_map>
#include <utility>
#include <vector>

#include "agentspeed/model.hpp"
#include "agentspeed/sqlite.hpp"

// METRICS 4.24: MiniMax Code's runtime database `<data>/v2/sqlite/runtime-state.sqlite`, read-only. Only usage numbers,
// times, model ids, tool names and digests of tool inputs are read, never message content.
namespace agentspeed::minimax {

inline constexpr std::string_view kDatabaseName = "runtime-state.sqlite";
inline constexpr std::int64_t kMaxRowBytes = 32LL << 20;

using Environment = std::function<std::optional<std::string>(const std::string&)>;

// The runtime's data folder: `$MINIMAX_DATA_DIR` trimmed when not blank, else `$MAVIS_DATA_DIR`, else `~/.minimax`.
std::string dataFolder(const Environment& environment, const std::string& home);
// Every profile folder `~/.minimax-<profile>` whose name the runtime accepts, in ordinal order of names.
std::vector<std::string> profileFolders(const std::string& home);
// The automatic entry's data folders: the data folder, then every profile folder.
std::vector<std::string> automaticFolders(const Environment& environment, const std::string& home);
// `<folder>/v2/sqlite/runtime-state.sqlite`.
std::string databaseOf(const std::string& folder);
// A regular file, never a symbolic link (the folders above it may be links).
bool isDatabaseFile(const std::string& path);
// A user location's database: the first that exists of a data folder's, a `v2` folder's and a `v2/sqlite` folder's.
std::optional<std::string> resolveLocation(const std::string& folder);
// What a location names for the editing rules: its database, else where the deepest layout whose folder exists keeps it.
std::string expectedDatabaseOf(const std::string& folder);
// The data folder that holds a database of the automatic layout.
std::string folderOfDatabase(const std::string& database);

// One root of the location list (METRICS 2.1): the automatic entry's data folder and its profile folders (both looked up
// again whenever the roots are read), or a user location.
struct Root {
    enum class Kind : std::uint8_t { DataFolder, Profiles, Location };
    Kind kind = Kind::Location;
    std::string path;

    static Root folder(std::string dataFolder) { return {Kind::DataFolder, std::move(dataFolder)}; }
    static Root profiles(std::string home) { return {Kind::Profiles, std::move(home)}; }
    static Root location(std::string folder) { return {Kind::Location, std::move(folder)}; }
    // The databases the root names now, in order.
    std::vector<std::string> databasesNow() const;
    bool operator==(const Root&) const = default;
};

// The databases the roots name now, in list order, each once (resolved).
std::vector<std::string> databases(const std::vector<Root>& roots);
// The folder of the first root that names a database now (a data folder, a profile folder or the location itself),
// else the first root's folder.
std::string displayRoot(const std::vector<Root>& roots);

// METRICS 3.2 token values of a step or a token row.
struct Counts {
    std::int64_t input = 0, output = 0, cacheRead = 0, cacheWrite = 0;
    auto operator<=>(const Counts&) const = default;
};

// One element of a step's `tool_calls`.
struct ToolCall {
    std::optional<std::string> id, name;
    // `parent_tool_call_id` present and not null: a tool `run_code` called, not the model.
    bool hasParent = false;
    std::string digest;
    // `tool_call_status` 2 (finished) or 3 (failed).
    bool done = false, failed = false;
};

// A consultation's usage from the result of an advisor tool or a proactive review.
struct AdvisorCall {
    std::string callId;
    std::optional<std::string> model, provider;
    std::optional<std::int64_t> durationMs;
    TokenCounts tokens;
};

// What METRICS 4.24 reads of one message row's `data_json`; the rest is discarded at once.
struct Message {
    enum class Kind : std::uint8_t { User, Step, Pending, Review, Other };
    Kind kind = Kind::Other;
    // A step row's usage and tools.
    Counts counts;
    std::optional<std::int64_t> requestMs, decodeMs;
    bool hasTools = false;
    std::vector<ToolCall> tools;
    std::vector<AdvisorCall> advisors;

    // nullopt when the text is not one JSON object (a malformed row).
    static std::optional<Message> parse(const std::optional<std::string>& role, std::string_view json);
};

struct MessageRow {
    std::int64_t id = 0;
    std::optional<std::string> sessionId, msgId, turnId;
    // `created_at_ms` (Unix ms, an integer or a finite real, truncated); nullopt otherwise.
    std::optional<std::int64_t> timeMs;
    // nullopt when `data_json` is no text of at most 32 MiB holding one JSON object.
    std::optional<Message> message;
};

struct TokenRow {
    std::int64_t id = 0;
    std::optional<std::string> sessionId, turnId, model;
    std::optional<std::int64_t> ts;
    Counts counts;
};

struct IngressRow {
    std::optional<std::string> turnId, sessionId, status;
    std::optional<std::int64_t> completedMs;
};

struct SessionRow {
    std::string id;
    // `parent_session_id` trimmed when not blank: the session is a sub-agent.
    std::optional<std::string> parentId;
    // `workspace_dir` when it is text that is not empty.
    std::optional<std::string> cwd;
    // `extra_data_json.effectiveModel` when it is a string, as stored.
    std::optional<std::string> model;
    std::optional<std::int64_t> updatedMs;
};

// A session's message and token rows, for the history's identity.
struct SessionStats {
    std::int64_t messages = 0, maxMessageId = 0, tokens = 0, maxTokenId = 0;
};

// `<provider>/<model>` split at the first `/` that is neither the first nor the last character (METRICS 4.24 Model):
// (model, provider); any other value is the model. Trimmed; blank is none.
std::pair<std::optional<std::string>, std::optional<std::string>> splitModel(const std::optional<std::string>& raw);

// The session of the lowest row `id` of each `msg_id` (METRICS 4.24 Message rows), kept as hashes.
class Owners {
public:
    // Keeps the first session given for a message.
    void add(std::string_view msgId, std::string_view session);
    bool ownedByOther(std::string_view msgId, std::string_view session) const;
    void clear() { owners_.clear(); }

private:
    std::unordered_map<std::uint64_t, std::uint64_t> owners_;
};

class UnsupportedSchema : public std::runtime_error {
public:
    UnsupportedSchema() : std::runtime_error("unsupported MiniMax Code database schema") {}
};

// Opened read-only with OpenCode's safeguards (METRICS 4.5): never written, never given a `-wal` or `-shm`.
class Database {
public:
    // Throws UnsupportedSchema when a required column is missing, or sqlite::Error when it cannot be read.
    static Database open(const std::string& path);

    const std::string& path() const { return path_; }
    std::string agentId(const std::string& session) const { return path_ + "#" + session; }
    // `local_runtime_turn_ingress` has the columns METRICS 4.24 reads.
    bool hasIngress() const { return ingress_; }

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

    std::vector<SessionRow> sessions() const;
    std::vector<SessionRow> sessions(const std::set<std::string>& ids) const;
    // Every message row's owner, in `id` order.
    void addOwners(Owners& owners) const;
    std::vector<MessageRow> messagesOf(const std::string& session) const;
    std::vector<MessageRow> messagesAfter(std::int64_t id) const;
    std::vector<MessageRow> messagesIn(const std::vector<std::int64_t>& ids) const;
    std::vector<TokenRow> tokensOf(const std::set<std::string>& sessions) const;
    std::vector<TokenRow> tokensAfter(std::int64_t id) const;
    // Empty without the ingress table.
    std::vector<IngressRow> ingressOf(const std::set<std::string>& sessions) const;
    std::map<std::string, std::string> turnStatus(const std::set<std::string>& turns) const;
    std::int64_t maxMessageId() const;
    std::int64_t maxTokenId() const;
    std::map<std::string, SessionStats> stats() const;

private:
    Database(std::unique_ptr<sqlite::Connection> connection, std::string path, bool ingress)
        : connection_(std::move(connection)), path_(std::move(path)), ingress_(ingress) {}

    std::unique_ptr<sqlite::Connection> connection_;
    std::string path_;
    bool ingress_ = false;
};

}  // namespace agentspeed::minimax
