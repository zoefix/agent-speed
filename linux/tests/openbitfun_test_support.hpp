#pragma once

#include <fcntl.h>
#include <sys/stat.h>

#include <filesystem>
#include <map>
#include <optional>
#include <string>

#include "agentspeed/history.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/model.hpp"
#include "agentspeed/openbitfun.hpp"
#include "devin_test_support.hpp"
#include "fixture_support.hpp"

// OpenBitFun's folders for the OpenBitFun tests (METRICS 4.21): fixture copies with their modification times, and the
// documents OpenBitFun writes.
namespace openbitfun_test {

namespace fs = std::filesystem;
using devin_test::TempDir;

inline agentspeed::Environment environmentOf(std::map<std::string, std::string> values) {
    return [values](const std::string& name) -> std::optional<std::string> {
        const auto it = values.find(name);
        return it == values.end() ? std::nullopt : std::optional<std::string>(it->second);
    };
}

inline void setMtime(const std::string& path, std::int64_t ms) {
    struct timespec times[2];
    times[0].tv_sec = times[1].tv_sec = static_cast<time_t>(ms / 1000);
    times[0].tv_nsec = times[1].tv_nsec = static_cast<long>((ms % 1000) * 1'000'000);
    ::utimensat(AT_FDCWD, path.c_str(), times, AT_SYMLINK_NOFOLLOW);
}

// Writes a file (creating its folders) with a modification time.
inline std::string writeFile(const TempDir& temp, const std::string& relative, const std::string& text, std::int64_t mtimeMs) {
    const auto path = temp.write(relative, text);
    setMtime(path, mtimeMs);
    return path;
}

// spec/fixtures/openbitfun copied into `temp`, with the modification times of openbitfun-expected.json.
inline void copyFixtures(const TempDir& temp, const agentspeed::json::Value& expected) {
    fs::copy(fixtures::fixtureDir() / "openbitfun", temp.path / "openbitfun", fs::copy_options::recursive);
    for (const auto& [relative, ms] : expected["mtimes"].members()) setMtime(temp.file(relative), *ms.truncated());
}

// A ledger record with its request context, as OpenBitFun 1.0.12 writes it.
inline std::string record(const std::string& session, const std::string& turn, const std::string& round, int attempt,
                          const std::string& startedAt, int input, int output, const std::string& outcome = "completed") {
    return R"({"cached_tokens":0,"input_tokens":)" + std::to_string(input) + R"(,"output_tokens":)" + std::to_string(output) +
           R"(,"session_id":")" + session + R"(","timestamp":")" + startedAt + R"(","token_details":{"openbitfunModelRequest":{"attemptId":")" +
           round + ":attempt:" + std::to_string(attempt) + R"(","attemptIndex":)" + std::to_string(attempt) + R"(,"outcome":")" + outcome +
           R"(","requestedModel":"glm-4.6","roundId":")" + round + R"(","startedAt":")" + startedAt +
           R"(","usageKnown":true,"version":1}},"turn_id":")" + turn + R"("})";
}

inline std::string ledger(const std::vector<std::string>& records) {
    std::string out = R"({"records":[)";
    for (std::size_t i = 0; i < records.size(); ++i) out += (i ? "," : "") + records[i];
    return out + "]}";
}

inline std::string metadata(const std::string& session, const std::string& turn, const std::string& status, std::int64_t activeMs,
                            const std::string& workspace = "/w/live") {
    return R"({"sessionId":")" + session + R"(","sessionKind":"standard","lastActiveAt":)" + std::to_string(activeMs) +
           R"(,"lastTurn":{"turnId":")" + turn + R"(","turnIndex":0,"status":")" + status + R"("},"workspacePath":")" + workspace + R"("})";
}

// A turn whose one round has timing (`ttft`, `visible`, `stream`).
inline std::string turnWithRound(const std::string& turn, const std::string& round, std::int64_t startMs, int ttft, int visible,
                                 int stream, const std::string& status = "completed") {
    return R"({"turnId":")" + turn + R"(","startTime":)" + std::to_string(startMs) + R"(,"status":")" + status +
           R"(","modelRounds":[{"id":")" + round + R"(","status":"completed","startTime":)" + std::to_string(startMs) +
           R"(,"attemptCount":1,"ttftMs":)" + std::to_string(ttft) + R"(,"firstVisibleOutputMs":)" + std::to_string(visible) +
           R"(,"streamDurationMs":)" + std::to_string(stream) + "}]}";
}

}  // namespace openbitfun_test
