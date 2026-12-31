#include "agentspeed/mode_context.hpp"

#include "agentspeed/codebuddy.hpp"
#include "agentspeed/fs_util.hpp"

namespace agentspeed {

std::optional<ModeContext::Stamp> ModeContext::stampOf(const std::string& path) {
    const auto stat = fsx::statOf(path);
    if (!stat) return std::nullopt;
    return Stamp{stat->length, stat->writeNs};
}

bool ModeContext::Config::refresh() {
    const auto current = stampOf(path);
    if (current == stamp) return false;
    stamp = current;
    auto next = read(path);
    const bool changed = next != value;
    value = std::move(next);
    return changed;
}

bool ModeContext::Gemini::refresh() {
    if (path.empty()) return false;
    const auto current = stampOf(path);
    if (current == stamp) return false;
    stamp = current;
    auto next = configured::gemini(path);
    const bool changed = next != value;
    value = std::move(next);
    return changed;
}

// Queries when the file changed, else only the sessions not queried yet.
template <typename Value>
bool ModeContext::Store<Value>::refresh(const std::set<std::string>& sessions) {
    const auto current = stampOf(path), wal = stampOf(path + "-wal");
    const bool fileChanged = current != stamp || wal != walStamp;
    stamp = current;
    walStamp = wal;
    std::vector<std::string> pending;
    for (const auto& session : sessions) {
        if (fileChanged || !queried.contains(session)) pending.push_back(session);
    }
    if (pending.empty()) return false;
    const auto answers = read(path, pending);
    bool changed = false;
    for (const auto& session : pending) {
        queried.insert(session);
        const auto it = answers.find(session);
        auto value = it == answers.end() ? Value() : it->second;
        auto& held = values[session];
        changed |= !(value == held);
        held = std::move(value);
    }
    return changed;
}

void ModeContext::setGeminiSettings(const std::string& root, const std::string& path) {
    if (root.empty() || path.empty()) return;
    geminiRoots_[root] = path;
    gemini_[path].path = path;
}

void ModeContext::addRoot(RootFamily family, const std::string& root) {
    if (root.empty() || configs_.contains(root)) return;
    switch (family) {
        case RootFamily::Codex:
            configs_[root] = Config{configured::codexConfigPath(root), configured::codex, {}, {}};
            break;
        case RootFamily::Antigravity:
            configs_[root] = Config{paths::antigravityConfigOf(root), configured::antigravity, {}, {}};
            break;
        case RootFamily::WorkBuddy:
        case RootFamily::WorkBuddyAi: {
            const auto folder = paths::workBuddyDataFolderOf(root);
            configs_[root] = Config{fsx::join(folder, "settings.json"), configured::workBuddy, {}, {}};
            auto& store = stores_[root];
            store.path = fsx::join(folder, "workbuddy.db");
            store.read = session_modes::workBuddy;
            break;
        }
        // The configured value only: the CLI keeps a session's effort in memory and has no `workbuddy.db`.
        case RootFamily::CodeBuddyCode:
            configs_[root] = Config{fsx::join(codebuddy::configFolderOf(root), "settings.json"), configured::workBuddy, {}, {}};
            break;
        default:
            break;
    }
}

void ModeContext::addOrcaSessions(const std::string& root, const std::string& config) {
    if (!root.empty()) configs_.try_emplace(root, Config{config, configured::antigravity, {}, {}});
}

bool ModeContext::refresh(const Sessions& workBuddySessions, const Sessions& piDesktopSessions) {
    bool changed = false;
    for (auto& [root, config] : configs_) changed |= config.refresh();
    for (auto& [path, gemini] : gemini_) changed |= gemini.refresh();
    static const std::set<std::string> none;
    for (auto& [root, store] : stores_) {
        const auto sessions = workBuddySessions.find(root);
        changed |= store.refresh(sessions == workBuddySessions.end() ? none : sessions->second);
    }
    std::erase_if(piDesktop_, [&](const auto& entry) { return !piDesktopSessions.contains(entry.first); });
    for (const auto& [database, sessions] : piDesktopSessions) {
        auto& store = piDesktop_[database];
        store.path = database;
        store.read = session_modes::piDesktop;
        changed |= store.refresh(sessions);
    }
    return changed;
}

ExecutionModes ModeContext::configured(RootFamily family, const std::string& root, const std::optional<std::string>& model) const {
    if (family == RootFamily::Gemini) {
        const auto file = geminiRoots_.find(root);
        if (file == geminiRoots_.end()) return {};
        return gemini_.at(file->second).value.modes(model);
    }
    const auto it = configs_.find(root);
    return it == configs_.end() ? ExecutionModes() : it->second.value;
}

ExecutionModes ModeContext::session(const std::string& root, const std::string& sessionId) const {
    const auto store = stores_.find(root);
    if (store == stores_.end()) return {};
    const auto value = store->second.values.find(sessionId);
    return value == store->second.values.end() ? ExecutionModes() : value->second;
}

session_modes::PiDesktopSession ModeContext::piDesktop(const std::string& database, const std::string& sessionId) const {
    const auto store = piDesktop_.find(database);
    if (store == piDesktop_.end()) return {};
    const auto value = store->second.values.find(sessionId);
    return value == store->second.values.end() ? session_modes::PiDesktopSession() : value->second;
}

}  // namespace agentspeed
