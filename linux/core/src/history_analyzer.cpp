#include "agentspeed/history_analyzer.hpp"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <fstream>

#include "agentspeed/codex_parser.hpp"
#include "agentspeed/discovery.hpp"
#include "agentspeed/droid.hpp"
#include "agentspeed/fs_util.hpp"
#include "agentspeed/harness.hpp"
#include "agentspeed/hermes.hpp"
#include "agentspeed/json.hpp"
#include "agentspeed/openclaw.hpp"
#include "agentspeed/opencode.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/pricing.hpp"
#include "agentspeed/rollout_names.hpp"
#include "agentspeed/sqlite.hpp"
#include "agentspeed/tailer.hpp"
#include "agentspeed/actions.hpp"
#include "agentspeed/perf_history.hpp"
#include "agentspeed/tz.hpp"
#include "agentspeed/zcode.hpp"

namespace agentspeed::history {

namespace {

constexpr const char* kOpenCodeFamily = "opencode";
constexpr const char* kZCodeFamily = "zcode";
constexpr const char* kOpenClawFamily = "openclaw";
constexpr const char* kOpenClawDatabaseFamily = "openclawDatabase";
constexpr const char* kHermesFamily = "hermes";
constexpr const char* kHermesLogFamily = "hermesLog";
constexpr const char* kDevinFamily = "devin";
constexpr const char* kQoderFamily = "qoder";
constexpr const char* kOpenBitFunFamily = "openbitfun";
constexpr const char* kOpenBitFunAgentFamily = "openbitfunAgent";
constexpr const char* kMiniMaxFamily = "minimaxCode";
constexpr const char* kAlmaFamily = "alma";
constexpr const char* kAlmaAgentFamily = "almaAgent";

// A source stored by date: the family of the marker entry that owns a date's keys, and of the entries of its agents.
struct DatedFamilies {
    const char* marker;
    const char* agent;
};
DatedFamilies datedFamilies(SourceKind source) {
    if (source == SourceKind::Alma) return {kAlmaFamily, kAlmaAgentFamily};
    return {kOpenBitFunFamily, kOpenBitFunAgentFamily};
}

// The date's key and the agent id of the agent entry `<path>#YYYY-MM-DD|<agent id>`.
std::optional<std::pair<std::string, std::string>> datedAgentEntry(const std::string& path) {
    for (auto at = path.find('#'); at != std::string::npos; at = path.find('#', at + 1)) {
        if (at + 11 >= path.size() || path[at + 11] != '|' || !pricing::UtcDay::isDateText(std::string_view(path).substr(at + 1, 10))) continue;
        return std::make_pair(path.substr(0, at + 11), path.substr(at + 12));
    }
    return std::nullopt;
}

const char* familyName(RootFamily family) {
    switch (family) {
        case RootFamily::Codex: return "Codex";
        case RootFamily::Claude: return "Claude";
        case RootFamily::DeepSeek: return "DeepSeek";
        case RootFamily::Gemini: return "Gemini";
        case RootFamily::Omp: return "Omp";
        case RootFamily::Antigravity: return "Antigravity";
        case RootFamily::WorkBuddy: return "WorkBuddy";
        case RootFamily::WorkBuddyAi: return "WorkBuddyAi";
        case RootFamily::OpenCode: return "OpenCode";
        case RootFamily::ZCode: return "ZCode";
        case RootFamily::Kimi: return "Kimi";
        case RootFamily::GrokBuild: return "GrokBuild";
        case RootFamily::Pi: return "Pi";
        case RootFamily::OpenClaw: return "OpenClaw";
        case RootFamily::Hermes: return "Hermes";
        case RootFamily::Droid: return "Droid";
        case RootFamily::Devin: return "Devin";
        case RootFamily::Qoder: return "Qoder";
        case RootFamily::QoderCli: return "QoderCli";
        case RootFamily::CodeBuddyCode: return "CodeBuddyCode";
        case RootFamily::OpenBitFun: return "OpenBitFun";
        case RootFamily::CommandCode: return "CommandCode";
        case RootFamily::MiniMaxCode: return "MiniMaxCode";
        case RootFamily::Alma: return "Alma";
    }
    return "?";
}

bool familyEnabled(RootFamily family, const std::set<SourceKind>& enabled) {
    if (family == RootFamily::Claude) return enabled.contains(SourceKind::ClaudeCode) || enabled.contains(SourceKind::ClaudeDesktop);
    for (const auto kind : enabled) {
        if (familyOf(kind) == family && kind != SourceKind::ClaudeCode && kind != SourceKind::ClaudeDesktop) return true;
    }
    return false;
}

// The latest version of each response key of one file; Claude's updates merge into the first emission.
engine::Response engineOf(const ParsedResponse& r) {
    engine::Response e;
    e.key = r.key;
    e.agentId = r.agentId;
    e.source = r.source;
    e.model = r.model;
    e.startMs = r.startMs;
    e.endMs = r.endMs;
    e.firstMs = r.firstMs;
    e.input = r.tokens.input;
    e.cachedInput = r.tokens.cachedInput;
    e.output = r.tokens.output;
    e.reasoning = r.tokens.reasoning;
    e.final = r.final;
    return e;
}

// The performance records of responses in the order they were emitted (sources without a response update order).
std::vector<perf::DayRecord> emittedRecords(const std::vector<ParsedResponse>& responses, SourceKind source, const DayLabeler& labeler) {
    perf::Recorder recorder([&](std::int64_t ms) { return labeler.label(ms); });
    for (const auto& r : responses) recorder.response(r.agentId, source, engineOf(r));
    return recorder.rows();
}

class Latest : public ResponseSink {
public:
    explicit Latest(bool merge) : merge_(merge) {}
    void onResponse(const ParsedResponse& response, bool completion) override {
        auto it = byKey_.find(response.key);
        if (it == byKey_.end()) {
            order_.push_back(response.key);
            noteMeasured(byKey_.emplace(response.key, response).first->second);
            return;
        }
        if (merge_ && !completion) {
            auto& previous = it->second;
            ParsedResponse merged = previous;
            merged.endMs = std::max(previous.endMs, response.endMs);
            if (response.firstMs) merged.firstMs = std::min(previous.firstMs.value_or(*response.firstMs), *response.firstMs);
            merged.tokens = TokenCounts::max(previous.tokens, response.tokens);
            merged.model = response.model ? response.model : previous.model;
            merged.final = previous.final || response.final;
            merged.fast = previous.fast || response.fast;
            merged.modes = previous.modes.merge(response.modes);
            previous = merged;
            noteMeasured(previous);
            return;
        }
        it->second = response;
        noteMeasured(it->second);
    }
    // METRICS 6.11 Completion order: a tool call completes when its first result is read.
    void action(const work::Action& action) { done_.push_back({{}, action}); }
    // The agent's completions in order, each response with its final values.
    std::vector<perf::DayRecord> perfRecords(const std::string& agentId, SourceKind source, const DayLabeler& labeler,
                                             const std::string* onlyAgent = nullptr) const {
        perf::Recorder recorder([&](std::int64_t ms) { return labeler.label(ms); });
        for (const auto& d : done_) {
            if (d.action) {
                recorder.action(agentId, source, *d.action);
                continue;
            }
            const auto& r = byKey_.at(d.key);
            if (!onlyAgent || r.agentId == *onlyAgent) recorder.response(r.agentId, source, engineOf(r));
        }
        return recorder.rows();
    }
    std::vector<ParsedResponse> items() const {
        std::vector<ParsedResponse> out;
        out.reserve(order_.size());
        for (const auto& key : order_) out.push_back(byKey_.at(key));
        return out;
    }

private:
    struct Done {
        std::string key;
        std::optional<work::Action> action;
    };
    // A response completes at the upsert that first makes it measured.
    void noteMeasured(const ParsedResponse& r) {
        if (measured_.contains(r.key) || !r.final || !engine::interval(engineOf(r))) return;
        measured_.insert(r.key);
        done_.push_back({r.key, std::nullopt});
    }

