#pragma once

#include <cstddef>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "agentspeed/alma.hpp"
#include "agentspeed/codex_homes.hpp"
#include "agentspeed/devin.hpp"
#include "agentspeed/hermes.hpp"
#include "agentspeed/location_lists.hpp"
#include "agentspeed/minimax.hpp"
#include "agentspeed/model.hpp"
#include "agentspeed/openbitfun.hpp"
#include "agentspeed/qoder.hpp"
#include "agentspeed/root_family.hpp"

// METRICS 2: where every source keeps its data, from the environment, the home folder and the user's settings.
namespace agentspeed {

// Reads one environment variable; nullopt or empty means unset.
using Environment = std::function<std::optional<std::string>(const std::string&)>;
Environment processEnvironment();
std::string userHome(const Environment& environment);
class TimeZone;
// This computer's zone: $TZ, else /etc/localtime, else UTC.
std::shared_ptr<const TimeZone> localZone(const Environment& environment);

namespace paths {

std::string expandHome(const std::string& path, const std::string& home);
// Blank → empty; relative → against the working folder; `.`/`..` resolved, no trailing separator.
std::string normalizeRoot(const std::optional<std::string>& root);

std::vector<std::string> ompRoots(const Environment& environment, const std::string& home);
std::string ompDefaultRoot(const Environment& environment, const std::string& home);
std::string piDefaultRoot(const Environment& environment, const std::string& home);
// Pi's own roots: the default one, then its custom session folder.
std::vector<std::string> piOwnRoots(const Environment& environment, const std::string& home);
// Where PI-Desktop keeps its data (METRICS 4.13): `$PI_DESKTOP_DATA_DIR` when it is an absolute path, else the folder its
// relocation pointer names (`PI-Desktop/storage-location.json` in Electron's app data folder), else `~/.pi-desktop`.
struct PiDesktopHome {
    std::string chosen, pointer, fallback;

    static PiDesktopHome of(const Environment& environment, const std::string& home);
    // `<data>/sessions`. The pointer is read at every call: the data can move while the app runs.
    std::string sessionsNow() const;
};
std::string piDesktopRoot(const Environment& environment, const std::string& home);
// Every root of Pi's automatic entry: its own, then PI-Desktop's.
std::vector<std::string> piRoots(const Environment& environment, const std::string& home);
// `pi.sqlite` beside the folder of a PI-Desktop transcript.
std::string piDesktopDatabaseOf(const std::string& transcript);
// The root a user location of Pi names: the `sessions` folder of a PI-Desktop data folder, which holds `pi.sqlite`, else
// the location itself.
std::string piRootOf(const std::string& location);
// omp roots that are neither a Pi root nor inside one (METRICS 4.7).
std::vector<std::string> withoutPi(const std::vector<std::string>& omp, const std::vector<std::string>& pi);

std::vector<std::string> openClawStateFolders(const Environment& environment, const std::string& home);
std::vector<std::string> openClawDatabases(const std::string& root);
std::vector<std::string> openClawDatabases(const std::vector<std::string>& roots);
std::vector<std::string> openClawCodexRoots(const std::vector<std::string>& databases);
bool openClawExists(const std::string& root);

std::string workBuddyProjectsOf(const std::string& dataOrProjects);
std::string workBuddyDataFolderOf(const std::string& dataOrProjects);

std::vector<std::string> antigravityStores(const std::string& geminiFolder, const std::optional<std::string>& setting);
// The automatic entry's stores (METRICS 2, 4.8): the native stores of `<home>/.gemini`, then T3 Code's.
std::vector<std::string> antigravityAutomaticStores(const Environment& environment, const std::string& home);
// T3 Code's base folder `<t3>` (METRICS 4.8): $T3CODE_HOME trimmed, `~` expanded, when absolute (else nullopt); unset or
// blank, `~/.t3`.
std::optional<std::string> t3CodeHome(const Environment& environment, const std::string& home);
// Orca's `<data>` folder (METRICS 2, 4.8): `$XDG_CONFIG_HOME` trimmed when not blank, else `~/.config`.
std::string orcaDataFolder(const Environment& environment, const std::string& home);
// Orca's session folder `<data>/orca/agy-sessions` (METRICS 2, 4.8): the automatic entry's root after the stores, whether
// or not it exists, whose slots are stores.
std::string orcaSessionFolder(const Environment& environment, const std::string& home);
std::string antigravityConversationsOf(const std::string& storeOrFolder);
bool isAntigravityBackupStore(const std::string& storeOrFolder);
bool isAntigravityDatabaseName(std::string_view name);
std::string antigravityDatabaseOf(const std::string& path);
// `config/config.json` in the folder that holds an Antigravity store (EXECUTION-MODES, Configured values).
std::string antigravityConfigOf(const std::string& conversations);
// Gemini CLI's user settings: next to the `tmp` folder of a root, else `<home>/.gemini/settings.json`, where `<home>` is
// $GEMINI_CLI_HOME or the user's home (METRICS 2).
std::string geminiSettingsOf(const std::vector<std::string>& roots, const Environment& environment, const std::string& home);

}  // namespace paths

// The root a user location names (METRICS 2, last column): an Antigravity store's `conversations`, a WorkBuddy data
// folder's `projects`, a Kimi Code CLI or Grok Build data directory's `sessions`, a `.factory` folder's `sessions`, a
// Qoder CLI, CodeBuddy Code or Command Code config folder's `projects`, a PI-Desktop data folder's `sessions`; any other
// location is the root itself.
std::string userRoot(const std::string& path, RootFamily family);

// A Hermes Agent root (METRICS 2, 4.15): the automatic home, or a user location (a home or one `logs` folder).
using HermesRoot = hermes::Root;

// What the location lists read now (METRICS 2.1): per source the union of its entries' roots, in list order, each once.
struct SourceLocations {
    std::vector<std::string> codexRoots, claudeRoots, dshRoots, geminiRoots, ompRoots, antigravityRoots, workBuddyRoots,
        workBuddyAiRoots, kimiRoots, grokBuildRoots, piRoots, droidRoots, qoderCliRoots, codeBuddyCodeRoots, commandCodeRoots;
    // Where Orca keeps its Codex homes (METRICS 4.2), whatever Codex's list says; `codexRoots` leaves them out.
    paths::OrcaCodexFolders orcaCodex;
    // One root per database: a root naming the database file of an earlier root is left out.
    std::vector<std::string> openCodeRoots, zcodeRoots;
    // PI-Desktop's home while Pi's list holds the automatic entry, and the place of its folder among `piRoots`, which leaves
    // it out: after Pi's own roots (METRICS 4.13).
    std::optional<paths::PiDesktopHome> piDesktop;
    std::size_t piDesktopPlace = 0;
    // OpenClaw's roots as resolved (the state folders found, then the user locations), and the user locations alone.
    std::vector<std::string> openClawRoots, openClawUserRoots;
    std::vector<HermesRoot> hermesRoots;
    // Devin's roots (METRICS 4.17): the automatic entry's database, then the user locations, each named once.
    std::vector<devin::Root> devinRoots;
    // Qoder IDE's roots (METRICS 4.18): each edition's database of the automatic entry, then the user locations.
    std::vector<qoder::Root> qoderRoots;
    // OpenBitFun's roots (METRICS 4.21): the automatic entry's ledger and home, then the user locations, each once.
    std::vector<openbitfun::Root> openBitFunRoots;
    // MiniMax Code's roots (METRICS 4.24): the automatic entry's data folder and profile folders, then the user locations.
    std::vector<minimax::Root> miniMaxRoots;
    // Alma's data folders (METRICS 4.25): the automatic entry's, the desktop app's before the server's, then the user
    // locations.
    std::vector<std::string> almaRoots;
    // Gemini CLI's `settings.json` of each root (EXECUTION-MODES, Configured values).
    std::map<std::string, std::string> geminiSettings;
    // Orca's session folder (METRICS 4.8), one of the Antigravity roots while that list holds the automatic entry, and
    // agy's own `~/.gemini/config/config.json`, whose configured value its chats take (Orca passes no `--gemini-dir`);
    // both empty otherwise.
    std::string orcaSessions, orcaConfig;
    // The list holds the automatic entry, so roots it finds later (omp profiles, Pi's custom session folder, OpenClaw's
    // state folders and agent-scoped Codex homes) are read too.
    bool codexAutomatic = true, ompAutomatic = true, piAutomatic = true, openClawAutomatic = true;

