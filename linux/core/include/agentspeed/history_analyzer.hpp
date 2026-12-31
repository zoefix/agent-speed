#pragma once

#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "agentspeed/alma_history.hpp"
#include "agentspeed/devin_history.hpp"
#include "agentspeed/discovery.hpp"
#include "agentspeed/minimax_history.hpp"
#include "agentspeed/openbitfun_history.hpp"
#include "agentspeed/qoder_history.hpp"
#include "agentspeed/droid.hpp"
#include "agentspeed/history.hpp"
#include "agentspeed/history_store.hpp"
#include "agentspeed/locations.hpp"
#include "agentspeed/unpriced.hpp"

namespace agentspeed::pricing {
class PriceBook;
}

namespace agentspeed::history {

struct Report {
    int filesDiscovered = 0;
    int filesPlanned = 0;
    int filesAnalyzed = 0;
    std::int64_t bytesAnalyzed = 0;
    int sessionsAnalyzed = 0;
    int filesUnreadable = 0;
    bool cancelled = false;
};

// METRICS 8: analyses every discovered file of every enabled source with the parsers of section 4 over whole files,
// in startup order, and keeps per-file contributions; unchanged files are skipped.
class Analyzer {
public:
    // The parsers' analysis version: a change re-analyses every file.
    // 2: task records; 3: performance records instead (METRICS 6.11); 4: the effort and speed breakdowns
    // (EXECUTION-MODES); 5: the effort and speed of omp, OpenClaw, Kimi, ZCode, Antigravity and Droid responses;
    // 6: Grok Build reasoning counted apart from its output (METRICS 4.12); 7: the measured attempts of WorkBuddy calls
    // (METRICS 4.9), which change their duration and `firstMs`; 8: PI-Desktop's transcripts in the Pi source (METRICS 4.13).
    static constexpr int kVersion = 8;

    Analyzer(Store& store, std::shared_ptr<pricing::PriceBook> prices, std::shared_ptr<const TimeZone> hermesZone = nullptr);

    // `zoneId` names the zone the days are labelled in; a change re-analyses everything. `progress` hears the files
    // analysed so far and the files planned.
    Report run(const SourceLocations& locations, const std::set<SourceKind>& enabled, std::shared_ptr<const TimeZone> zone,
               const std::string& zoneId, const std::function<bool()>& cancelled = {},
               const std::function<void(int, int)>& progress = {});
    // Day rows, by day then source id; live peaks raise the stored ones.
    std::vector<DailyUsage> days(const std::set<SourceKind>* sources = nullptr, const std::map<std::string, double>* livePeaks = nullptr) const;
    bool recordPeaks(const std::map<std::string, double>& peaks);
    // Every stored performance record (METRICS 6.11): per file, day, source and raw model; a day's record of a
    // (source, model) is the sum over files.
    std::vector<perf::DayRecord> perfRecords(const std::set<SourceKind>* sources = nullptr) const;
    // METRICS 9.10 Reading: the unpriced facts of every stored contribution, merged per (day, source).
    std::vector<unpriced::Part> unpricedParts(const std::set<SourceKind>* sources = nullptr) const;
    // QUOTAS 10.3: every stored file's estimate responses that ended and lines written at or after `sinceMs`, by path
    // then as stored.
    EstimateFile estimateSpend(std::int64_t sinceMs) const;
    void clear();
    pricing::PriceBook& prices() { return *prices_; }

private:
    struct Planned {
        std::string path, root;
        RootFamily family;
        std::int64_t size, writeNs, identity;
        const StoredFile* previous;
    };
    // One date of an OpenBitFun ledger or an Alma database.
    struct DatedWork {
        // The entry's store key: `<path>#<D>`.
        std::string key;
        std::vector<ParsedResponse> responses;
        std::int64_t size = 0, modified = 0;
        // The date's agent entries as stored.
        std::vector<std::string> agents;
    };
    // The stored agent entries of a source's dates, by the date's key.
    using DatedAgents = std::map<std::string, std::vector<const StoredFile*>>;
    void saveBindings();
    void flush(std::vector<std::pair<StoredFile*, std::vector<std::uint64_t>>>& pending);
    struct Work;
    // Folders with their files.
    using Listing = std::vector<std::pair<std::string, std::vector<discovery::DiscoveredFile>>>;
    Listing rollouts(const std::vector<std::string>& roots, const paths::OrcaCodexFolders& orca) const;
    void planFiles(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planOpenCode(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, const std::string& zoneId, Work& work,
                      Report& report);
    void planZCode(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, const std::string& zoneId, Work& work,
                   Report& report);
    void planOpenClaw(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planHermes(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planDevin(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planQoder(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planOpenBitFun(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planMiniMax(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    void planAlma(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report);
    DatedAgents datedAgents(SourceKind source) const;
    // The new price table may price responses of the date that have no cost.
    bool repricesDate(const DatedAgents& agents, const std::string& key) const;
    // The date's work; `replaced` gains the entries it had.
    DatedWork datedWork(std::string key, std::vector<ParsedResponse> responses, std::int64_t size, std::int64_t modified, const DatedAgents& agents,
                        std::set<std::int64_t>& replaced) const;
    void analyzeFiles(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report, const std::function<bool()>& cancelled);
    void analyzeOpenClaw(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    void analyzeHermes(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    void analyzeZCode(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    void analyzeOpenCode(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    void analyzeDevin(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    void analyzeQoder(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    // One marker entry per date that owns its keys, and one entry per agent of the date with its contributions, so a day
    // counts an agent once across dates (METRICS 4.21, 4.25 History).
    void analyzeDates(std::vector<DatedWork>& dates, SourceKind source, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    void analyzeMiniMax(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report);
    // One entry per database session (Devin, Qoder IDE); each database owns its calls' keys.
    void analyzeSessions(std::vector<DevinSession>& sessions, const char* family, SourceKind source, KeyLedger& ledger,
                         const DayLabeler& labeler, Report& report);
    void advance(Report& report);
    // The days and the estimate responses of an entry's responses.
    void pruneEstimates();
    void contribute(StoredFile& entry, const std::vector<ParsedResponse>& responses, SourceKind source, const DayLabeler& labeler);
    // `writeNs`: when the file was last written, nullopt when unknown (database sessions).
    bool unchanged(const StoredFile* previous, const std::string& family, std::int64_t size, std::int64_t modified, bool force,
                   std::optional<std::int64_t> writeNs) const;
    bool missesEstimate(const StoredFile& previous, std::optional<std::int64_t> writeNs) const;
    const StoredFile* previousOf(const std::string& path) const;
    StoredFile& keep(StoredFile file, std::vector<std::uint64_t> owned);
    std::map<std::string, droid::SidecarSignature> droidUnreadableParents_;
    DevinPlanner devinPlanner_;
    QoderPlanner qoderPlanner_;
    OpenBitFunPlanner openBitFunPlanner_;
    MiniMaxPlanner miniMaxPlanner_;
    AlmaPlanner almaPlanner_;

    Store& store_;
    std::shared_ptr<pricing::PriceBook> prices_;
    std::shared_ptr<const TimeZone> hermesZone_;
    std::map<std::string, StoredFile> entries_;
    std::map<std::string, double> peaks_;
    std::vector<std::pair<StoredFile*, std::vector<std::uint64_t>>> pending_;
    bool repricing_ = false;
    // QUOTAS 10.3: the start of the estimate's 8 days, from the run's wall-clock start.
    std::int64_t estimateSinceMs_ = 0;
    std::function<void(int, int)> progress_;
};

}  // namespace agentspeed::history
