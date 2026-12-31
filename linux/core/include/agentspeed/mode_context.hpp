#pragma once

#include <map>
#include <optional>
#include <set>
#include <string>
#include <vector>

#include "agentspeed/configured_modes.hpp"
#include "agentspeed/locations.hpp"

namespace agentspeed {

// What file-based agents show beyond their own facts: configured values, the session-current effort of both WorkBuddy
// editions (CodeBuddy Code has no session database), and the effort and project of PI-Desktop's sessions. Files are checked
// at startup and at every rediscovery and read again only when their size or modification time changed.
class ModeContext {
public:
    // A root of an enabled source; the files of a disabled source are never read.
    void addRoot(RootFamily family, const std::string& root);
    // Orca's session folder, whose chats take the configured value of agy's own `config` (METRICS 4.8).
    void addOrcaSessions(const std::string& root, const std::string& config);
    // The `settings.json` a Gemini CLI root's agents take (METRICS 2.1 Configured values).
    void setGeminiSettings(const std::string& root, const std::string& path);

    using Sessions = std::map<std::string, std::set<std::string>>;
    // `workBuddySessions`: the main sessions of each WorkBuddy root; `piDesktopSessions`: PI-Desktop's by the `pi.sqlite`
    // that knows them. True when any value changed.
    bool refresh(const Sessions& workBuddySessions = {}, const Sessions& piDesktopSessions = {});

    // The configured facts of an agent found under `root`; Gemini's depend on its model.
    ExecutionModes configured(RootFamily family, const std::string& root, const std::optional<std::string>& model) const;
    // The session-current fact of a WorkBuddy transcript.
    ExecutionModes session(const std::string& root, const std::string& sessionId) const;
    // The project and the session-current fact of a PI-Desktop transcript.
    session_modes::PiDesktopSession piDesktop(const std::string& database, const std::string& sessionId) const;

private:
    struct Stamp {
        std::int64_t length = 0, writeNs = 0;
        bool operator==(const Stamp&) const = default;
    };
    static std::optional<Stamp> stampOf(const std::string& path);

    struct Config {
        std::string path;
        ExecutionModes (*read)(const std::string&) = nullptr;
        ExecutionModes value;
        std::optional<Stamp> stamp;
        bool refresh();
    };
    struct Gemini {
        std::string path;
        configured::GeminiEfforts value;
        std::optional<Stamp> stamp;
        bool refresh();
    };
    // What an app's own database says about its sessions: WorkBuddy's `workbuddy.db` beside one `projects` folder,
    // PI-Desktop's `pi.sqlite` beside one `sessions` folder.
    template <typename Value>
    struct Store {
        std::string path;
        std::map<std::string, Value> (*read)(const std::string&, const std::vector<std::string>&) = nullptr;
        std::optional<Stamp> stamp, walStamp;
        std::map<std::string, Value> values;
        std::set<std::string> queried;
        bool refresh(const std::set<std::string>& sessions);
    };

    std::map<std::string, Config> configs_;
    std::map<std::string, Store<ExecutionModes>> stores_;
    // By the database's path.
    std::map<std::string, Store<session_modes::PiDesktopSession>> piDesktop_;
    // Settings file → its values; root → its settings file.
    std::map<std::string, Gemini> gemini_;
    std::map<std::string, std::string> geminiRoots_;
};

}  // namespace agentspeed
