#pragma once

#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

// METRICS 4.21: where OpenBitFun keeps its usage ledger and its sessions, and how its files are named and read. Files are
// opened read-only and never followed through a link; `*.lock` files are never opened.
namespace agentspeed::openbitfun {

inline constexpr std::string_view kLedgerTail = "data/token_usage/records";
// The record files of OpenBitFun 1.0.7 and later, inside a ledger.
inline constexpr std::string_view kRecordFolder = "model-attempts";
inline constexpr std::int64_t kMaxLedgerFileBytes = 64LL << 20;
inline constexpr std::int64_t kMaxMetadataBytes = 16LL << 20;
inline constexpr std::int64_t kMaxTurnBytes = 64LL << 20;
// The startup window before the start of the day, and how long a recent record of a running turn waits.
inline constexpr std::int64_t kWindowMs = 15 * 60'000;

using Environment = std::function<std::optional<std::string>(const std::string&)>;

// `<U>`: `$OPENBITFUN_USER_ROOT` when not blank (used as it is), else `<config>/openbitfun` with `<config>` =
// `$XDG_CONFIG_HOME` when it is an absolute path, else `~/.config`.
std::string userFolder(const Environment& environment, const std::string& home);

struct Automatic {
    std::string ledger, home;
};
// The automatic entry's ledger (`<U>/data/token_usage/records`) and home (`$OPENBITFUN_HOME`, else `~/.openbitfun`),
// whether they exist or not.
Automatic automatic(const Environment& environment, const std::string& home);

// What a folder names now; either is nullopt when it names none.
struct Resolved {
    std::optional<std::string> ledger, home;
    bool operator==(const Resolved&) const = default;
};
// A user location: a ledger when `<folder>/data/token_usage/records` or `<folder>/records` is a folder (the first that
// is), a home when `<folder>/projects` is a folder.
Resolved resolveLocation(const std::string& folder);

// One root of the location list (METRICS 2.1): the automatic entry's ledger or home, or a user location looked up again
// at every rediscovery.
struct Root {
    enum class Kind : std::uint8_t { Ledger, Home, Location };
    Kind kind = Kind::Location;
    std::string path;

    static Root ledger(std::string path) { return {Kind::Ledger, std::move(path)}; }
    static Root home(std::string path) { return {Kind::Home, std::move(path)}; }
    static Root location(std::string folder) { return {Kind::Location, std::move(folder)}; }
    Resolved resolved() const;
    // What the editing rules compare: a user data folder and its `data/token_usage` folder name one ledger when neither
    // is a home; any other folder is itself. Resolved.
    std::string locationKey() const;
    const std::string& displayFolder() const { return path; }
    bool operator==(const Root&) const = default;
};

std::vector<Root> automaticRoots(const Environment& environment, const std::string& home);

struct Roots {
    std::vector<std::string> ledgers, homes;
    bool empty() const { return ledgers.empty() && homes.empty(); }
};
// The ledgers and homes the roots name now, each once (resolved), in list order.
Roots rootsOf(const std::vector<Root>& roots);
// The first root that names a ledger or a home now, else the first root.
std::string displayRoot(const std::vector<Root>& roots);

// One date's files of a ledger in reading order: the record file before the projection.
struct LedgerDate {
    std::string date;
    std::vector<std::string> paths;
};
// A ledger's dates in order (`YYYY-MM-DD.json` in `model-attempts` and in the ledger itself, regular files only).
std::vector<LedgerDate> ledgerDates(const std::string& ledger);
// `D` of a name `D.json` with `D` = `YYYY-MM-DD` (ASCII digits); nullopt for any other name.
std::optional<std::string> dateKey(std::string_view name);
// The digits of a turn file name `turn-<n>.json` (at least four); nullopt for any other name.
std::optional<std::string_view> turnNumber(std::string_view name);
// Turn file names from the highest `<n>` down (equal numbers: the name ordinally later first).
std::vector<std::string> turnFilesDescending(std::vector<std::string> names);

struct Candidate {
    std::string id, folder;
};
// The session folders of a home: `projects/<key>/sessions/<id>/` with a regular `metadata.json`, keys and ids in
// ordinal order (no link is followed below `projects`).
std::vector<Candidate> sessionCandidates(const std::string& home);
// The folders of one session id in a home, keys in ordinal order.
std::vector<std::string> sessionCandidates(const std::string& id, const std::string& home);
std::string metadataPath(const std::string& folder);
std::string turnsPath(const std::string& folder);

// Not a string with visible text (Python's `str.strip()`, METRICS 4.9 *Blank*).
bool isBlank(std::string_view text);
// Every entry name of a folder (a link to a folder is listed); empty when it cannot be listed.
std::vector<std::string> names(const std::string& folder);

// The size and modification time of a regular file (never a link).
struct FileId {
    std::int64_t length = 0, writeNs = 0;
    std::int64_t ms() const { return writeNs / 1'000'000; }
    bool operator==(const FileId&) const = default;
};
std::optional<FileId> fileId(const std::string& path);
// A whole regular file of at most `limit` bytes, opened read-only without following a link and closed at once;
// nullopt when it is missing, larger, unreadable or a `*.lock` file.
std::optional<std::string> readWhole(const std::string& path, std::int64_t limit);

}  // namespace agentspeed::openbitfun