    bool merge_;
    std::vector<std::string> order_;
    std::map<std::string, ParsedResponse> byKey_;
    std::set<std::string> measured_;
    std::vector<Done> done_;
};

// The text of a JSON value without the whitespace between its tokens.
std::string compactJson(std::string_view raw) {
    std::string out;
    out.reserve(raw.size());
    bool inString = false, escaped = false;
    for (const char c : raw) {
        if (inString) {
            if (escaped) {
                escaped = false;
            } else if (c == '\\') {
                escaped = true;
            } else if (c == '"') {
                inString = false;
            }
        } else if (c == ' ' || c == '\t' || c == '\n' || c == '\r') {
            continue;
        } else if (c == '"') {
            inString = true;
        }
        out += c;
    }
    return out;
}

std::string estimateTag() { return "|e" + std::to_string(EstimateFile::kVersion); }

std::int64_t droidIdentity(const discovery::DiscoveredFile& file) {
    const auto parent = droid::parentOfTranscript(file.path);
    const auto text = std::to_string(file.length) + ":" + std::to_string(file.writeNs) + "|" + droid::stampText(droid::sidecarOf(file.path)) +
                      "|" + (parent ? droid::stampText(droid::siblingSidecar(file.path, *parent)) : std::string("-"));
    return static_cast<std::int64_t>(fnv1a(text));
}

}  // namespace

struct Analyzer::Work {
    std::vector<Planned> files;
    // METRICS 2.1 History: every database of the list in list order, keyed by its path; `skip` holds the sessions
    // an earlier database of the list provides.
    struct OpenCodeWork {
        std::string path, metaKey, identity;
        std::set<std::string> skip;
        bool done = false;
    };
    std::vector<OpenCodeWork> openCode;
    struct ZCodeWork {
        std::string path;
        std::int64_t size = 0, modified = 0;
        std::set<std::string> skip;
        std::string metaKey, identity;
        bool done = false;
    };
    std::vector<ZCodeWork> zcode;
    struct OpenClawWork {
        std::string path;
        sqlite::DatabaseStamp stamp;
    };
    std::vector<OpenClawWork> openClaw;
    struct HermesWork {
        std::string folder, path, marker;
        std::int64_t size = 0, writeNs = 0;
    };
    std::vector<HermesWork> hermes;
    std::vector<DevinSession> devin;
    std::vector<QoderSession> qoder;
    std::vector<MiniMaxSession> miniMax;
    std::vector<DatedWork> openBitFun, alma;
    std::set<std::int64_t> replaced;
};

Analyzer::Analyzer(Store& store, std::shared_ptr<pricing::PriceBook> prices, std::shared_ptr<const TimeZone> hermesZone)
    : store_(store), prices_(std::move(prices)), hermesZone_(std::move(hermesZone)) {
    entries_ = store_.loadFiles();
    peaks_ = store_.peaks();
    for (const auto& [version, data] : store_.priceTables()) {
        if (prices_->table(version)) continue;
        if (auto table = pricing::PriceTable::load(data); table && table->version() == version) prices_->add(table);
    }
    prices_->restore(store_.priceBindings());
    saveBindings();
}

void Analyzer::saveBindings() {
    const auto bindings = prices_->takeNewBindings();
    if (bindings.empty()) return;
    store_.savePriceBindings(bindings, [&](int version) {
        const auto table = prices_->table(version);
        return table ? table->data() : std::string();
    });
}

const StoredFile* Analyzer::previousOf(const std::string& path) const {
    const auto it = entries_.find(path);
    return it == entries_.end() ? nullptr : &it->second;
}

bool Analyzer::unchanged(const StoredFile* previous, const std::string& family, std::int64_t size, std::int64_t modified, bool force,
                         std::optional<std::int64_t> writeNs) const {
    return previous && !force && previous->version == kVersion && previous->family == family && previous->size == size &&
           previous->modified == modified && !(repricing_ && previous->hasUnpriced()) && !missesEstimate(*previous, writeNs);
}

// QUOTAS 10.3: a file stored without its estimate spend is analysed once more when it may hold spend of the last 8 days.
bool Analyzer::missesEstimate(const StoredFile& previous, std::optional<std::int64_t> writeNs) const {
    if (previous.estimate.version == EstimateFile::kVersion) return false;
    if (writeNs && *writeNs / 1'000'000 >= estimateSinceMs_) return true;
    // A stored day that may hold such a response, whatever zone labelled it.
    const auto firstDay = pricing::UtcDay(estimateSinceMs_ - 86'400'000).label();
    return std::any_of(previous.days.begin(), previous.days.end(), [&](const auto& day) { return day.first.day >= firstDay; });
}

void Analyzer::contribute(StoredFile& entry, const std::vector<ParsedResponse>& responses, SourceKind source, const DayLabeler& labeler) {
    entry.days = contributionsOf(responses, source, labeler, *prices_);
    entry.estimate.responses = estimateResponsesOf(responses, source, labeler, *prices_, estimateSinceMs_);
}

// The store holds months of shares and an app runs for weeks; only the days that still count stay in memory.
void Analyzer::pruneEstimates() {
    for (auto& [path, entry] : entries_) {
        auto& responses = entry.estimate.responses;
        auto& lines = entry.estimate.lines;
        if (std::erase_if(responses, [&](const auto& r) { return r.endMs < estimateSinceMs_; })) responses.shrink_to_fit();
        if (std::erase_if(lines, [&](const auto& l) { return l.ts < estimateSinceMs_; })) lines.shrink_to_fit();
        if (lines.empty()) entry.estimate.creators.clear();
    }
}

EstimateFile Analyzer::estimateSpend(std::int64_t sinceMs) const {
    EstimateFile out;
    out.version = EstimateFile::kVersion;
    for (const auto& [path, entry] : entries_) {
        for (const auto& r : entry.estimate.responses) {
            if (r.endMs >= sinceMs) out.responses.push_back(r);
        }
        for (const auto& l : entry.estimate.lines) {
            if (l.ts >= sinceMs) out.lines.push_back(l);
        }
        out.creators.insert(entry.estimate.creators.begin(), entry.estimate.creators.end());
    }
    return out;
}

std::vector<perf::DayRecord> Analyzer::perfRecords(const std::set<SourceKind>* sources) const {
    std::vector<perf::DayRecord> out;
    for (const auto& [path, file] : entries_) {
        for (const auto& r : file.perf) {
            if (!sources || sources->contains(r.source)) out.push_back(r);
        }
    }
    return out;
}

std::vector<unpriced::Part> Analyzer::unpricedParts(const std::set<SourceKind>* sources) const {
    std::vector<unpriced::Part> parts;
    for (const auto& [path, entry] : entries_) {
        for (const auto& [key, day] : entry.days) {
            if (sources && !sources->contains(key.source)) continue;
            unpriced::Stored stored;
            stored.fileVersion = entry.version;
            stored.requests = day.requests;
            stored.unpriced = day.unpricedRequests;
            for (const auto& [model, totals] : day.models) {
                if (totals.unpricedRequests && *totals.unpricedRequests > 0) stored.models[model] = *totals.unpricedRequests;
            }
            for (const auto& [fact, n] : day.unpriced) stored.side.push_back({fact.model, fact.provider, fact.fast, n, entry.version});
            auto part = unpriced::readPart(stored);
            part.day = key.day;
            part.source = key.source;
            parts.push_back(std::move(part));
        }
    }
    return unpriced::mergeParts(parts);
}

void Analyzer::advance(Report& report) {
    ++report.filesAnalyzed;
    if (progress_) progress_(report.filesAnalyzed, report.filesPlanned);
}

StoredFile& Analyzer::keep(StoredFile file, std::vector<std::uint64_t> owned) {
    if (const auto* previous = previousOf(file.path)) file.id = previous->id;
    file.estimate.version = EstimateFile::kVersion;
    auto& stored = entries_[file.path] = std::move(file);
    pending_.emplace_back(&stored, std::move(owned));
    return stored;
}

void Analyzer::flush(std::vector<std::pair<StoredFile*, std::vector<std::uint64_t>>>& pending) {
    if (pending.empty()) return;
    store_.save(pending);
    saveBindings();
    pending.clear();
}

Report Analyzer::run(const SourceLocations& locations, const std::set<SourceKind>& enabled, std::shared_ptr<const TimeZone> zone,
                     const std::string& zoneId, const std::function<bool()>& cancelled, const std::function<void(int, int)>& progress) {
    Report report;
    const auto now = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
    estimateSinceMs_ = static_cast<std::int64_t>(now) - kEstimateKeepMs;
    pruneEstimates();
    const bool zoneChanged = !entries_.empty() && store_.meta("timeZone") != zoneId;
    // A new current table: a new version, or its version in a higher schema (METRICS 9.7).
    const auto current = prices_->current();
    const auto priceVersion = std::to_string(current->version()) + " schema " + std::to_string(current->schema());
    repricing_ = !entries_.empty() && store_.meta("priceTableVersion") != priceVersion;
    Work work;
    planFiles(locations, enabled, zoneChanged, work, report);
    planOpenClaw(locations, enabled, zoneChanged, work, report);
    planHermes(locations, enabled, zoneChanged, work, report);
    planZCode(locations, enabled, zoneChanged, zoneId, work, report);
    planOpenCode(locations, enabled, zoneChanged, zoneId, work, report);
    planDevin(locations, enabled, zoneChanged, work, report);
    planQoder(locations, enabled, zoneChanged, work, report);
    planOpenBitFun(locations, enabled, zoneChanged, work, report);
    planMiniMax(locations, enabled, zoneChanged, work, report);
    planAlma(locations, enabled, zoneChanged, work, report);
    report.filesPlanned = static_cast<int>(work.files.size() + work.openClaw.size() + work.hermes.size() + work.zcode.size() +
                                           work.openCode.size() + work.devin.size() + work.qoder.size() + work.openBitFun.size() +
                                           work.miniMax.size() + work.alma.size());
    progress_ = progress;
    struct Reset {
        std::function<void(int, int)>& progress;
        ~Reset() { progress = nullptr; }
    } reset{progress_};
    if (progress_) progress_(0, report.filesPlanned);

    KeyLedger ledger;
    store_.loadKeys(ledger, work.replaced);
    const DayLabeler labeler(zone);
    try {
        analyzeFiles(work, ledger, labeler, report, cancelled);
        if (!report.cancelled) analyzeOpenClaw(work, ledger, labeler, report);
        if (!report.cancelled) analyzeHermes(work, ledger, labeler, report);
        if (!report.cancelled) analyzeZCode(work, ledger, labeler, report);
        if (!report.cancelled) analyzeOpenCode(work, ledger, labeler, report);
        if (!report.cancelled) analyzeDevin(work, ledger, labeler, report);
        if (!report.cancelled) analyzeQoder(work, ledger, labeler, report);
        if (!report.cancelled) analyzeDates(work.openBitFun, SourceKind::OpenBitFun, ledger, labeler, report);
        if (!report.cancelled) analyzeMiniMax(work, ledger, labeler, report);
        if (!report.cancelled) analyzeDates(work.alma, SourceKind::Alma, ledger, labeler, report);
    } catch (...) {
        flush(pending_);
        throw;
    }
    flush(pending_);
    saveBindings();
    if (!report.cancelled) {
        store_.setMeta("timeZone", zoneId);
        store_.setMeta("priceTableVersion", priceVersion);
        for (const auto& database : work.openCode) {
            if (database.done) store_.setMeta(database.metaKey, database.identity);
        }
        for (const auto& database : work.zcode) {
            if (database.done) store_.setMeta(database.metaKey, database.identity);
        }
    }
    return report;
}

// The rollouts of every Codex home, its archive after its sessions. A file with several names is analysed under the one that
// has stored contributions (METRICS 4.2 Same file); a home's archive is no second home.
Analyzer::Listing Analyzer::rollouts(const std::vector<std::string>& roots, const paths::OrcaCodexFolders& orca) const {
    Listing found;
    const auto add = [&](const std::string& folder) {
        found.emplace_back(folder, discovery::enumerate(folder, RootFamily::Codex, RootLayout::Family, discovery::kUnlimited));
    };
    std::size_t homes = 0;
    for (const auto& root : roots) {
        if (fsx::isDirectory(root)) {
            add(root);
            ++homes;
        }
        const auto parent = fsx::parentOf(root);
        if (parent.empty()) continue;
        // In Orca's folders no link is followed: a linked archive is read where it lies.
        const auto archive = fsx::join(parent, "archived_sessions");
        if (orca.holds(root) ? fsx::isPlainDirectory(archive) : fsx::isDirectory(archive)) add(archive);
    }
    if (homes < 2) return found;
    std::vector<const RolloutNames::Files*> compared;
    for (const auto& [folder, files] : found) compared.push_back(&files);
    RolloutNames names;
    names.update(compared, [this](const discovery::DiscoveredFile& file) { return previousOf(file.path) != nullptr; });
    for (auto& [folder, files] : found) names.removeAliases(files);
    return found;
}

void Analyzer::planFiles(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    std::set<std::string> seen;
    std::map<RootFamily, std::set<std::string>> resolved;
    const auto plan = [&](RootFamily family, const std::string& folder, const std::vector<discovery::DiscoveredFile>& files) {
        for (const auto& file : files) {
            if (!seen.insert(file.path).second) continue;
            ++report.filesDiscovered;
            const auto modified = family == RootFamily::Droid ? droidIdentity(file) : file.writeNs;
            const auto* previous = previousOf(file.path);
            if (unchanged(previous, familyName(family), file.length, modified, force, file.writeNs)) continue;
            if (previous) work.replaced.insert(previous->id);
            work.files.push_back({file.path, folder, family, file.length, file.writeNs, modified, previous});
        }
    };
    std::vector<std::string> codexRoots;
    std::vector<std::pair<RootFamily, std::string>> others;
    for (const auto& [family, root] : locations.fileRoots()) {
        if (!familyEnabled(family, enabled) || root.empty()) continue;
        // A root that resolves to an earlier root's folder is read once (METRICS 2.1 Reading).
        const bool exists = fsx::isDirectory(root);
        if (exists && !resolved[family].insert(resolvedPath(root)).second) continue;
        if (family == RootFamily::Codex) {
            codexRoots.push_back(root);
        } else if (exists) {
            others.emplace_back(family, root);
        }
    }
    for (const auto& [folder, files] : rollouts(codexRoots, locations.orcaCodex)) plan(RootFamily::Codex, folder, files);
    for (const auto& [family, root] : others) {
        plan(family, root, discovery::enumerate(root, family, locations.layoutOf(family, root), discovery::kUnlimited));
    }
    std::sort(work.files.begin(), work.files.end(), [](const Planned& a, const Planned& b) {
        return a.writeNs != b.writeNs ? a.writeNs < b.writeNs : a.path < b.path;
    });
}

void Analyzer::analyzeFiles(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report, const std::function<bool()>& cancelled) {
    for (const auto& file : work.files) {
        if (cancelled && cancelled()) {
            report.cancelled = true;
            return;
        }
        auto parser = makeParser(file.family, file.path, file.root, ledger);
        auto tailer = makeTailer(file.family, file.path);
        // The Claude parser's updates merge into the first emission (Qoder CLI is read by it too).
        Latest sink(file.family == RootFamily::Claude || file.family == RootFamily::QoderCli);
        // Every action of the whole file, without the cap (METRICS 6.10 Storage).
        work::ActionReader actions(file.path, 0);
        actions.setResultHandler([&](const work::Action& action) { sink.action(action); });
        if (work::hasActions(parser->source())) parser->setLineObserver(&actions);
        // QUOTAS 10.3: the rate limits of the last 8 days, and who created their rollout.
        std::vector<EstimateLine> lines;
        std::map<std::string, quota::CodexCreator> creators;
        if (auto* codex = dynamic_cast<CodexParser*>(parser.get())) {
            codex->setRateLimitObserver([&lines, &creators, since = estimateSinceMs_](const quota::RateLimitLine& line) {
                if (line.ts < since) return;
                lines.push_back({line.file, line.ts, compactJson(line.limits.raw())});
                if (line.creator) creators.try_emplace(line.file, *line.creator);
            });
        }
        auto* droidParser = dynamic_cast<droid::Parser*>(parser.get());
        TailResult result;
        try {
            if (droidParser) {
                const auto remembered = droidUnreadableParents_.find(file.path);
                if (remembered != droidUnreadableParents_.end()) droidParser->unreadableParent = remembered->second;
            }
            tailer->startAt(0);
            result = tailer->read(*parser, sink);
            if (droidParser) {
                if (droidParser->unreadableParent) {
                    droidUnreadableParents_[file.path] = *droidParser->unreadableParent;
                } else {
                    droidUnreadableParents_.erase(file.path);
                }
                if (droidParser->countersUnknown()) {
                    // The parent's sidecar is unreadable: nothing is stored, the next analysis tries again.
                    ledger.finish(file.path);
                    if (file.previous) store_.loadKeys(ledger, file.previous->id);
                    continue;
                }
                droidParser->finishHistory(sink);
            }
        } catch (...) {
            // Unreadable or vanished: keep what was stored, with its key ownership.
            ledger.abandon();
            ++report.filesUnreadable;
            if (file.previous) store_.loadKeys(ledger, file.previous->id);
            continue;
        }
        StoredFile entry;
        entry.path = file.path;
        entry.family = familyName(file.family);
        entry.size = file.family == RootFamily::Droid ? file.size : result.length;
        entry.modified = file.family == RootFamily::Droid ? file.identity : result.writeNs;
        entry.version = kVersion;
        contribute(entry, sink.items(), parser->source(), labeler);
        entry.estimate.lines = std::move(lines);
        entry.estimate.creators = std::move(creators);
        entry.perf = sink.perfRecords(parser->agentId(), parser->source(), labeler);
        keep(std::move(entry), ledger.finish(parser->agentId()));
        advance(report);
        report.bytesAnalyzed += result.length;
        if (pending_.size() >= 256) flush(pending_);
    }
}

void Analyzer::planOpenCode(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, const std::string& zoneId,
                            Work& work, Report& report) {
    if (!enabled.contains(SourceKind::OpenCode)) return;
    bool reprices = false;
    for (const auto& [p, e] : entries_) reprices |= repricing_ && e.family == kOpenCodeFamily && e.hasUnpriced();
    std::vector<Work::OpenCodeWork> listed;
    std::vector<bool> unchangedAt;
    for (const auto& root : locations.openCodeRoots) {
        const auto path = opencode::Database::databasePath(root);
        const auto database = fsx::statOf(path, true);
        if (!database || !database->regular) continue;
        ++report.filesDiscovered;
        const auto wal = fsx::statOf(path + "-wal", true);
        Work::OpenCodeWork item;
        item.path = path;
        item.metaKey = std::string(kOpenCodeFamily) + ":" + path;
        item.identity = path + "|" + std::to_string(database->length) + ":" + std::to_string(database->writeNs) + "|" +
                        (wal ? std::to_string(wal->length) + ":" + std::to_string(wal->writeNs) : std::string("-")) + "|v" +
                        std::to_string(kVersion) + estimateTag() + "|" + zoneId;
        unchangedAt.push_back(!force && !reprices && store_.meta(item.metaKey) == item.identity);
        listed.push_back(std::move(item));
    }
    const auto changed = std::find(unchangedAt.rbegin(), unchangedAt.rend(), false);
    if (changed == unchangedAt.rend()) return;
    const auto last = static_cast<std::size_t>(std::distance(changed, unchangedAt.rend())) - 1;
    // An unchanged database earlier than a changed one is opened only to learn its sessions.
    std::set<std::string> seen;
    for (std::size_t i = 0; i <= last; ++i) {
        std::vector<opencode::SessionInfo> sessions;
        try {
            sessions = opencode::Database::open(listed[i].path)->sessions();
        } catch (...) {
            // Busy, unreadable or unsupported: analysed on a later run.
            continue;
        }
        auto& item = listed[i];
        item.skip = seen;
        for (const auto& info : sessions) seen.insert(info.id);
        if (unchangedAt[i]) continue;
        for (const auto& info : sessions) {
            if (item.skip.contains(info.id)) continue;
            if (const auto* previous = previousOf(opencode::agentId(info.id)); previous && previous->family == kOpenCodeFamily) {
                work.replaced.insert(previous->id);
            }
        }
        work.openCode.push_back(std::move(item));
    }
}

void Analyzer::analyzeOpenCode(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    for (auto& item : work.openCode) {
        std::unique_ptr<opencode::Database> database;
        try {
            database = opencode::Database::open(item.path);
        } catch (...) {
            ++report.filesUnreadable;
            continue;
        }
        try {
            auto sessions = database->sessions();
            std::sort(sessions.begin(), sessions.end(), [](const auto& a, const auto& b) { return a.id < b.id; });
            for (const auto& info : sessions) {
                if (item.skip.contains(info.id)) continue;
                const auto agent = opencode::agentId(info.id);
                std::map<std::string, ParsedResponse> latest;
                std::vector<std::string> order;
                std::int64_t lastUpdated = 0, rows = 0;
                for (const auto& row : database->sessionRows(info.id)) {
                    ++rows;
                    lastUpdated = std::max(lastUpdated, row.timeUpdated);
                    const auto response = opencode::response(row, info);
                    if (!response) continue;
                    std::string owner;
                    if (ledger.tryClaim(row.id, agent, &owner) || owner == agent) {
                        if (!latest.contains(row.id)) order.push_back(row.id);
                        latest[row.id] = *response;
                    }
                }
                std::vector<ParsedResponse> responses;
                for (const auto& id : order) responses.push_back(latest[id]);
                StoredFile entry;
                entry.path = agent;
                entry.family = kOpenCodeFamily;
                entry.size = rows;
                entry.modified = std::max(info.updatedMs, lastUpdated);
                entry.version = kVersion;
                contribute(entry, responses, SourceKind::OpenCode, labeler);
                entry.perf = emittedRecords(responses, SourceKind::OpenCode, labeler);
                keep(std::move(entry), ledger.finish(agent));
                ++report.sessionsAnalyzed;
            }
            item.done = true;
        } catch (const sqlite::Error&) {
            ++report.filesUnreadable;
        }
    }
}

void Analyzer::planZCode(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, const std::string& zoneId,
                         Work& work, Report& report) {
    if (!enabled.contains(SourceKind::ZCode)) return;
    // The sessions of the unchanged databases earlier in the list; changed ones add theirs while analysed.
    std::set<std::string> seen;
    for (const auto& root : locations.zcodeRoots) {
        const auto path = harness::zcodeDatabase(root);
        const auto stamp = sqlite::stampOf(path);
        if (!stamp) continue;
        ++report.filesDiscovered;
        std::set<std::string> stored;
        bool storedUnchanged = true, unpriced = false;
        const auto prefix = path + "#";
        for (const auto& [p, e] : entries_) {
            if (e.family != kZCodeFamily || p.rfind(prefix, 0) != 0) continue;
            stored.insert(p.substr(prefix.size()));
            storedUnchanged &= unchanged(&e, kZCodeFamily, stamp->length(), stamp->lastWriteNs(), false, stamp->lastWriteNs());
            unpriced |= e.hasUnpriced();
        }
        Work::ZCodeWork item{path, stamp->length(), stamp->lastWriteNs(), seen, std::string(kZCodeFamily) + ":" + path,
                             path + "|" + std::to_string(stamp->length()) + ":" + std::to_string(stamp->lastWriteNs()) + "|v" +
                                 std::to_string(kVersion) + estimateTag() + "|" + zoneId};
        // A database whose every session another database provides has no entries: its identity says it was read.
        const bool same = store_.meta(item.metaKey) == item.identity || (!stored.empty() && storedUnchanged);
        if (!force && !(repricing_ && unpriced) && same) {
            seen.insert(stored.begin(), stored.end());
            continue;
        }
        for (const auto& [p, e] : entries_) {
            if (e.family == kZCodeFamily && p.rfind(prefix, 0) == 0) work.replaced.insert(e.id);
        }
        work.zcode.push_back(std::move(item));
    }
}

void Analyzer::analyzeZCode(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    std::set<std::string> analysed;
    for (auto& database : work.zcode) {
        std::vector<zcode::Row> rows;
        try {
            rows = zcode::Database::open(database.path).read();
        } catch (const zcode::UnsupportedSchema&) {
            continue;
        } catch (...) {
            ++report.filesUnreadable;
            continue;
        }
        std::vector<std::string> order;
        std::map<std::string, std::vector<const zcode::Row*>> sessions;
        for (const auto& row : rows) {
            auto& group = sessions[row.sessionId];
            if (group.empty()) order.push_back(row.sessionId);
            group.push_back(&row);
        }
        for (const auto& sessionId : order) {
            const auto id = database.path + "#" + sessionId;
            // Another database of the list provides it: this database's former entry, if any, keeps nothing.
            const bool skipped = database.skip.contains(sessionId) || analysed.contains(sessionId);
            if (skipped && !previousOf(id)) continue;
            std::map<std::string, ParsedResponse> latest;
            std::vector<std::string> keys;
            for (const auto* row : skipped ? std::vector<const zcode::Row*>{} : sessions[sessionId]) {
                const auto response = row->response(database.path);
                if (!response) continue;
                std::string owner;
                if (ledger.tryClaim(response->key, id, &owner) || owner == id) {
                    if (!latest.contains(response->key)) keys.push_back(response->key);
                    latest[response->key] = *response;
                }
            }
            if (!skipped) analysed.insert(sessionId);
            std::vector<ParsedResponse> responses;
            for (const auto& key : keys) responses.push_back(latest[key]);
            StoredFile entry;
            entry.path = id;
            entry.family = kZCodeFamily;
            entry.size = database.size;
            entry.modified = database.modified;
            entry.version = kVersion;
            contribute(entry, responses, SourceKind::ZCode, labeler);
            entry.perf = emittedRecords(responses, SourceKind::ZCode, labeler);
            keep(std::move(entry), ledger.finish(id));
            advance(report);
        }
        database.done = true;
    }
}

void Analyzer::planDevin(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::Devin)) return;
    work.devin = devinPlanner_.plan(locations.devinRoots, [&](const std::string& key, std::int64_t size, std::int64_t modified) {
        return unchanged(previousOf(key), kDevinFamily, size, modified, force, std::nullopt);
    });
    report.filesDiscovered += devinPlanner_.discovered();
    report.filesUnreadable += devinPlanner_.unreadable();
    for (const auto& session : work.devin) {
        if (const auto* previous = previousOf(session.key)) work.replaced.insert(previous->id);
    }
}

