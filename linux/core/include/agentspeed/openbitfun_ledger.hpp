#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

#include "agentspeed/json.hpp"
#include "agentspeed/model.hpp"

// METRICS 4.21 Ledger files: the usage records of OpenBitFun's daily ledger files. Only the listed fields are kept.
namespace agentspeed::openbitfun {

struct Record {
    std::string key, sessionId;
    // The record has a request context (`token_details.openbitfunModelRequest`, version 1, a non-blank `attemptId`).
    bool hasContext = false;
    // `turn_id` and context `roundId` when they are strings.
    std::optional<std::string> turnId, roundId;
    // Context `attemptIndex` when it is an integer of at least 1.
    std::optional<std::int64_t> attemptIndex;
    // Context `outcome == "completed"`.
    bool completed = false;
    // Context `startedAt`, else `timestamp`.
    std::int64_t startMs = 0;
    // `input_tokens` and `output_tokens` when they are integers: the usage-time rule compares them exactly.
    std::optional<std::int64_t> rawInput, rawOutput;
    // `usageKnown == false`, or input and output both 0: the record emits nothing.
    bool empty = false;
    std::optional<std::string> model;
    TokenCounts tokens;
    bool operator==(const Record&) const = default;
};

struct LedgerDocument {
    // The records in array order.
    std::vector<Record> records;
    // Elements that are not objects, and objects that are malformed records.
    int malformed = 0;
    // The non-blank `session_id` of every object element, malformed records included (the history identity).
    std::vector<std::string> sessionIds;
};

// One element of `records`; nullopt when it is malformed.
std::optional<Record> parseRecord(const json::Value& element);
// A JSON object whose `records` is an array; nullopt for any other text.
std::optional<LedgerDocument> parseLedger(std::string_view text);
// The file's document; nullopt when it is not a regular file of at most 64 MiB, does not parse or has no `records` array.
std::optional<LedgerDocument> readLedger(const std::string& path);

}  // namespace agentspeed::openbitfun
