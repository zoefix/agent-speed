#include <dirent.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>

#include <algorithm>
#include <cerrno>
#include <set>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/location_lists.hpp"
#include "agentspeed/openbitfun.hpp"
#include "agentspeed/text.hpp"

namespace agentspeed::openbitfun {

namespace {

constexpr std::string_view kProjects = "projects";
constexpr std::string_view kSessions = "sessions";

bool isDigit(char c) { return c >= '0' && c <= '9'; }

std::vector<std::string> ordinalSorted(std::vector<std::string> names) {
    std::sort(names.begin(), names.end());
    return names;
}

bool isPlainFolder(const std::string& path) {
    const auto s = fsx::statOf(path);
    return s && s->directory;
}

// The entries of a folder that are folders themselves (links are not), in ordinal order; none when the folder is a link.
std::vector<std::string> folderNames(const std::string& folder) {
    std::vector<std::string> out;
    if (!isPlainFolder(folder)) return out;
    for (const auto& entry : fsx::list(folder)) {
        if (entry.stat.directory) out.push_back(entry.name);
    }
    return ordinalSorted(std::move(out));
}

}  // namespace

std::string userFolder(const Environment& environment, const std::string& home) {
    if (const auto root = environment("OPENBITFUN_USER_ROOT"); root && !isBlank(*root)) return *root;
    const auto xdg = environment("XDG_CONFIG_HOME").value_or("");
    const auto config = !xdg.empty() && xdg.front() == '/' ? xdg : fsx::join(home, ".config");
    return fsx::join(config, "openbitfun");
}

Automatic automatic(const Environment& environment, const std::string& home) {
    const auto obfHome = environment("OPENBITFUN_HOME");
    return {fsx::join(userFolder(environment, home), kLedgerTail),
            obfHome && !isBlank(*obfHome) ? *obfHome : fsx::join(home, ".openbitfun")};
}

Resolved resolveLocation(const std::string& folder) {
    Resolved out;
    for (const auto tail : {kLedgerTail, std::string_view("records")}) {
        const auto ledger = fsx::join(folder, tail);
        if (fsx::isDirectory(ledger)) {
            out.ledger = ledger;
            break;
        }
    }
    if (fsx::isDirectory(fsx::join(folder, kProjects))) out.home = folder;
    return out;
}

Resolved Root::resolved() const {
    switch (kind) {
        case Kind::Ledger: return {fsx::isDirectory(path) ? std::optional<std::string>(path) : std::nullopt, std::nullopt};
        case Kind::Home: return {std::nullopt, fsx::isDirectory(path) ? std::optional<std::string>(path) : std::nullopt};
        case Kind::Location: return resolveLocation(path);
    }
    return {};
}

std::string Root::locationKey() const {
    if (kind == Kind::Location) {
        const auto r = resolveLocation(path);
        if (!r.home && r.ledger) return resolvedPath(*r.ledger);
    }
    return resolvedPath(path);
}

std::vector<Root> automaticRoots(const Environment& environment, const std::string& home) {
    auto a = automatic(environment, home);
    return {Root::ledger(std::move(a.ledger)), Root::home(std::move(a.home))};
}

Roots rootsOf(const std::vector<Root>& roots) {
    Roots out;
    std::set<std::string> ledgers, homes;
    for (const auto& root : roots) {
        const auto r = root.resolved();
        if (r.ledger && ledgers.insert(resolvedPath(*r.ledger)).second) out.ledgers.push_back(*r.ledger);
        if (r.home && homes.insert(resolvedPath(*r.home)).second) out.homes.push_back(*r.home);
    }
    return out;
}

std::string displayRoot(const std::vector<Root>& roots) {
    for (const auto& root : roots) {
        const auto r = root.resolved();
        if (r.ledger || r.home) return root.displayFolder();
    }
    return roots.empty() ? std::string() : roots.front().displayFolder();
}

std::vector<LedgerDate> ledgerDates(const std::string& ledger) {
    struct Found {
        std::string date;
        int rank;
        std::string path;
    };
    std::vector<Found> found;
    const std::string folders[] = {fsx::join(ledger, kRecordFolder), ledger};
    for (int rank = 0; rank < 2; ++rank) {
        // Links are never followed below a root: a linked `model-attempts` folder is not read.
        if (rank == 0 && !isPlainFolder(folders[rank])) continue;
        for (const auto& name : names(folders[rank])) {
            auto date = dateKey(name);
            if (!date) continue;
            auto path = fsx::join(folders[rank], name);
            if (fileId(path)) found.push_back({std::move(*date), rank, std::move(path)});
        }
    }
    std::sort(found.begin(), found.end(), [](const Found& a, const Found& b) {
        return a.date != b.date ? a.date < b.date : a.rank < b.rank;
    });
    std::vector<LedgerDate> dates;
    for (auto& file : found) {
        if (dates.empty() || dates.back().date != file.date) dates.push_back({file.date, {}});
        dates.back().paths.push_back(std::move(file.path));
    }
    return dates;
}

std::optional<std::string> dateKey(std::string_view name) {
    if (name.size() != 15 || name[4] != '-' || name[7] != '-' || name.substr(10) != ".json") return std::nullopt;
    for (const std::size_t i : {0u, 1u, 2u, 3u, 5u, 6u, 8u, 9u}) {
        if (!isDigit(name[i])) return std::nullopt;
    }
    return std::string(name.substr(0, 10));
}

std::optional<std::string_view> turnNumber(std::string_view name) {
    if (name.size() < 14 || name.substr(0, 5) != "turn-" || name.substr(name.size() - 5) != ".json") return std::nullopt;
    const auto digits = name.substr(5, name.size() - 10);
    if (digits.size() < 4 || !std::all_of(digits.begin(), digits.end(), isDigit)) return std::nullopt;
    return digits;
}

std::vector<std::string> turnFilesDescending(std::vector<std::string> names) {
    std::erase_if(names, [](const std::string& name) { return !turnNumber(name); });
    const auto value = [](const std::string& name) {
        auto digits = *turnNumber(name);
        while (digits.size() > 1 && digits.front() == '0') digits.remove_prefix(1);
        return digits;
    };
    std::sort(names.begin(), names.end(), [&](const std::string& a, const std::string& b) {
        const auto x = value(a), y = value(b);
        if (x.size() != y.size()) return x.size() > y.size();
        if (x != y) return x > y;
        return a > b;
    });
    return names;
}

std::vector<Candidate> sessionCandidates(const std::string& home) {
    std::vector<Candidate> out;
    const auto projects = fsx::join(home, kProjects);
    for (const auto& key : folderNames(projects)) {
        const auto sessions = fsx::join(fsx::join(projects, key), kSessions);
        for (const auto& id : folderNames(sessions)) {
            auto folder = fsx::join(sessions, id);
            if (fileId(metadataPath(folder))) out.push_back({id, std::move(folder)});
        }
    }
    return out;
}

std::vector<std::string> sessionCandidates(const std::string& id, const std::string& home) {
    std::vector<std::string> out;
    if (id.empty() || id == "." || id == ".." || id.find('/') != std::string::npos) return out;
    const auto projects = fsx::join(home, kProjects);
    for (const auto& key : folderNames(projects)) {
        const auto sessions = fsx::join(fsx::join(projects, key), kSessions);
        auto folder = fsx::join(sessions, id);
        if (isPlainFolder(sessions) && isPlainFolder(folder) && fileId(metadataPath(folder))) out.push_back(std::move(folder));
    }
    return out;
}

std::string metadataPath(const std::string& folder) { return fsx::join(folder, "metadata.json"); }
std::string turnsPath(const std::string& folder) { return fsx::join(folder, "turns"); }

bool isBlank(std::string_view value) { return !text::hasVisibleText(value); }

std::vector<std::string> names(const std::string& folder) {
    std::vector<std::string> out;
    DIR* dir = ::opendir(folder.c_str());
    if (!dir) return out;
    while (const dirent* e = ::readdir(dir)) {
        const std::string_view name(e->d_name);
        if (name != "." && name != "..") out.emplace_back(name);
    }
    ::closedir(dir);
    return out;
}

std::optional<FileId> fileId(const std::string& path) {
    const auto s = fsx::statOf(path);
    if (!s || !s->regular) return std::nullopt;
    return FileId{s->length, s->writeNs};
}

std::optional<std::string> readWhole(const std::string& path, std::int64_t limit) {
    if (path.ends_with(".lock")) return std::nullopt;
    const int fd = ::open(path.c_str(), O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0) return std::nullopt;
    struct Close {
        int fd;
        ~Close() { ::close(fd); }
    } close{fd};
    struct stat st {};
    if (::fstat(fd, &st) != 0 || !S_ISREG(st.st_mode) || st.st_size > limit) return std::nullopt;
    // A file that grows while it is read is read on, up to one byte over the limit.
    const auto cap = static_cast<std::size_t>(limit) + 1;
    std::string data(std::min(cap, static_cast<std::size_t>(st.st_size) + 1), '\0');
    std::size_t filled = 0;
    while (true) {
        if (filled == data.size()) {
            if (data.size() >= cap) break;
            data.resize(std::min(cap, data.size() * 2));
        }
        const auto n = ::pread(fd, data.data() + filled, data.size() - filled, static_cast<off_t>(filled));
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) break;
        filled += static_cast<std::size_t>(n);
    }
    if (filled > static_cast<std::size_t>(limit)) return std::nullopt;
    data.resize(filled);
    return data;
}

}  // namespace agentspeed::openbitfun