// METRICS 4.17 History: one entry per CLI session; each database owns its calls' keys.
void Analyzer::analyzeDevin(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    analyzeSessions(work.devin, kDevinFamily, SourceKind::Devin, ledger, labeler, report);
}

void Analyzer::planQoder(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::Qoder)) return;
    work.qoder = qoderPlanner_.plan(locations.qoderRoots, [&](const std::string& key, std::int64_t size, std::int64_t modified) {
        return unchanged(previousOf(key), kQoderFamily, size, modified, force, std::nullopt);
    });
    report.filesDiscovered += qoderPlanner_.discovered();
    report.filesUnreadable += qoderPlanner_.unreadable();
    for (const auto& session : work.qoder) {
        if (const auto* previous = previousOf(session.key)) work.replaced.insert(previous->id);
    }
}

// METRICS 4.18 History: one entry per chat session; each database owns its calls' keys.
void Analyzer::analyzeQoder(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    analyzeSessions(work.qoder, kQoderFamily, SourceKind::Qoder, ledger, labeler, report);
}

Analyzer::DatedAgents Analyzer::datedAgents(SourceKind source) const {
    DatedAgents out;
    for (const auto& [path, entry] : entries_) {
        if (entry.family != datedFamilies(source).agent) continue;
        if (const auto split = datedAgentEntry(path)) out[split->first].push_back(&entry);
    }
    return out;
}

