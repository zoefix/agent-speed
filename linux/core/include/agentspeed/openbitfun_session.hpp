#pragma once

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "agentspeed/model.hpp"
#include "agentspeed/openbitfun.hpp"

// METRICS 4.21 Sessions: the fields of a session's `metadata.json` and turn files that are read; conversation text is
// parsed with them and dropped at once.
namespace agentspeed::openbitfun {

// A member as Python's `dict.get` compares it: missing and null alike, a string by its text, any other value by its JSON.
struct Loose {
    enum class Kind : std::uint8_t { None, String, Other };
    Kind kind = Kind::None;
    std::string text;
    bool is(const std::optional<std::string>& value) const { return value && kind == Kind::String && text == *value; }
    bool operator==(const Loose&) const = default;
};

struct Metadata {
    struct LastTurn {
        Loose turnId;
        bool inProgress = false;
        std::optional<std::int64_t> endTime;
        bool operator==(const LastTurn&) const = default;
    };
    struct Usage {
        bool fromModelRequest = false;
        Loose turnId;
        // Integers only.
        std::optional<std::int64_t> inputTokens, outputTokens;
        std::optional<std::int64_t> timestamp;
        bool operator==(const Usage&) const = default;
    };

    // `sessionId` when it is a string.
    std::optional<std::string> sessionId;
    // `sessionKind` or `relationship.kind` is `subagent`.
    bool subagent = false;
    // `relationship.parentSessionId` and `workspacePath` when they are not blank.
    std::optional<std::string> parentSessionId, workspacePath;
    std::optional<std::int64_t> lastActiveAt, lastFinishedAt;
    // Empty fields when `lastTurn` is not an object.
    LastTurn lastTurn;
    // nullopt when `currentContextUsage` is not an object.
    std::optional<Usage> usage;
    bool operator==(const Metadata&) const = default;
};

struct Round {
    std::optional<std::string> id;
    // `status` is `streaming` or `pending`.
    bool open = false;
    std::optional<std::int64_t> startTime, endTime;
    // Integers only.
    std::optional<std::int64_t> attemptCount;
    std::optional<std::int64_t> ttftMs, firstVisibleOutputMs, streamDurationMs;
    bool operator==(const Round&) const = default;
};

struct Turn {
    std::optional<std::string> turnId;
    std::optional<std::int64_t> startTime;
    // The object elements of `modelRounds`; empty when it is not an array.
    std::vector<Round> rounds;
    bool operator==(const Turn&) const = default;
};

// nullopt when the text is not one JSON object.
std::optional<Metadata> parseMetadata(std::string_view text);
std::optional<Turn> parseTurn(std::string_view text);

// One session folder: its `metadata.json` and turn files, each read again only when the file changed. Not thread-safe.
class SessionFolder {
public:
    explicit SessionFolder(std::string folder) : folder_(std::move(folder)) {}

    const std::string& folder() const { return folder_; }
    // The metadata now (read again when the file changed); null when it is missing or does not parse.
    std::shared_ptr<const Metadata> metadata();
    // A regular `metadata.json` that does not parse, or whose `sessionId` is `id`.
    bool isSession(const std::string& id);
    // The turn file whose `turnId` is `id`, searched from the highest `<n>` down; the file a turn was found in is checked
    // first while it keeps its size and modification time.
    const Turn* turn(const std::optional<std::string>& id);
    // The identity of the turn files (name → file).
    std::map<std::string, std::optional<FileId>> turnIdentity() const;

private:
    struct Cached {
        FileId id;
        std::optional<Turn> turn;
    };

    std::string folder_;
    std::optional<FileId> metadataId_;
    bool metadataRead_ = false, metadataRegular_ = false;
    std::shared_ptr<const Metadata> metadata_;
    std::map<std::string, Cached> turns_;
    std::map<std::string, std::string> turnNames_;
};

// The phase of a session from its `lastTurn` (METRICS 4.21 Sessions), with its time (`lastActiveAt` when it has none).
std::pair<Phase, std::optional<std::int64_t>> phaseOf(const Metadata* metadata, SessionFolder& folder);

}  // namespace agentspeed::openbitfun
