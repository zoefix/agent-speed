#include "agentspeed/openbitfun_history.hpp"

#include <algorithm>
#include <set>

#include "agentspeed/history.hpp"
#include "agentspeed/openbitfun_ledger.hpp"
#include "agentspeed/openbitfun_timing.hpp"

namespace agentspeed::history {

namespace {

bool isDigit(char c) { return c >= '0' && c <= '9'; }

}  // namespace

std::pair<std::int64_t, std::int64_t> OpenBitFunPlanner::identity(const std::vector<OpenBitFunDate::Part>& files,
                                                                  const std::vector<OpenBitFunDate::Part>& sessions) {
    std::string text;
    std::int64_t size = 0;
    const auto add = [&](const OpenBitFunDate::Part& part) {
        text += part.path;
        text += '\0';
        text += std::to_string(part.size);
        text += '\0';
        text += std::to_string(part.modifiedMs);
        text += '\n';
    };
    for (const auto& part : files) {
        add(part);
        size += part.size;
    }
    text += '\n';
    for (const auto& part : sessions) add(part);
    return {size, static_cast<std::int64_t>(fnv1a(text))};
}

openbitfun::SessionFolder& OpenBitFunPlanner::folderAt(const std::string& folder) {
    auto& slot = folders_[folder];
    if (!slot) slot = std::make_unique<openbitfun::SessionFolder>(folder);
    return *slot;
}

std::vector<OpenBitFunDate> OpenBitFunPlanner::plan(const std::vector<openbitfun::Root>& roots,
                                                    const std::function<bool(const std::string&, std::int64_t, std::int64_t)>& unchanged) {
    discovered_ = 0;
    unreadable_ = 0;
    const auto found = openbitfun::rootsOf(roots);
    // Session id → folder: the first home in list order, then the first `<key>` in ordinal order (METRICS 4.21 Sessions).
    std::map<std::string, std::string> index;
    for (const auto& home : found.homes) {
        for (const auto& candidate : openbitfun::sessionCandidates(home)) {
            if (!index.contains(candidate.id) && folderAt(candidate.folder).isSession(candidate.id)) index[candidate.id] = candidate.folder;
        }
    }
    std::vector<OpenBitFunDate> planned;
    std::set<std::string> seenFiles;
    for (const auto& ledger : found.ledgers) {
        for (const auto& date : openbitfun::ledgerDates(ledger)) {
            discovered_ += static_cast<int>(date.paths.size());
            OpenBitFunDate entry;
            entry.key = ledger + "#" + date.date;
            entry.ledger = ledger;
            entry.date = date.date;
            std::map<std::string, openbitfun::LedgerDocument> parsed;
            std::set<std::string> named;
            for (const auto& path : date.paths) {
                const auto id = openbitfun::fileId(path);
                if (!id) continue;
                seenFiles.insert(path);
                entry.files.push_back({path, id->length, id->ms()});
                const auto cached = named_.find(path);
                if (cached != named_.end() && cached->second.id == *id) {
                    named.insert(cached->second.sessionIds.begin(), cached->second.sessionIds.end());
                    continue;
                }
                auto document = openbitfun::readLedger(path);
                named_[path] = {*id, document ? document->sessionIds : std::vector<std::string>{}};
                if (document) {
                    named.insert(document->sessionIds.begin(), document->sessionIds.end());
                    parsed.emplace(path, std::move(*document));
                }
            }
            for (const auto& session : named) {
                const auto folder = index.find(session);
                if (folder == index.end()) continue;
                const auto path = openbitfun::metadataPath(folder->second);
                const auto id = openbitfun::fileId(path);
                entry.sessions.push_back({path, id ? id->length : -1, id ? id->ms() : -1});
            }
            std::sort(entry.sessions.begin(), entry.sessions.end(), [](const auto& a, const auto& b) { return a.path < b.path; });
            std::tie(entry.size, entry.modified) = identity(entry.files, entry.sessions);
            if (unchanged(entry.key, entry.size, entry.modified)) continue;

            std::set<std::string> keys;
            for (const auto& path : date.paths) {
                auto document = parsed.contains(path) ? std::optional<openbitfun::LedgerDocument>(std::move(parsed.at(path)))
                                                      : openbitfun::readLedger(path);
                if (!document) {
                    ++unreadable_;
                    continue;
                }
                for (const auto& record : document->records) {
                    if (!keys.insert(record.key).second || record.empty) continue;
                    const auto folder = index.find(record.sessionId);
                    std::optional<openbitfun::SessionView> view;
                    std::shared_ptr<const openbitfun::Metadata> metadata;
                    if (folder != index.end()) {
                        auto& session = folderAt(folder->second);
                        metadata = session.metadata();
                        view = openbitfun::SessionView{&session, metadata.get()};
                    }
                    const auto timing = openbitfun::timingOf(record, view ? &*view : nullptr, std::nullopt);
                    const auto agent = folder != index.end() ? folder->second : ledger + "#" + record.sessionId;
                    entry.responses.push_back(openbitfun::responseOf(record, agent, timing));
                }
            }
            planned.push_back(std::move(entry));
        }
    }
    std::erase_if(named_, [&](const auto& item) { return !seenFiles.contains(item.first); });
    std::set<std::string> kept;
    for (const auto& [id, folder] : index) kept.insert(folder);
    std::erase_if(folders_, [&](const auto& item) { return !kept.contains(item.first); });
    return planned;
}

std::optional<std::pair<std::string, std::string>> openBitFunAgentEntry(const std::string& path) {
    // `#YYYY-MM-DD|` ends the date's key.
    for (auto at = path.find('#'); at != std::string::npos; at = path.find('#', at + 1)) {
        if (at + 12 > path.size() || path[at + 5] != '-' || path[at + 8] != '-' || path[at + 11] != '|') continue;
        bool digits = true;
        for (const std::size_t i : {1u, 2u, 3u, 4u, 6u, 7u, 9u, 10u}) digits &= isDigit(path[at + i]);
        if (digits) return std::make_pair(path.substr(0, at + 11), path.substr(at + 12));
    }
    return std::nullopt;
}

}  // namespace agentspeed::history