bool Analyzer::repricesDate(const DatedAgents& agents, const std::string& key) const {
    const auto found = agents.find(key);
    return repricing_ && found != agents.end() &&
           std::any_of(found->second.begin(), found->second.end(), [](const StoredFile* e) { return e->hasUnpriced(); });
}

Analyzer::DatedWork Analyzer::datedWork(std::string key, std::vector<ParsedResponse> responses, std::int64_t size, std::int64_t modified,
                                        const DatedAgents& agents, std::set<std::int64_t>& replaced) const {
    DatedWork item{std::move(key), std::move(responses), size, modified, {}};
    if (const auto* previous = previousOf(item.key)) replaced.insert(previous->id);
    if (const auto found = agents.find(item.key); found != agents.end()) {
        for (const auto* entry : found->second) {
            replaced.insert(entry->id);
            item.agents.push_back(entry->path);
        }
    }
    return item;
}

void Analyzer::planOpenBitFun(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::OpenBitFun) || locations.openBitFunRoots.empty()) return;
    const auto agents = datedAgents(SourceKind::OpenBitFun);
    auto planned = openBitFunPlanner_.plan(locations.openBitFunRoots, [&](const std::string& key, std::int64_t size, std::int64_t modified) {
        return !repricesDate(agents, key) && unchanged(previousOf(key), kOpenBitFunFamily, size, modified, force, std::nullopt);
    });
    report.filesDiscovered += openBitFunPlanner_.discovered();
    report.filesUnreadable += openBitFunPlanner_.unreadable();
    for (auto& date : planned) {
        work.openBitFun.push_back(datedWork(std::move(date.key), std::move(date.responses), date.size, date.modified, agents, work.replaced));
    }
}

