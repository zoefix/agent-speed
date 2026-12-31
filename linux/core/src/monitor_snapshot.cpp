#include <algorithm>
#include <set>

#include "agentspeed/antigravity.hpp"
#include "agentspeed/board.hpp"
#include "agentspeed/engine.hpp"
#include "agentspeed/hermes.hpp"
#include "agentspeed/monitor.hpp"
#include "agentspeed/monitor_remote.hpp"
#include "agentspeed/monitor_store.hpp"
#include "agentspeed/openclaw.hpp"
#include "agentspeed/opencode_set.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/zcode_set.hpp"
#include "agentspeed/alma.hpp"

// The engine tick (METRICS 6): live rate, today, history buckets, the agents list and the source rows.
namespace agentspeed {

namespace {

constexpr std::int64_t kStaleGeneratingMs = 300'000;
constexpr std::int64_t kListHorizonMs = 600'000;

// EXECUTION-MODES: the effort and speed a row shows, a value only a config file holds in its configured form.
void addModes(AgentRow& row, const AgentInfo& info) {
    if (const auto effort = effort_speed::current(ModeKind::Effort, info.modes, info.sessionModes, info.configuredModes); effort.known()) {
        row.effort = effort.mode;
        row.effortConfigured = effort.evidence == "configured";
    }
    if (const auto speed = effort_speed::current(ModeKind::Speed, info.modes, info.sessionModes, info.configuredModes); speed.known()) {
        row.speed = speed.mode;
        row.speedConfigured = speed.evidence == "configured";
    }
}

}  // namespace

work::ActionReader* Monitor::actionsOf(const std::string& id) const {
    if (const auto it = files_.find(id); it != files_.end()) return it->second->actions.get();
    if (const auto it = windowActions_.find(id); it != windowActions_.end()) return it->second.get();
    return nullptr;
}

std::unique_ptr<work::ActionReader> Monitor::makeActions(const std::string& id, SourceKind source) {
    auto reader = std::make_unique<work::ActionReader>(id);
    reader->setResultHandler([this, id, source](const work::Action& action) {
        if (!config_.enabled.contains(source)) return;
        const report::ModelKey key{store_->reportModelId(action.model, store_->providerOf(id)), source};
        perfLedger_.call(id, key, action, clockMs_, action.seeded);
        if (toolObserver_) toolObserver_(id, source, action);
    });
    return reader;
}

// METRICS 6.9, 6.10: the listed agents' performance scores, work signals and thinking, then the sets and board groups.
void Monitor::scoreAgents(Snapshot& snap, const std::vector<engine::Response>& recent, const std::vector<engine::Agent>& agents,
                          std::int64_t nowMs) {
    const auto thinking = engine::thinking(recent, agents, nowMs);
    lastThinking_ = thinking;
    std::map<std::string, std::vector<const engine::Response*>> byAgent;
    for (const auto& r : recent) byAgent[r.agentId].push_back(&r);
    static const std::deque<work::Action> kNoActions;
    std::map<std::string, perf::Valued> values;
    std::map<std::string, perf::ReadoutAgent> readers;
    for (auto& row : snap.agents) {
        if (const auto it = thinking.perAgent.find(row.id); it != thinking.perAgent.end()) {
            row.liveThinking = it->second.liveThinking();
            row.thinkingShare = it->second.thinkingShare();
        }
        const auto& info = agents_.at(row.id);
        const auto* reader = actionsOf(row.id);
        const auto* remoteOwn = reader ? nullptr : remoteActions(row.id);
        const auto& actions = reader ? reader->actions() : remoteOwn ? *remoteOwn : kNoActions;
        AgentPerf value;
        value.score = perf::evaluate(info.source, info.phase, info.lastLineMs, byAgent[row.id], actions, nowMs);
        if (value.score.score) {
            const auto baseline = perfBaselines_.find({info.source, value.score.model.value_or("")});
            perf::applyBaseline(value.score, baseline == perfBaselines_.end() ? std::nullopt : std::optional<double>(baseline->second));
        }
        value.workSignals = work::signalsOf(actions, nowMs);
        row.repeatFailureMs = work::repeatFailure(actions);
        values[row.id] = {row.id, info.lastLineMs, value.score.form, value.score.score};
        readers[row.id] = {value.score.latencies, info.model, perf::effectivePhase(info.phase, info.lastLineMs, nowMs),
                           perf::recentSpeed(byAgent[row.id], nowMs), info.source};
        row.perf = std::move(value);
    }

    for (const auto& subset : scoreSets_) {
        ScoreSet set;
        set.sources = subset.sources;
        set.hosts = subset.hosts;
        std::vector<perf::Valued> members;
        std::vector<perf::ReadoutAgent> readouts;
        for (const auto& a : snap.agents) {
            if (!subset.contains(a.source, a.host)) continue;
            members.push_back(values[a.id]);
            readouts.push_back(readers[a.id]);
            if (a.phase == Phase::Generating) set.generating = true;
        }
        set.value = perf::highest(members);
        auto [latency, models] = perf::readoutsOf(readouts);
        set.firstLatency = latency;
        set.models = std::move(models);
        for (const auto& a : snap.agents) {
            if (!subset.contains(a.source, a.host) || !a.perf) continue;
            if (set.value.form != perf::Form::None && a.perf->score.form == set.value.form) ++set.scored;
            if (set.value.agent && a.id == *set.value.agent) set.provisional = a.perf->score.provisional;
        }
        engine::ThinkingWindow window = thinking.total;
        if (subset.sources || subset.hosts) {
            std::vector<engine::Response> ownResponses;
            std::vector<engine::Agent> ownAgents;
            for (const auto& r : recent) {
                if (subset.contains(r.source, r.host)) ownResponses.push_back(r);
            }
            for (const auto& a : agents) {
                if (subset.contains(a.source, a.host)) ownAgents.push_back(a);
            }
            window = engine::thinking(ownResponses, ownAgents, nowMs).total;
        }
        set.liveThinking = window.liveThinking();
        set.thinkingShare = window.thinkingShare();
        snap.scoreSets.push_back(std::move(set));
    }

    std::vector<engine::Agent> listed;
    for (const auto& a : snap.agents) {
        engine::Agent agent;
        agent.id = a.id;
        agent.source = a.source;
        agent.parentId = a.parentId;
        listed.push_back(std::move(agent));
    }
    for (const auto& [root, members] : engine::boardGroups(listed)) {
        std::vector<perf::Valued> group;
        for (const auto& id : members) group.push_back(values[id]);
        snap.scoreGroups.push_back({root, members, perf::highest(group)});
    }
}

// DESIGN 2c Resting rows: only for a set none of whose agents is listed, so a busy board costs nothing. Its rows are
// today's root agents of enabled sources — not marked a sub-agent, no parent link to a tracked agent — scored at rest.
void Monitor::addRestingRows(Snapshot& snap, const std::vector<engine::Response>& recent, std::int64_t nowMs, std::int64_t todayStartMs) {
    snap.restingSets.assign(restingSets_.size(), {});
    std::vector<std::size_t> idle;
    for (std::size_t i = 0; i < restingSets_.size(); ++i) {
        const auto& set = restingSets_[i];
        if (std::none_of(snap.agents.begin(), snap.agents.end(), [&](const AgentRow& a) { return set.contains(a.source, a.host); })) idle.push_back(i);
    }
    if (idle.empty()) return;
    std::vector<board::RestingCandidate> roots;
    for (const auto& [id, info] : agents_) {
        if (!config_.enabled.contains(info.source) || info.isSubagent || !info.lastLineMs || *info.lastLineMs < todayStartMs) continue;
        if (const auto parent = parents_.find(id); parent != parents_.end() && parent->second != id && agents_.contains(parent->second)) continue;
        roots.push_back({id, info.source, info.host, *info.lastLineMs});
    }
    std::vector<std::pair<std::size_t, std::vector<std::string>>> picks;
    std::map<std::string, std::vector<const engine::Response*>> byAgent;
    for (const auto i : idle) {
        picks.emplace_back(i, board::restingRows(roots, restingSets_[i], todayStartMs));
        for (const auto& id : picks.back().second) byAgent.try_emplace(id);
    }
    if (byAgent.empty()) return;
    for (const auto& r : recent) {
        if (const auto it = byAgent.find(r.agentId); it != byAgent.end()) it->second.push_back(&r);
    }
    static const std::deque<work::Action> kNoActions;
    std::map<std::string, AgentRow> rows;
    for (const auto& [id, responses] : byAgent) {
        const auto& info = agents_.at(id);
        AgentRow row;
        row.id = id;
        row.source = info.source;
        row.project = info.project;
        row.model = info.model;
        row.host = info.host;
        row.lastLineMs = info.lastLineMs;
        addModes(row, info);
        const auto* reader = actionsOf(id);
        const auto* remoteOwn = reader ? nullptr : remoteActions(id);
        const auto& actions = reader ? reader->actions() : remoteOwn ? *remoteOwn : kNoActions;
        AgentPerf value;
        value.score = perf::evaluate(info.source, Phase::Idle, info.lastLineMs, responses, actions, nowMs);
        if (value.score.score) {
            const auto baseline = perfBaselines_.find({info.source, value.score.model.value_or("")});
            perf::applyBaseline(value.score, baseline == perfBaselines_.end() ? std::nullopt : std::optional<double>(baseline->second));
        }
        value.workSignals = work::signalsOf(actions, nowMs);
        row.perf = std::move(value);
        rows.emplace(id, std::move(row));
    }
    for (const auto& [set, ids] : picks) {
        for (const auto& id : ids) snap.restingSets[set].push_back(rows.at(id));
    }
}

// METRICS 11.2: agents of the 6.7 base set (staleness applied, no ancestor closure) per source, generating agents per
// reported model id, and the report ledger (copied only after a change).
report::Facts Monitor::reportFacts(std::int64_t nowMs, const Snapshot& snap) {
    report::Facts facts;
    for (const auto& [id, info] : agents_) {
        if (!config_.enabled.contains(info.source)) continue;
        auto phase = info.phase;
        if (phase == Phase::Generating && info.lastLineMs && nowMs - *info.lastLineMs > kStaleGeneratingMs) phase = Phase::Idle;
        const bool recent = info.lastLineMs && nowMs - *info.lastLineMs <= kListHorizonMs;
        if (!recent && phase != Phase::Generating) continue;
        auto& counts = facts.agents[info.source];
        ++counts.active;
        if (phase == Phase::Generating) {
            ++counts.generating;
            ++facts.generatingModels[{store_->reportModelId(info.model, store_->providerOf(id)), info.source}];
        } else if (phase == Phase::Tools) {
            ++counts.tools;
        }
    }
    if (store_->ledger().counters().version() != reportCountersVersion_) {
        reportCounters_ = std::make_shared<const report::Counters>(store_->ledger().counters());
        reportCountersVersion_ = store_->ledger().counters().version();
    }
    facts.counters = reportCounters_;
    facts.epoch = epoch_;
    // METRICS 11.10: the agents list's values under their current model's report id, the thinking sums, the ledger.
    auto perf = std::make_shared<report::PerfFacts>();
    for (const auto& row : snap.agents) {
        if (!row.perf || !row.perf->score.score) continue;
        perf->agents.push_back({row.source, store_->reportModelId(row.model, store_->providerOf(row.id)), row.perf->score.form, row.perf->score.score});
    }
    perf->thinking = lastThinking_.total.liveThinking();
    for (const auto& [model, window] : lastThinking_.perModel)
        perf->modelThinking[store_->reportModelId(model.empty() ? std::nullopt : std::optional<std::string>(model), std::nullopt)] += window.liveThinking();
    if (perfLedger_.version() != perfRowsVersion_) {
        perfRows_ = std::make_shared<const report::PerfRows>(perfLedger_.rows());
        perfRowsVersion_ = perfLedger_.version();
    }
    perf->rows = perfRows_;
    perf->generation = perfLedger_.generation();
    perf->responses = perfLedger_.responses();
    perf->calls = perfLedger_.calls();
    perf->counted = perf->responses + perf->calls;
    facts.perf = perf;
    return facts;
}

Snapshot Monitor::snapshot(std::int64_t nowMs, std::int64_t todayStartMs) {
    resolveParents();
    Snapshot snap;
    snap.nowMs = nowMs;
    snap.todayStartMs = todayStartMs;
    const auto responses = store_->all();
    std::vector<engine::Response> recent;
    for (const auto& r : responses) {
        if (r.endMs >= nowMs - Store::kRetentionMs) recent.push_back(r);
    }

    std::vector<engine::Agent> agents;
    agents.reserve(agents_.size());
    for (const auto& [id, info] : agents_) {
        engine::Agent a;
        a.id = id;
        a.source = info.source;
        a.model = info.model;
        a.phase = info.phase;
        a.inFlightStartMs = info.inFlightStartMs;
        a.lastLineMs = info.lastLineMs;
        a.host = info.host;
        if (const auto parent = parents_.find(id); parent != parents_.end()) a.parentId = parent->second;
        agents.push_back(std::move(a));
    }

    const auto live = engine::liveRate(recent, agents, nowMs);
    snap.liveOutput = live.output;
    snap.liveTotal = live.total;
    snap.estimatedShare = live.estimatedShare;
    const auto today = engine::todayStats(responses, todayStartMs, nowMs);
    snap.todayOutput = today.output;
    snap.todayInput = today.input;
    snap.todayRequests = today.requests;
    snap.todayAverage = today.average;
    snap.peakToday = std::max(today.peak, live.output);
    const auto cost = engine::liveCost(recent, agents, nowMs);
    snap.liveCost = cost.microUsdPerSecond;
    snap.liveCostKnownShare = cost.knownShare;
    snap.todayCostMicroUsd = today.costMicroUsd;
    snap.todayUnpricedRequests = today.unpricedRequests;
    snap.priceVersion = config_.prices->currentVersion();
    const std::int64_t lastBucket = (nowMs / 1000) * 1000;
    const std::int64_t firstBucket = lastBucket - 119'000;
    const auto measured = engine::buckets(recent, firstBucket, lastBucket);
    snap.history.reserve(120);
    for (std::int64_t k = firstBucket; k <= lastBucket; k += 1000) {
        const auto it = measured.find(k);
        snap.history.push_back(it == measured.end() ? 0.0 : it->second);
    }
    snap.history.back() = std::max(snap.history.back(), live.output);

    std::map<std::string, std::vector<engine::Response>> byAgent;
    for (const auto& r : recent) byAgent[r.agentId].push_back(r);
    std::map<std::string, std::int64_t> latestEnd;
    for (const auto& r : responses) {
        auto [it, fresh] = latestEnd.try_emplace(r.agentId, r.endMs);
        if (!fresh) it->second = std::max(it->second, r.endMs);
    }
    const auto list = engine::agentList(recent, agents, nowMs);
    std::map<std::string, int> depth;
    std::map<std::string, const engine::Agent*> engineAgents;
    for (const auto& a : agents) engineAgents[a.id] = &a;
    for (const auto& id : list.order) {
        const auto parent = list.parents.find(id);
        depth[id] = parent == list.parents.end() ? 0 : depth[parent->second] + 1;
        const auto& info = agents_.at(id);
        AgentRow row;
        row.id = id;
        row.source = info.source;
        row.project = info.project;
        row.model = info.model;
        row.phase = info.phase;
        if (row.phase == Phase::Generating && info.lastLineMs && nowMs - *info.lastLineMs > kStaleGeneratingMs) row.phase = Phase::Idle;
        engine::Agent self = *engineAgents.at(id);
        if (row.phase == Phase::Idle) self.phase = Phase::Idle;
        const auto rate = engine::liveRate(byAgent[id], {self}, nowMs);
        row.liveOutput = rate.output;
        row.liveTotal = rate.total;
        row.depth = depth[id];
        row.host = info.host;
        row.subagent = info.isSubagent;
        row.parentId = self.parentId;
        row.lastLineMs = info.lastLineMs;
        if (const auto end = latestEnd.find(id); end != latestEnd.end()) row.lastResponseEndMs = end->second;
        row.outputSinceInFlight = info.inFlightStartMs && row.lastResponseEndMs && *row.lastResponseEndMs >= *info.inFlightStartMs;
        if (row.phase == Phase::Generating) row.inFlightSinceMs = info.inFlightStartMs;
        addModes(row, info);
        if (row.phase == Phase::Generating) ++snap.generating;
        if (row.phase == Phase::Tools) ++snap.tools;
        snap.agents.push_back(std::move(row));
    }

    scoreAgents(snap, recent, agents, nowMs);
    addRestingRows(snap, recent, nowMs, todayStartMs);
    snap.traffic = traffic_->view(nowMs);
    snap.report = reportFacts(nowMs, snap);

    for (const auto kind : MonitorConfig::allSources()) {
        SourceRow row;
        row.source = kind;
        row.enabled = config_.enabled.contains(kind);
        const auto [path, available] = sourceStatus(kind);
        row.path = path;
        row.available = available;
        row.sessions = sessionCount(kind, todayStartMs);
        if (row.enabled) {
            std::vector<engine::Response> own, ownToday;
            for (const auto& r : responses) {
                if (r.source != kind) continue;
                ownToday.push_back(r);
                if (r.endMs >= nowMs - Store::kRetentionMs) own.push_back(r);
            }
            const auto stats = engine::todayStats(ownToday, todayStartMs, nowMs);
            row.todayOutput = stats.output;
            row.todayInput = stats.input;
            row.todayRequests = stats.requests;
            row.todayCostMicroUsd = stats.costMicroUsd;
            row.unpricedRequests = stats.unpricedRequests;
            std::vector<engine::Agent> ownAgents;
            for (const auto& a : agents) {
                if (a.source == kind) ownAgents.push_back(a);
            }
            const auto ownRate = engine::liveRate(own, ownAgents, nowMs);
            row.liveOutput = ownRate.output;
            row.liveTotal = ownRate.total;
            row.liveEstimatedShare = ownRate.estimatedShare;
            const auto ownCost = engine::liveCost(own, ownAgents, nowMs);
            row.liveCost = ownCost.microUsdPerSecond;
            row.liveCostKnownShare = ownCost.knownShare;
            row.activeAgents = static_cast<int>(std::count_if(snap.agents.begin(), snap.agents.end(), [&](const AgentRow& a) {
                return a.source == kind && a.phase == Phase::Generating;
            }));
        }
        snap.sources.push_back(std::move(row));
    }
    snap.unpricedToday = unpriced::liveParts(store_->today(todayStartMs), store_->localDate(nowMs));
    snap.warnings = warnings();
    snap.warnings.unfinalized = today.unfinalized;
    addRemoteSources(snap);
    if (remote_->tracking()) addHosts(snap, responses, agents, nowMs, todayStartMs);
    // METRICS 6.8: only enabled sources count; the live value of the set joins its peak. With hosts, over the cells of
    // the selected hosts (DESIGN 13).
    for (const auto& set : peakSets_) {
        if (!set.sources && !set.hosts) {
            snap.peakSets.push_back(snap.peakToday);
            continue;
        }
        double setLive = 0;
        if (!set.hosts) {
            for (const auto& row : snap.sources) {
                if (row.enabled && set.containsSource(row.source)) setLive += row.liveOutput;
            }
        } else if (remote_->tracking()) {
            for (const auto& cell : snap.hostSources) {
                if (set.contains(cell.source, cell.host)) setLive += cell.liveOutput;
            }
        } else if (set.containsHost(std::string(remote::kLocalHost))) {
            for (const auto& row : snap.sources) {
                if (row.enabled && set.containsSource(row.source)) setLive += row.liveOutput;
            }
        }
        const auto member = [&](const engine::Response& r) { return config_.enabled.contains(r.source) && set.contains(r.source, r.host); };
        snap.peakSets.push_back(std::max(engine::setPeak(responses, member, todayStartMs, nowMs), setLive));
    }
    return snap;
}

Warnings Monitor::warnings() const {
    Warnings w;
    w.partialHistory = partialHistory_;
    std::int64_t malformed = removedMalformed_;
    int unreadable = 0;
    for (const auto& [path, file] : files_) {
        malformed += file->parser->malformedLines();
        unreadable += file->unreadable ? 1 : 0;
        if (const auto* conversation = dynamic_cast<const antigravity::Parser*>(file->parser.get()); conversation && conversation->unsupported()) {
            if (std::find(w.unsupported.begin(), w.unsupported.end(), SourceKind::Antigravity) == w.unsupported.end()) {
                w.unsupported.push_back(SourceKind::Antigravity);
            }
        }
    }
    if (openClaw_) malformed += openClaw_->malformedLines();
    if (hermes_) malformed += hermes_->malformedLines();
    if (openCode_) {
        bool unsupported = false;
        for (const auto& source : openCode_->sources()) {
            if (source->status() == opencode::Status::Unreadable) ++unreadable;
            unsupported |= source->status() == opencode::Status::Unsupported;
        }
        if (unsupported) w.unsupported.push_back(SourceKind::OpenCode);
    }
    if (zcode_) {
        for (const auto& source : zcode_->sources()) unreadable += source->unreadable() ? 1 : 0;
        if (zcode_->unsupported()) w.unsupported.push_back(SourceKind::ZCode);
    }
    if (alma_) {
        for (const auto& source : alma_->sources()) unreadable += source->unreadable() ? 1 : 0;
        if (alma_->unsupported()) w.unsupported.push_back(SourceKind::Alma);
    }
    if (openClaw_ && openClaw_->unsupported()) w.unsupported.push_back(SourceKind::OpenClaw);
    if (devin_) {
        malformed += devin_->malformedRows();
        unreadable += devin_->unreadableCount();
        if (devin_->unsupported()) w.unsupported.push_back(SourceKind::Devin);
    }
    if (qoder_) {
        malformed += qoder_->malformedRows();
        unreadable += qoder_->unreadableCount();
        if (qoder_->unsupported()) w.unsupported.push_back(SourceKind::Qoder);
    }
    if (openBitFun_) {
        malformed += openBitFun_->malformedLines();
        unreadable += openBitFun_->unreadableCount();
    }
    if (miniMax_) {
        malformed += miniMax_->malformedRows();
        unreadable += miniMax_->unreadableCount();
        if (miniMax_->unsupported()) w.unsupported.push_back(SourceKind::MiniMaxCode);
    }
    w.malformedLines = malformed;
    w.unreadableFiles = unreadable;
    return w;
}

}  // namespace agentspeed