    static SourceLocations resolve(const LocationLists& lists, const Environment& environment, const std::string& home);
    // The default location as Settings names it (WorkBuddy: the data folder; OpenCode, ZCode, Devin, Qoder IDE: the
    // database's folder; OpenBitFun: the ledger; MiniMax Code: the data folder; Alma: the desktop app's data folder).
    static std::string defaultRoot(SourceKind source, const Environment& environment, const std::string& home);

    // Transcript roots in family order and list order, each path once per family; an omp root under a Pi root is Pi's.
    // Codex's automatic entry adds the agent-scoped Codex home of every OpenClaw agent database found now and Orca's homes
    // (those there now, or `orca` as found before), Pi's the folder PI-Desktop uses now.
    std::vector<std::pair<RootFamily, std::string>> fileRoots() const { return fileRoots(orcaCodex.homesNow()); }
    std::vector<std::pair<RootFamily, std::string>> fileRoots(const paths::OrcaCodexHomes& orca) const;
    // Codex's roots in list order, each once: the automatic entry's — the default root, the agent-scoped home of every agent
    // database under `openClaw`, Orca's —, then the user locations.
    std::vector<std::string> codexRootsWith(const std::vector<std::string>& openClaw, const paths::OrcaCodexHomes& orca) const;
    // Whether Orca alone names this Codex root: it leaves the list when that home is gone.
    bool isOrcaOnly(const std::string& root, const paths::OrcaCodexHomes& orca) const;
    // Whether PI-Desktop alone names this Pi root: only the folder in force is read, the one its data left is a backup.
    bool isPiDesktopOnly(const std::string& root) const;
    // How a root of fileRoots() holds its files: Orca's session folder as stores, one per slot.
    RootLayout layoutOf(RootFamily family, const std::string& root) const;
    // OpenClaw's roots now: the state folders found while the list holds the automatic entry, then the user locations.
    std::vector<std::string> openClawRootsNow(const Environment& environment, const std::string& home) const;
    std::vector<std::string> hermesFolders() const;
    // Both read the same roots and databases with the same settings files: switching needs no new reading.
    bool readsSame(const SourceLocations& other) const;
};

// The automatic entry's roots of a list (METRICS 2.1 Entries); Codex's include OpenClaw's agent-scoped Codex homes and
// Orca's.
std::vector<std::string> automaticRoots(RootFamily list, const LocationLists& lists, const Environment& environment,
                                        const std::string& home);
// The keys of what a list's automatic entry reads now (Editing 3 and 4).
AutomaticKeys automaticKeys(RootFamily list, const LocationLists& lists, const Environment& environment, const std::string& home);

}  // namespace agentspeed