void Analyzer::planAlma(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::Alma) || locations.almaRoots.empty()) return;
    const auto agents = datedAgents(SourceKind::Alma);
    auto planned = almaPlanner_.plan(locations.almaRoots, [&](const std::string& key, std::int64_t size, std::int64_t modified) {
        const auto* previous = previousOf(key);
        // Alma's clean-up or a deleted thread took rows of this date: what was read from them stays, whatever changed.
        if (previous && previous->family == kAlmaFamily && size < previous->size) return true;
        return !repricesDate(agents, key) && unchanged(previous, kAlmaFamily, size, modified, force, std::nullopt);
    });
    report.filesDiscovered += almaPlanner_.discovered();
    report.filesUnreadable += almaPlanner_.unreadable();
    for (auto& date : planned) {
        work.alma.push_back(datedWork(std::move(date.key), std::move(date.responses), date.size, date.modified, agents, work.replaced));
    }
}

void Analyzer::analyzeDates(std::vector<DatedWork>& dates, SourceKind source, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    const auto families = datedFamilies(source);
    for (auto& item : dates) {
        // The keys of a date own their responses like a file's (METRICS 3.4).
        std::vector<std::string> order;
        std::map<std::string, std::vector<ParsedResponse>> byAgent;
        for (auto& response : item.responses) {
            std::string owner;
            if (!ledger.tryClaim(response.key, item.key, &owner) && owner != item.key) continue;
            auto& responses = byAgent[response.agentId];
            if (responses.empty()) order.push_back(response.agentId);
            responses.push_back(std::move(response));
        }
        const auto entryOf = [&item](std::string path, const char* family) {
            StoredFile entry;
            entry.path = std::move(path);
            entry.family = family;
            entry.size = item.size;
            entry.modified = item.modified;
            entry.version = kVersion;
            return entry;
        };
        keep(entryOf(item.key, families.marker), ledger.finish(item.key));
        std::set<std::string> written;
        for (const auto& agent : order) {
            auto entry = entryOf(item.key + "|" + agent, families.agent);
            contribute(entry, byAgent[agent], source, labeler);
            entry.perf = emittedRecords(byAgent[agent], source, labeler);
            written.insert(entry.path);
            keep(std::move(entry), {});
        }
        // Agents this date no longer has keep nothing of it.
        for (const auto& path : item.agents) {
            if (!written.contains(path)) keep(entryOf(path, families.agent), {});
        }
        advance(report);
        // The size of an Alma date is its number of rows.
        if (source == SourceKind::OpenBitFun) report.bytesAnalyzed += item.size;
        if (pending_.size() >= 256) flush(pending_);
    }
}

void Analyzer::planMiniMax(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::MiniMaxCode) || locations.miniMaxRoots.empty()) return;
    work.miniMax = miniMaxPlanner_.plan(locations.miniMaxRoots, [&](const std::string& key, std::int64_t size, std::int64_t modified) {
        return unchanged(previousOf(key), kMiniMaxFamily, size, modified, force, std::nullopt);
    });
    report.filesDiscovered += miniMaxPlanner_.discovered();
    report.filesUnreadable += miniMaxPlanner_.unreadable();
    for (const auto& session : work.miniMax) {
        if (const auto* previous = previousOf(session.key)) work.replaced.insert(previous->id);
    }
}

// METRICS 4.24 History: one entry per session; each database owns its calls' keys, and a call another database owns adds
// neither its response nor its tool calls.
void Analyzer::analyzeMiniMax(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    for (auto& session : work.miniMax) {
        std::vector<ParsedResponse> responses;
        std::map<std::string, std::size_t> owned;
        for (auto& response : session.responses) {
            std::string owner;
            if (!ledger.tryClaim(response.key, session.database, &owner) && owner != session.database) continue;
            owned.emplace(response.key, responses.size());
            responses.push_back(std::move(response));
        }
        perf::Recorder recorder([&](std::int64_t ms) { return labeler.label(ms); });
        for (const auto& completion : session.completions) {
            const auto found = owned.find(completion.responseKey);
            if (found == owned.end()) continue;
            if (completion.action) {
                recorder.action(session.key, SourceKind::MiniMaxCode, *completion.action);
            } else {
                recorder.response(session.key, SourceKind::MiniMaxCode, engineOf(responses[found->second]));
            }
        }
        StoredFile entry;
        entry.path = session.key;
        entry.family = kMiniMaxFamily;
        entry.size = session.size;
        entry.modified = session.modified;
        entry.version = kVersion;
        contribute(entry, responses, SourceKind::MiniMaxCode, labeler);
        entry.perf = recorder.rows();
        keep(std::move(entry), ledger.finish(session.database));
        ++report.sessionsAnalyzed;
        advance(report);
        if (pending_.size() >= 256) flush(pending_);
    }
}

void Analyzer::analyzeSessions(std::vector<DevinSession>& sessions, const char* family, SourceKind source, KeyLedger& ledger,
                               const DayLabeler& labeler, Report& report) {
    for (auto& session : sessions) {
        std::vector<ParsedResponse> responses;
        for (auto& response : session.responses) {
            std::string owner;
            if (ledger.tryClaim(response.key, session.database, &owner) || owner == session.database) responses.push_back(std::move(response));
        }
        StoredFile entry;
        entry.path = session.key;
        entry.family = family;
        entry.size = session.size;
        entry.modified = session.modified;
        entry.version = kVersion;
        contribute(entry, responses, source, labeler);
        entry.perf = emittedRecords(responses, source, labeler);
        keep(std::move(entry), ledger.finish(session.database));
        ++report.sessionsAnalyzed;
        advance(report);
        if (pending_.size() >= 256) flush(pending_);
    }
}

void Analyzer::planOpenClaw(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::OpenClaw)) return;
    for (const auto& path : paths::openClawDatabases(locations.openClawRoots)) {
        const auto stamp = sqlite::stampOf(path);
        if (!stamp) continue;
        ++report.filesDiscovered;
        const auto prefix = path + "#";
        bool windowsUnpriced = false;
        for (const auto& [p, e] : entries_) windowsUnpriced |= e.family == kOpenClawFamily && p.rfind(prefix, 0) == 0 && e.hasUnpriced();
        const auto* previous = previousOf(path);
        if (unchanged(previous, kOpenClawDatabaseFamily, stamp->length(), stamp->lastWriteNs(), force, stamp->lastWriteNs()) &&
            !(repricing_ && windowsUnpriced)) {
            continue;
        }
        if (previous) work.replaced.insert(previous->id);
        for (const auto& [p, e] : entries_) {
            if (e.family == kOpenClawFamily && p.rfind(prefix, 0) == 0) work.replaced.insert(e.id);
        }
        work.openClaw.push_back({path, *stamp});
    }
    std::sort(work.openClaw.begin(), work.openClaw.end(), [](const auto& a, const auto& b) {
        return a.stamp.lastWriteNs() != b.stamp.lastWriteNs() ? a.stamp.lastWriteNs() < b.stamp.lastWriteNs() : a.path < b.path;
    });
}

void Analyzer::analyzeOpenClaw(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    for (const auto& database : work.openClaw) {
        std::map<const openclaw::Parser*, std::unique_ptr<Latest>> sinks;
        std::map<const openclaw::Parser*, std::unique_ptr<work::ActionReader>> readers;
        std::optional<std::vector<std::unique_ptr<openclaw::Parser>>> parsers;
        try {
            parsers = openclaw::readAll(database.path, ledger, [&](openclaw::Parser& parser) -> ResponseSink& {
                auto& sink = sinks[&parser];
                if (!sink) sink = std::make_unique<Latest>(false);
                auto& reader = readers[&parser];
                reader = std::make_unique<work::ActionReader>(parser.agentId(), 0);
                reader->setResultHandler([target = sink.get()](const work::Action& action) { target->action(action); });
                parser.setLineObserver(reader.get());
                return *sink;
            });
        } catch (...) {
            ledger.abandon();
            ++report.filesUnreadable;
            continue;
        }
        auto owned = ledger.finishAll();
        if (parsers) {
            for (const auto& parser : *parsers) {
                StoredFile entry;
                entry.path = parser->agentId();
                entry.family = kOpenClawFamily;
                entry.size = database.stamp.length();
                entry.modified = database.stamp.lastWriteNs();
                entry.version = kVersion;
                const auto sink = sinks.find(parser.get());
                contribute(entry, sink == sinks.end() ? std::vector<ParsedResponse>{} : sink->second->items(), SourceKind::OpenClaw, labeler);
                if (sink != sinks.end()) entry.perf = sink->second->perfRecords(parser->agentId(), SourceKind::OpenClaw, labeler);
                keep(std::move(entry), owned[parser->agentId()]);
            }
            advance(report);
            report.bytesAnalyzed += database.stamp.length();
        }
        StoredFile marker;
        marker.path = database.path;
        marker.family = kOpenClawDatabaseFamily;
        marker.size = database.stamp.length();
        marker.modified = database.stamp.lastWriteNs();
        marker.version = kVersion;
        keep(std::move(marker), {});
    }
}

void Analyzer::planHermes(const SourceLocations& locations, const std::set<SourceKind>& enabled, bool force, Work& work, Report& report) {
    if (!enabled.contains(SourceKind::Hermes)) return;
    for (const auto& folder : locations.hermesFolders()) {
        std::vector<Work::HermesWork> files;
        for (const auto& path : hermes::logFiles(folder)) {
            const auto s = fsx::statOf(path, true);
            if (!s || !s->regular) continue;
            ++report.filesDiscovered;
            const auto marker = std::to_string(s->device) + ":" + std::to_string(s->inode) + "|" + folder;
            const auto* previous = previousOf(marker);
            bool sessionsUnpriced = false;
            for (const auto& [p, e] : entries_) sessionsUnpriced |= e.family == kHermesFamily && p.rfind(marker + "#", 0) == 0 && e.hasUnpriced();
            if (unchanged(previous, kHermesLogFamily, s->length, s->writeNs, force, s->writeNs) && !(repricing_ && sessionsUnpriced)) continue;
            if (previous) work.replaced.insert(previous->id);
            for (const auto& [p, e] : entries_) {
                if (e.family == kHermesFamily && p.rfind(marker + "#", 0) == 0) work.replaced.insert(e.id);
            }
            files.push_back({folder, path, marker, s->length, s->writeNs});
        }
        std::sort(files.begin(), files.end(), [](const auto& a, const auto& b) {
            return a.writeNs != b.writeNs ? a.writeNs < b.writeNs : a.path < b.path;
        });
        work.hermes.insert(work.hermes.end(), files.begin(), files.end());
    }
}

void Analyzer::analyzeHermes(Work& work, KeyLedger& ledger, const DayLabeler& labeler, Report& report) {
    const auto zone = hermesZone_ ? hermesZone_ : TimeZone::load("localtime");
    for (const auto& log : work.hermes) {
        Latest sink(false);
        hermes::LogSet set(log.folder, ledger, zone ? zone : TimeZone::utc());
        std::int64_t size = 0;
        try {
            std::ifstream in(log.path, std::ios::binary);
            if (!in) throw std::runtime_error("unreadable");
            LineSplitter lines;
            std::vector<char> buffer(1 << 20);
            while (in) {
                in.read(buffer.data(), static_cast<std::streamsize>(buffer.size()));
                const auto got = in.gcount();
                if (got <= 0) break;
                size += got;
                lines.feed(std::string_view(buffer.data(), static_cast<std::size_t>(got)), [&](std::string_view line) { set.line(line, sink); });
            }
        } catch (...) {
            ledger.abandon();
            ++report.filesUnreadable;
            continue;
        }
        auto owned = ledger.finishAll();
        std::vector<std::uint64_t> all;
        for (auto& [owner, hashes] : owned) all.insert(all.end(), hashes.begin(), hashes.end());
        StoredFile marker;
        marker.path = log.marker;
        marker.family = kHermesLogFamily;
        marker.size = size;
        marker.modified = log.writeNs;
        marker.version = kVersion;
        keep(std::move(marker), std::move(all));
        std::map<std::string, std::vector<ParsedResponse>> byAgent;
        for (const auto& r : sink.items()) byAgent[r.agentId].push_back(r);
        std::set<std::string> written;
        for (const auto& [agent, responses] : byAgent) {
            const auto path = log.marker + agent.substr(log.folder.size());
            written.insert(path);
            StoredFile entry;
            entry.path = path;
            entry.family = kHermesFamily;
            entry.size = size;
            entry.modified = log.writeNs;
            entry.version = kVersion;
            contribute(entry, responses, SourceKind::Hermes, labeler);
            entry.perf = sink.perfRecords(agent, SourceKind::Hermes, labeler, &agent);
            keep(std::move(entry), {});
        }
        // Sessions this file no longer has (it was rewritten) keep nothing of it.
        std::vector<std::string> stale;
        for (const auto& [p, e] : entries_) {
            if (e.family == kHermesFamily && p.rfind(log.marker + "#", 0) == 0 && !written.contains(p)) stale.push_back(p);
        }
        for (const auto& p : stale) {
            StoredFile entry;
            entry.path = p;
            entry.family = kHermesFamily;
            entry.size = size;
            entry.modified = log.writeNs;
            entry.version = kVersion;
            keep(std::move(entry), {});
        }
        advance(report);
        report.bytesAnalyzed += size;
    }
}

std::vector<DailyUsage> Analyzer::days(const std::set<SourceKind>* sources, const std::map<std::string, double>* livePeaks) const {
    std::map<DayKey, DayAggregate> totals;
    std::map<DayKey, std::set<std::string>> distinctAgents;
    for (const auto& [path, entry] : entries_) {
        // A Hermes session spans rotated files, an OpenBitFun session and an Alma thread dates: their days count it once.
        std::optional<std::string> agent;
        if (entry.family == kHermesFamily) agent = path.substr(path.find('|') + 1);
        if (entry.family == kOpenBitFunAgentFamily || entry.family == kAlmaAgentFamily) {
            if (const auto split = datedAgentEntry(path)) agent = split->second;
        }
        // Alma's calls without a thread have no agent.
        const bool counted = agent && (entry.family != kAlmaAgentFamily || alma::isAgentId(*agent));
        for (const auto& [key, day] : entry.days) {
            if (sources && !sources->contains(key.source)) continue;
            auto& total = totals[key];
            total.merge(day);
            if (agent) {
                total.agents -= day.agents;
                if (counted && day.requests > 0) distinctAgents[key].insert(*agent);
            }
        }
    }
    for (const auto& [key, agents] : distinctAgents) totals[key].agents += static_cast<int>(agents.size());
    std::vector<DailyUsage> out;
    for (const auto& [key, total] : totals) {
        DailyUsage usage;
        usage.key = key;
        usage.totals = total;
        std::optional<double> peak;
        if (const auto it = peaks_.find(key.day); it != peaks_.end()) peak = it->second;
        if (livePeaks) {
            if (const auto it = livePeaks->find(key.day); it != livePeaks->end() && it->second > peak.value_or(0)) peak = it->second;
        }
        usage.peak = peak;
        if (total.costMicroUsd) usage.priceVersion = prices_->boundVersion(key.day);
        out.push_back(std::move(usage));
    }
    std::stable_sort(out.begin(), out.end(), [](const DailyUsage& a, const DailyUsage& b) {
        if (a.key.day != b.key.day) return a.key.day < b.key.day;
        return sourceId(a.key.source) < sourceId(b.key.source);
    });
    return out;
}

bool Analyzer::recordPeaks(const std::map<std::string, double>& peaks) {
    std::map<std::string, double> raised;
    for (const auto& [day, peak] : peaks) {
        if (std::isfinite(peak) && peak > 0 && peak > (peaks_.contains(day) ? peaks_.at(day) : 0)) raised[day] = peak;
    }
    if (raised.empty()) return false;
    store_.savePeaks(raised);
    for (const auto& [day, peak] : raised) peaks_[day] = peak;
    return true;
}

void Analyzer::clear() {
    store_.clear();
    entries_.clear();
    peaks_.clear();
    prices_->clearBindings();
}

}  // namespace agentspeed::history
