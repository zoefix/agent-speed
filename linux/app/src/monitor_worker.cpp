#include "monitor_worker.hpp"

#include "agentspeed/quota/codex.hpp"

#include <QDate>
#include <QDateTime>
#include <QTimer>
#include <QVariantList>
#include <algorithm>
#include <set>

#include "agentspeed/character/store.hpp"
#include "agentspeed/demo.hpp"
#include "agentspeed/history.hpp"
#include "agentspeed/money.hpp"
#include "agentspeed/price_book.hpp"
#include "agentspeed/quota/estimate/estimator.hpp"
#include "agentspeed/unpriced.hpp"
#include "format.hpp"
#include "heat.hpp"
#include "perf_card.hpp"
#include "strings.hpp"

namespace {

using agentspeed::money::Decimal;

qint64 localMidnightMs(qint64 nowMs) {
    const auto now = QDateTime::fromMSecsSinceEpoch(nowMs);
    return QDateTime(now.date(), QTime(0, 0)).toMSecsSinceEpoch();
}

QString sourceKey(agentspeed::SourceKind kind) { return QString::fromUtf8(agentspeed::sourceId(kind)); }

}  // namespace

MonitorWorker::MonitorWorker(const Strings* strings, bool demo, WorkerOptions options)
    : strings_(strings), demo_(demo), options_(std::move(options)) {}

MonitorWorker::~MonitorWorker() = default;

void MonitorWorker::setOptions(WorkerOptions options, bool reconfigure) {
    std::lock_guard lock(optionsMutex_);
    pending_ = std::move(options);
    restartPending_ |= reconfigure;
}

void MonitorWorker::setPerfBaselines(std::map<std::pair<agentspeed::SourceKind, std::string>, double> baselines) {
    std::lock_guard lock(optionsMutex_);
    pendingBaselines_ = std::move(baselines);
}

void MonitorWorker::setScoreSets(std::vector<std::optional<std::vector<agentspeed::SourceKind>>> sets) {
    std::lock_guard lock(optionsMutex_);
    pendingSets_ = std::move(sets);
}

void MonitorWorker::requestReprice() {
    std::lock_guard lock(optionsMutex_);
    pendingReprice_ = true;
}

void MonitorWorker::restoreTraffic(TrafficRows rows) {
    std::lock_guard lock(optionsMutex_);
    pendingTraffic_ = std::move(rows);
}

TrafficRows MonitorWorker::trafficToday() {
    return monitor_ ? monitor_->trafficToday(QDateTime::currentMSecsSinceEpoch()) : TrafficRows{};
}

void MonitorWorker::start() {
    const qint64 now = QDateTime::currentMSecsSinceEpoch();
    startMonitor(now);
    timer_ = new QTimer(this);
    timer_->setInterval(500);
    connect(timer_, &QTimer::timeout, this, &MonitorWorker::tick);
    timer_->start();
    tick();
}

void MonitorWorker::startMonitor(qint64 now) {
    // A restart (new folders, sources) keeps today's traffic measured so far.
    const TrafficRows carried = monitor_ ? monitor_->trafficToday(now) : TrafficRows{};
    monitor_ = std::make_unique<agentspeed::Monitor>(options_.config);
    if (options_.codexQuota || options_.estimator) {
        monitor_->setRateLimitObserver([quota = options_.codexQuota, estimator = options_.estimator](const agentspeed::quota::RateLimitLine& line) {
            if (quota) quota->observe(line);
            if (estimator) estimator->observe(line);
        });
        monitor_->setCodexHomesObserver([quota = options_.codexQuota, estimator = options_.estimator](const agentspeed::quota::CodexHomes& homes) {
            if (quota) quota->setSeveralHomes(homes.several);
            if (estimator) estimator->setCodexHomes(homes);
        });
    }
    monitor_->restoreTraffic(carried);
    monitor_->setTrafficEnabled(options_.trafficEnabled);
    monitor_->setPerfBaselines(baselines_);
    monitor_->setScoreSubsets(allSets());
    monitor_->setPeakSubsets(orbSets());
    monitor_->setRestingSubsets(boardSets());
    monitor_->start(now, localMidnightMs(now));
    // A new monitor takes every host's received state as seeded, without reconnecting (REMOTE 7 Monitor restart).
    if (options_.remoteFeed) monitor_->applyRemote(options_.remoteFeed->attach(), now);
    lastPollMs_ = now;
}

bool MonitorWorker::applyRemote(qint64 now) {
    if (!options_.remoteFeed || !monitor_) return false;
    return monitor_->applyRemote(options_.remoteFeed->take(), now);
}

void MonitorWorker::setDemo(bool demo) {
    demo_ = demo;
    peakBefore_ = -1;
    tick();
}

// DESIGN 10: the traffic of this computer, of the enabled sources and of the agents, with display texts.
QVariantMap MonitorWorker::trafficVariant(const agentspeed::Snapshot& snap) const {
    namespace tr = agentspeed::traffic;
    const auto& v = snap.traffic;
    QVariantMap out;
    out.insert(QStringLiteral("enabled"), v.enabled);
    out.insert(QStringLiteral("available"), v.available);
    out.insert(QStringLiteral("includeTools"), options_.trafficIncludeTools);
    const bool bits = options_.trafficBits;
    const auto rate = [&](double value) { return QString::fromStdString(tr::formatRate(value, bits)); };
    const auto total = [](std::uint64_t value) { return QString::fromStdString(tr::formatTotal(static_cast<double>(value))); };
    out.insert(QStringLiteral("machine"), v.machine.has_value());
    out.insert(QStringLiteral("machineRx"), v.machine ? v.machine->rx : 0.0);
    out.insert(QStringLiteral("machineTx"), v.machine ? v.machine->tx : 0.0);
    out.insert(QStringLiteral("machineRxText"), v.machine ? rate(v.machine->rx) : QStringLiteral("–"));
    out.insert(QStringLiteral("machineTxText"), v.machine ? rate(v.machine->tx) : QStringLiteral("–"));
    QVariantList series;
    for (const auto& [rx, tx] : v.machineSeries) series.push_back(QVariantList{rx, tx});
    out.insert(QStringLiteral("series"), series);
    // Sources: enabled ones with traffic today or now, by today's ↓ + ↑; tools per the setting.
    struct Row {
        QString source;
        std::uint64_t rx, tx;
        double liveRx, liveTx;
    };
    std::vector<Row> rows;
    double agentsRx = 0, agentsTx = 0;
    bool agentsKnown = false;
    for (int k = 0; k <= static_cast<int>(agentspeed::SourceKind::Alma); ++k) {
        const auto kind = static_cast<agentspeed::SourceKind>(k);
        if (!options_.config.enabled.contains(kind)) continue;
        Row row{QString::fromUtf8(agentspeed::sourceId(kind)), 0, 0, 0, 0};
        if (const auto it = v.sourcesToday.find(kind); it != v.sourcesToday.end()) {
            row.rx = it->second.rxSelf + (options_.trafficIncludeTools ? it->second.rxTools : 0);
            row.tx = it->second.txSelf + (options_.trafficIncludeTools ? it->second.txTools : 0);
        }
        if (const auto it = v.sources.find(kind); it != v.sources.end()) {
            const auto& r = options_.trafficIncludeTools ? it->second.withTools : it->second.selfOnly;
            if (r) {
                row.liveRx = r->rx;
                row.liveTx = r->tx;
                agentsRx += r->rx;
                agentsTx += r->tx;
                agentsKnown = true;
            }
        }
        if (row.rx + row.tx > 0 || row.liveRx + row.liveTx > 0) rows.push_back(row);
    }
    std::stable_sort(rows.begin(), rows.end(), [](const Row& a, const Row& b) { return a.rx + a.tx > b.rx + b.tx; });
    QVariantList sources;
    for (const auto& r : rows) {
        QVariantMap m;
        m.insert(QStringLiteral("source"), r.source);
        m.insert(QStringLiteral("name"), strings_->t(QStringLiteral("source.") + r.source));
        m.insert(QStringLiteral("todayText"), strings_->fmt(QStringLiteral("traffic.pair"), {total(r.rx), total(r.tx)}));
        m.insert(QStringLiteral("liveRxText"), r.liveRx >= 500 ? rate(r.liveRx) : QStringLiteral("–"));
        m.insert(QStringLiteral("liveTxText"), r.liveTx >= 500 ? rate(r.liveTx) : QStringLiteral("–"));
        sources.push_back(m);
    }
    out.insert(QStringLiteral("sources"), sources);
    // The orb readout: the agents' live rate (sources mode) and this computer's (machine mode).
    out.insert(QStringLiteral("agentsKnown"), agentsKnown && v.available);
    out.insert(QStringLiteral("agentsRx"), agentsRx);
    out.insert(QStringLiteral("agentsTx"), agentsTx);
    out.insert(QStringLiteral("agentsRxText"), rate(agentsRx));
    out.insert(QStringLiteral("agentsTxText"), rate(agentsTx));
    return out;
}

QVariantMap MonitorWorker::toVariant(const agentspeed::Snapshot& snap) const {
    using agentspeed::money::Form;
    const auto& currencies = agentspeed::money::CurrencyTable::bundled();
    const auto& currency = currencies.currencyOrUsd(options_.currency.toStdString());
    const auto rate = Decimal::parse(options_.rate.toStdString()).value_or(Decimal(1));
    const auto language = options_.language.toStdString();
    const auto billable = [&](agentspeed::SourceKind kind) {
        return options_.includeSubscriptions || !options_.subscriptions.contains(sourceKey(kind));
    };

    QVariantMap map;
    map.insert(QStringLiteral("nowMs"), static_cast<qint64>(snap.nowMs));
    map.insert(QStringLiteral("liveOutput"), snap.liveOutput);
    map.insert(QStringLiteral("liveText"), format::speed(snap.liveOutput));
    map.insert(QStringLiteral("compactText"), format::compactSpeed(snap.liveOutput));
    map.insert(QStringLiteral("estimatedShare"), snap.estimatedShare);
    map.insert(QStringLiteral("todayOutputText"), format::tokens(snap.todayOutput));
    map.insert(QStringLiteral("todayRequestsText"), QString::number(snap.todayRequests));
    map.insert(QStringLiteral("todayAverageText"), snap.todayAverage ? format::speed(*snap.todayAverage) : QStringLiteral("–"));
    map.insert(QStringLiteral("peakText"), format::speed(snap.peakToday));
    map.insert(QStringLiteral("peak"), snap.peakToday);
    map.insert(QStringLiteral("todayInputText"), format::tokens(snap.todayInput));
    map.insert(QStringLiteral("heat"), heat::of(snap.liveOutput));
    QVariantList history;
    history.reserve(static_cast<qsizetype>(snap.history.size()));
    for (double v : snap.history) history.push_back(v);
    map.insert(QStringLiteral("history"), history);
    map.insert(QStringLiteral("generating"), snap.generating);
    map.insert(QStringLiteral("tools"), snap.tools);
    map.insert(QStringLiteral("demo"), snap.demo);

    std::map<std::string, QString> hostNames;
    for (const auto& host : snap.hosts) hostNames[host.id] = QString::fromStdString(host.name);
    QVariantList agents;
    for (const auto& a : snap.agents) {
        const auto source = sourceKey(a.source);
        QVariantMap row;
        row.insert(QStringLiteral("id"), QString::fromStdString(a.id));
        // DESIGN 13: `local`, or the remote host with its display name (empty for this computer).
        row.insert(QStringLiteral("host"), QString::fromStdString(a.host));
        row.insert(QStringLiteral("hostName"), a.host == agentspeed::hosts::kLocal ? QString() : hostNames[a.host]);
        row.insert(QStringLiteral("source"), source);
        row.insert(QStringLiteral("sourceName"), strings_->t(QStringLiteral("source.") + source));
        row.insert(QStringLiteral("project"), a.project ? QString::fromStdString(*a.project) : QString());
        row.insert(QStringLiteral("model"), a.model ? QString::fromStdString(*a.model) : QString());
        row.insert(QStringLiteral("phase"), QString::fromUtf8(agentspeed::phaseId(a.phase)));
        row.insert(QStringLiteral("live"), a.liveOutput);
        row.insert(QStringLiteral("liveText"), format::speed(a.liveOutput));
        row.insert(QStringLiteral("depth"), a.depth);
        row.insert(QStringLiteral("subagent"), a.subagent);
        row.insert(QStringLiteral("effort"), a.effort ? QString::fromStdString(*a.effort) : QString());
        row.insert(QStringLiteral("speed"), a.speed ? QString::fromStdString(*a.speed) : QString());
        const auto level = a.effort ? agentspeed::effort_speed::level(*a.effort) : std::nullopt;
        row.insert(QStringLiteral("effortLevel"), level ? *level : -1);
        row.insert(QStringLiteral("effortTop"), a.effort && agentspeed::effort_speed::isTopRung(*a.effort));
        row.insert(QStringLiteral("bolts"), a.speed ? agentspeed::effort_speed::bolts(*a.speed) : 0);
        row.insert(QStringLiteral("effortConfigured"), a.effortConfigured);
        row.insert(QStringLiteral("speedConfigured"), a.speedConfigured);
        row.insert(QStringLiteral("looping"), a.perf && a.perf->workSignals.looping.has_value());
        // CHARACTERS 5, Behavior: the facts a living character reacts to (absent when unknown).
        if (a.inFlightSinceMs) row.insert(QStringLiteral("inFlightSinceMs"), static_cast<qint64>(*a.inFlightSinceMs));
        row.insert(QStringLiteral("outputSinceInFlight"), a.outputSinceInFlight);
        if (a.lastResponseEndMs) row.insert(QStringLiteral("lastResponseEndMs"), static_cast<qint64>(*a.lastResponseEndMs));
        if (a.repeatFailureMs) row.insert(QStringLiteral("repeatFailureMs"), static_cast<qint64>(*a.repeatFailureMs));
        row.insert(QStringLiteral("liveThinking"), a.liveThinking);
        // The row's status as accessibility reads it: the phase, and for an idle agent how long ago it last wrote.
        QString status;
        if (a.phase == agentspeed::Phase::Generating) {
            status = strings_->t(QStringLiteral("phase.generating"));
        } else if (a.phase == agentspeed::Phase::Tools) {
            status = strings_->t(QStringLiteral("phase.tools"));
        } else {
            const auto seconds = a.lastLineMs ? std::max<std::int64_t>(0, (snap.nowMs - *a.lastLineMs) / 1000) : 0;
            const auto ago = seconds < 10   ? strings_->t(QStringLiteral("time.justNow"))
                             : seconds < 60 ? strings_->fmt(QStringLiteral("time.secondsAgo"), {static_cast<qlonglong>(seconds)})
                                            : strings_->fmt(QStringLiteral("time.minutesAgo"), {static_cast<qlonglong>(seconds / 60)});
            status = strings_->t(QStringLiteral("phase.idle")) + QStringLiteral(" · ") + ago;
        }
        row.insert(QStringLiteral("status"), status);
        perf_card::cell(a, *strings_, row);
        auto card = perf_card::card(a, *strings_, strings_->t(QStringLiteral("source.") + source));
        // DESIGN 13: a remote agent's card names its host first.
        if (a.host != agentspeed::hosts::kLocal) {
            auto facts = card.value(QStringLiteral("facts")).toStringList();
            facts.prepend(strings_->fmt(QStringLiteral("remote.card.host"), {hostNames[a.host]}));
            card.insert(QStringLiteral("facts"), facts);
            card.insert(QStringLiteral("a11y"), card.value(QStringLiteral("a11y")).toString() + QLatin1Char('\n') + facts.front());
        }
        // DESIGN 10: an agent tree with attributed traffic today shows its download after the detail line.
        if (const auto it = snap.traffic.agentsToday.find(a.id); snap.traffic.enabled && it != snap.traffic.agentsToday.end()) {
            const auto rx = it->second.rxSelf + (options_.trafficIncludeTools ? it->second.rxTools : 0);
            const auto tx = it->second.txSelf + (options_.trafficIncludeTools ? it->second.txTools : 0);
            if (rx + tx > 0) {
                row.insert(QStringLiteral("trafficSuffix"),
                           QStringLiteral("↓ ") + QString::fromStdString(agentspeed::traffic::formatTotal(static_cast<double>(rx))));
                auto facts = card.value(QStringLiteral("facts")).toStringList();
                facts << strings_->fmt(QStringLiteral("traffic.agent.tooltip"),
                                        {strings_->fmt(QStringLiteral("traffic.pair"),
                                                        {QString::fromStdString(agentspeed::traffic::formatTotal(static_cast<double>(rx))),
                                                         QString::fromStdString(agentspeed::traffic::formatTotal(static_cast<double>(tx)))})});
                card.insert(QStringLiteral("facts"), facts);
            }
        }
        row.insert(QStringLiteral("card"), card);
        agents.push_back(row);
    }
    map.insert(QStringLiteral("agents"), agents);

    // 性能 and 思考 of every requested source set (DESIGN 10, 12); the first is every enabled source.
    QVariantList sets;
    const auto setPrices = options_.config.prices ? options_.config.prices->current() : agentspeed::pricing::PriceBook::bundled();
    for (const auto& set : snap.scoreSets) {
        QVariantMap value;
        value.insert(QStringLiteral("form"), QString::fromUtf8(agentspeed::perf::formId(set.value.form)));
        value.insert(QStringLiteral("shown"), set.value.shown ? static_cast<qlonglong>(*set.value.shown) : -1);
        value.insert(QStringLiteral("text"), set.value.shown ? format::perfCompact(*set.value.shown) : QStringLiteral("–"));
        value.insert(QStringLiteral("fullText"), set.value.shown ? format::perfFull(*set.value.shown) : QStringLiteral("–"));
        value.insert(QStringLiteral("agent"), set.value.agent ? QString::fromStdString(*set.value.agent) : QString());
        value.insert(QStringLiteral("scored"), static_cast<int>(set.scored));
        value.insert(QStringLiteral("provisional"), set.value.shown && set.provisional);
        value.insert(QStringLiteral("words"), set.value.shown ? perf_card::scoreWords(*strings_, *set.value.shown, set.provisional,
                                                                                         set.value.form == agentspeed::perf::Form::Resting, set.scored)
                                                              : QString());
        value.insert(QStringLiteral("liveThinking"), set.liveThinking);
        value.insert(QStringLiteral("thinkingText"), format::speed(set.liveThinking));
        value.insert(QStringLiteral("generating"), set.generating);
        // A `character` orb's 首字 row and models card (METRICS 6.9 Readouts of a set), each model with its vendor.
        if (set.firstLatency.ms) value.insert(QStringLiteral("firstLatencyMs"), *set.firstLatency.ms);
        QVariantList models;
        for (const auto& m : set.models) {
            QVariantMap row;
            row.insert(QStringLiteral("model"), QString::fromStdString(m.model));
            row.insert(QStringLiteral("speed"), m.shown() ? static_cast<qlonglong>(*m.shown()) : -1);
            const auto vendor = agentspeed::character::vendors::resolve(m.model, m.source, setPrices.get()).vendor;
            row.insert(QStringLiteral("vendor"), vendor ? QString::fromStdString(*vendor) : QString());
            models.push_back(row);
        }
        value.insert(QStringLiteral("models"), models);
        QString project;
        for (const auto& a : snap.agents) {
            if (set.value.agent && a.id == *set.value.agent) project = a.project ? QString::fromStdString(*a.project) : QString();
        }
        value.insert(QStringLiteral("project"), project);
        sets.push_back(value);
    }
    map.insert(QStringLiteral("scoreSets"), sets);
    map.insert(QStringLiteral("traffic"), trafficVariant(snap));

    // DESIGN 9: money values sum the billable sources (9.4); a partly unpriced value carries `≥`.
    double liveCost = 0, liveOutput = 0, knownWeight = 0, weight = 0;
    std::int64_t todayCost = 0, unpriced = 0;
    QVariantList sources;
    for (const auto& s : snap.sources) {
        const auto source = sourceKey(s.source);
        QVariantMap row;
        row.insert(QStringLiteral("source"), source);
        row.insert(QStringLiteral("name"), strings_->t(QStringLiteral("source.") + source));
        row.insert(QStringLiteral("enabled"), s.enabled);
        row.insert(QStringLiteral("available"), s.available);
        row.insert(QStringLiteral("path"), QString::fromStdString(s.path));
        row.insert(QStringLiteral("sessions"), s.sessions);
        row.insert(QStringLiteral("live"), s.liveOutput);
        row.insert(QStringLiteral("today"), static_cast<qint64>(s.todayOutput));
        row.insert(QStringLiteral("todayText"), format::tokens(s.todayOutput));
        const auto cost = agentspeed::money::format(agentspeed::money::amount(s.todayCostMicroUsd, rate), currency, language, Form::Amount);
        row.insert(QStringLiteral("todayCostText"), QString::fromStdString(cost.text));
        row.insert(QStringLiteral("unpriced"), static_cast<qint64>(s.unpricedRequests));
        row.insert(QStringLiteral("todayCost"), static_cast<qint64>(s.todayCostMicroUsd));
        row.insert(QStringLiteral("todayRequests"), static_cast<qint64>(s.todayRequests));
        row.insert(QStringLiteral("subscribed"), options_.subscriptions.contains(source));
        sources.push_back(row);
        if (!s.enabled || !billable(s.source)) continue;
        liveCost += s.liveCost;
        liveOutput += s.liveOutput;
        const double w = std::max(s.liveOutput, 1e-9);
        weight += w;
        knownWeight += w * s.liveCostKnownShare;
        todayCost += s.todayCostMicroUsd;
        unpriced += s.unpricedRequests;
    }
    map.insert(QStringLiteral("sources"), sources);
    map.insert(QStringLiteral("hosts"), hostsVariant(snap));
    map.insert(QStringLiteral("hostSources"), hostSourcesVariant(snap));
    const double knownShare = weight > 0 ? knownWeight / weight : 1;
    const auto liveMoney = agentspeed::money::format(agentspeed::money::ratePerSecond(liveCost, rate), currency, language, Form::Rate);
    const auto todayMoney = agentspeed::money::format(agentspeed::money::amount(todayCost, rate), currency, language, Form::Amount);
    const bool livePartial = knownShare < 0.999;
    map.insert(QStringLiteral("costLiveNumber"), QString::fromStdString((livePartial ? "≥" : "") + liveMoney.number));
    map.insert(QStringLiteral("costLiveText"), QString::fromStdString((livePartial ? "≥" : "") + liveMoney.text));
    map.insert(QStringLiteral("costSymbol"), QString::fromStdString(liveMoney.symbol));
    map.insert(QStringLiteral("costCurrency"), options_.currency);
    map.insert(QStringLiteral("costLiveUnknown"), liveOutput > 0 && liveCost == 0 && knownWeight <= 0);
    map.insert(QStringLiteral("costTodayText"),
               todayCost == 0 && unpriced > 0 ? QStringLiteral("–") : QString::fromStdString((unpriced > 0 ? "≥" : "") + todayMoney.text));
    map.insert(QStringLiteral("costUnpriced"), static_cast<qint64>(unpriced));
    map.insert(QStringLiteral("liveCostMicroUsd"), liveCost);
    map.insert(QStringLiteral("priceVersion"), snap.priceVersion);
    // DESIGN 9 Settings → Cost: today's unpriced models by reason (METRICS 9.10 Live), one item per model and reason.
    if (!snap.unpricedToday.empty()) {
        const auto table = options_.config.prices ? options_.config.prices->current() : agentspeed::pricing::PriceBook::bundled();
        const auto today = snap.unpricedToday.front().day;
        std::map<std::pair<std::string, agentspeed::unpriced::Reason>, std::int64_t> items;
        for (const auto& group : agentspeed::unpriced::aggregate(snap.unpricedToday, *table, today, today)) {
            for (const auto& row : group.rows) items[{row.model, row.reason}] += row.requests;
        }
        std::vector<std::pair<std::pair<std::string, agentspeed::unpriced::Reason>, std::int64_t>> ordered(items.begin(), items.end());
        std::stable_sort(ordered.begin(), ordered.end(), [](const auto& a, const auto& b) {
            if (a.second != b.second) return a.second > b.second;
            return a.first.first < b.first.first;
        });
        QStringList list, hints;
        std::set<agentspeed::unpriced::Reason> seen;
        for (const auto& [key, n] : ordered) {
            const auto reason = QStringLiteral("cost.reason.") + QString::fromUtf8(agentspeed::unpriced::reasonId(key.second));
            const auto model = key.first.empty() ? strings_->t(QStringLiteral("cost.noModelName")) : QString::fromStdString(key.first);
            list << strings_->fmt(QStringLiteral("prices.unknownToday.item"), {model, strings_->t(reason)});
            if (seen.insert(key.second).second) hints << strings_->t(reason + QStringLiteral(".hint"));
        }
        if (!list.isEmpty()) {
            map.insert(QStringLiteral("unknownToday"), strings_->fmt(QStringLiteral("prices.unknownToday"), {list.join(strings_->t(QStringLiteral("list.separator")))}));
            map.insert(QStringLiteral("unknownTodayHint"), hints.join(QLatin1Char('\n')));
        }
    }
    QVariantMap warnings;
    warnings.insert(QStringLiteral("partialHistory"), snap.warnings.partialHistory);
    warnings.insert(QStringLiteral("unfinalized"), static_cast<qint64>(snap.warnings.unfinalized));
    warnings.insert(QStringLiteral("unreadableFiles"), snap.warnings.unreadableFiles);
    warnings.insert(QStringLiteral("malformedLines"), static_cast<qint64>(snap.warnings.malformedLines));
    QStringList unsupported;
    for (const auto kind : snap.warnings.unsupported) unsupported.push_back(sourceKey(kind));
    warnings.insert(QStringLiteral("unsupported"), unsupported);
    map.insert(QStringLiteral("warnings"), warnings);
    return map;
}

// DESIGN 13 Dashboard → Hosts and the settings status line: every host's status facts and its cells' sums; empty
// while no remote host is configured.
QVariantList MonitorWorker::hostsVariant(const agentspeed::Snapshot& snap) const {
    using agentspeed::money::Form;
    const auto& currency = agentspeed::money::CurrencyTable::bundled().currencyOrUsd(options_.currency.toStdString());
    const auto rate = Decimal::parse(options_.rate.toStdString()).value_or(Decimal(1));
    const auto language = options_.language.toStdString();
    const auto optionalMs = [](const std::optional<std::int64_t>& ms) { return ms ? QVariant(static_cast<qint64>(*ms)) : QVariant(); };
    QVariantList out;
    for (const auto& h : snap.hosts) {
        QVariantMap row;
        row.insert(QStringLiteral("id"), QString::fromStdString(h.id));
        row.insert(QStringLiteral("name"), QString::fromStdString(h.name));
        row.insert(QStringLiteral("local"), h.local());
        row.insert(QStringLiteral("connected"), h.connected);
        row.insert(QStringLiteral("listed"), h.listed());
        if (h.remote) {
            const auto& r = *h.remote;
            row.insert(QStringLiteral("status"), QString::fromUtf8(r.status.name().data(), static_cast<qsizetype>(r.status.name().size())));
            row.insert(QStringLiteral("inProgress"), r.status.inProgress());
            row.insert(QStringLiteral("needsUser"), r.status.needsUser());
            row.insert(QStringLiteral("retrying"), r.status.retrying());
            row.insert(QStringLiteral("fraction"), r.status.fraction);
            row.insert(QStringLiteral("system"), QString::fromStdString(r.status.system));
            row.insert(QStringLiteral("exitStatus"), r.status.exitStatus);
            row.insert(QStringLiteral("relayProtocol"), static_cast<qint64>(r.status.relayProtocol));
            row.insert(QStringLiteral("retryAtMs"), optionalMs(r.retryAtMs));
            row.insert(QStringLiteral("lastErrorAtMs"), optionalMs(r.lastErrorAtMs));
            row.insert(QStringLiteral("clockOffsetMs"), optionalMs(r.clockOffsetMs));
            row.insert(QStringLiteral("clockSkewed"), r.clockSkewed());
            row.insert(QStringLiteral("relayVersion"), r.relayVersion ? QString::fromStdString(*r.relayVersion) : QString());
            row.insert(QStringLiteral("relayArch"), r.relayArch ? QString::fromStdString(*r.relayArch) : QString());
            row.insert(QStringLiteral("historyTooLarge"), r.historyTooLarge);
        } else {
            row.insert(QStringLiteral("status"), h.local() ? QStringLiteral("connected") : QString());
        }
        row.insert(QStringLiteral("live"), h.liveOutput);
        row.insert(QStringLiteral("liveText"), format::speed(h.liveOutput));
        row.insert(QStringLiteral("liveTotal"), h.liveTotal);
        row.insert(QStringLiteral("liveEstimated"), h.liveEstimated);
        row.insert(QStringLiteral("today"), static_cast<qint64>(h.todayOutput));
        row.insert(QStringLiteral("todayText"), format::tokens(h.todayOutput));
        row.insert(QStringLiteral("todayRequests"), static_cast<qint64>(h.todayRequests));
        row.insert(QStringLiteral("todayCost"), static_cast<qint64>(h.todayCostMicroUsd));
        row.insert(QStringLiteral("unpriced"), static_cast<qint64>(h.unpricedRequests));
        const auto cost = agentspeed::money::format(agentspeed::money::amount(h.todayCostMicroUsd, rate), currency, language, Form::Amount);
        row.insert(QStringLiteral("todayCostText"), h.todayCostMicroUsd == 0 && h.unpricedRequests > 0
                                                        ? QStringLiteral("–")
                                                        : QString::fromStdString((h.unpricedRequests > 0 ? "≥" : "") + cost.text));
        row.insert(QStringLiteral("sessions"), h.sessions);
        out.push_back(row);
    }
    return out;
}

QVariantList MonitorWorker::hostSourcesVariant(const agentspeed::Snapshot& snap) const {
    QVariantList out;
    for (const auto& c : snap.hostSources) {
        QVariantMap row;
        row.insert(QStringLiteral("host"), QString::fromStdString(c.host));
        row.insert(QStringLiteral("source"), sourceKey(c.source));
        row.insert(QStringLiteral("available"), c.available);
        row.insert(QStringLiteral("unsupported"), c.unsupported);
        row.insert(QStringLiteral("sessions"), c.sessions);
        row.insert(QStringLiteral("live"), c.liveOutput);
        row.insert(QStringLiteral("liveTotal"), c.liveTotal);
        row.insert(QStringLiteral("liveEstimated"), c.liveEstimated);
        row.insert(QStringLiteral("liveThinking"), c.thinking.liveThinking());
        row.insert(QStringLiteral("today"), static_cast<qint64>(c.todayOutput));
        row.insert(QStringLiteral("todayText"), format::tokens(c.todayOutput));
        row.insert(QStringLiteral("todayRequests"), static_cast<qint64>(c.todayRequests));
        row.insert(QStringLiteral("todayCost"), static_cast<qint64>(c.todayCostMicroUsd));
        row.insert(QStringLiteral("unpriced"), static_cast<qint64>(c.unpricedRequests));
        QStringList models;
        for (const auto& m : c.unpricedModels) models.push_back(QString::fromStdString(m));
        row.insert(QStringLiteral("unpricedModels"), models);
        out.push_back(row);
    }
    return out;
}

void MonitorWorker::publish(const agentspeed::Snapshot& snap, const std::vector<agentspeed::Completion>& completions, qint64 now,
                            qint64 todayStart) {
    QVariantMap map = toVariant(snap);
    title_.update(options_.totalMetric ? snap.liveTotal : snap.liveOutput, options_.redline, static_cast<double>(steadyMs()) / 1000.0);
    map.insert(QStringLiteral("titleLevel"), title_.level());
    if (!options_.boards.empty()) {
        BoardContext context;
        context.strings = strings_;
        context.currency = options_.currency;
        context.rate = options_.rate;
        context.language = options_.language;
        context.subscriptions = options_.subscriptions;
        context.includeSubscriptions = options_.includeSubscriptions;
        context.totalMetric = options_.totalMetric;
        context.redline = options_.redline;
        context.steadyMs = steadyMs();
        context.day = QDate::currentDate().toString(Qt::ISODate);
        map.insert(QStringLiteral("boards"), boards_.compute(snap, options_.boards, context, sets_.size()));
    }
    // Development aid: AGENT_SPEED_TRAFFIC_DEBUG=1 prints the traffic view (byte counts only) once a second.
    static const bool trafficDebug = qEnvironmentVariableIsSet("AGENT_SPEED_TRAFFIC_DEBUG");
    static qint64 lastDebugSecond = 0;
    if (trafficDebug && now / 1000 != lastDebugSecond) {
        lastDebugSecond = now / 1000;
        const auto& v = snap.traffic;
        QString line = QStringLiteral("traffic machine=%1/%2").arg(v.machine ? v.machine->rx : -1).arg(v.machine ? v.machine->tx : -1);
        for (const auto& [kind, day] : v.sourcesToday) {
            line += QStringLiteral(" %1=%2+%3/%4+%5").arg(QString::fromUtf8(agentspeed::sourceId(kind))).arg(day.rxSelf).arg(day.rxTools).arg(day.txSelf).arg(day.txTools);
        }
        qInfo("%s", qPrintable(line));
    }
    QVariantList events;
    for (const auto& c : completions) {
        QVariantMap event;
        event.insert(QStringLiteral("source"), sourceKey(c.source));
        event.insert(QStringLiteral("output"), static_cast<qint64>(c.output));
        event.insert(QStringLiteral("speed"), c.speed ? *c.speed : -1.0);
        event.insert(QStringLiteral("host"), QString::fromStdString(c.host));
        events.push_back(event);
    }
    map.insert(QStringLiteral("completions"), events);
    bool newPeak = false;
    if (peakBefore_ < 0 || peakDay_ != todayStart) {
        peakBefore_ = snap.peakToday;
        peakDay_ = todayStart;
    } else if (snap.liveOutput >= 20 && snap.liveOutput >= peakBefore_ + 1 && now - lastPeakEventMs_ >= 60'000) {
        newPeak = true;
        lastPeakEventMs_ = now;
    }
    peakBefore_ = std::max({peakBefore_, snap.peakToday, snap.liveOutput});
    map.insert(QStringLiteral("newPeak"), newPeak);
    if (!options_.orbs.empty()) {
        OrbContext context;
        context.currency = options_.currency;
        context.rate = options_.rate;
        context.language = options_.language;
        context.subscriptions = options_.subscriptions;
        context.includeSubscriptions = options_.includeSubscriptions;
        context.totalMetric = options_.totalMetric;
        context.trafficIncludeTools = options_.trafficIncludeTools;
        context.trafficBits = options_.trafficBits;
        context.nowMs = now;
        context.todayStartMs = todayStart;
        context.prices = options_.config.prices ? options_.config.prices->current() : agentspeed::pricing::PriceBook::bundled();
        map.insert(QStringLiteral("orbs"), orbs_.compute(snap, options_.orbs, context, map, sets_.size() + options_.boards.size()));
    }
    emit snapshotReady(map);
}

void MonitorWorker::tick() {
    const qint64 now = QDateTime::currentMSecsSinceEpoch();
    const qint64 todayStart = localMidnightMs(now);
    bool restart = false;
    {
        std::lock_guard lock(optionsMutex_);
        if (pending_) {
            options_ = std::move(*pending_);
            pending_.reset();
            restart = restartPending_;
            restartPending_ = false;
        }
        if (pendingBaselines_) {
            baselines_ = std::move(*pendingBaselines_);
            pendingBaselines_.reset();
            if (monitor_) monitor_->setPerfBaselines(baselines_);
        }
        if (pendingSets_) {
            sets_ = std::move(*pendingSets_);
            pendingSets_.reset();
            if (monitor_) monitor_->setScoreSubsets(allSets());
        }
        if (pendingReprice_ && monitor_) {
            monitor_->repriceToday();
            pendingReprice_ = false;
        }
        if (pendingTraffic_ && monitor_) {
            monitor_->restoreTraffic(*pendingTraffic_);
            pendingTraffic_.reset();
        }
    }
    if (monitor_) monitor_->setTrafficEnabled(options_.trafficEnabled);
    if (monitor_ && (options_.boards != appliedBoards_ || options_.orbs != appliedOrbs_)) {
        appliedBoards_ = options_.boards;
        appliedOrbs_ = options_.orbs;
        monitor_->setScoreSubsets(allSets());
        monitor_->setPeakSubsets(orbSets());
        monitor_->setRestingSubsets(boardSets());
    }
    {
        std::lock_guard lock(optionsMutex_);
        if (monitor_) monitor_->setPerfWatch(watchOn_, watchResponses_, watchCalls_);
    }
    if (restart || (monitor_ && monitor_->restartRequested())) {
        startMonitor(now);
        peakBefore_ = -1;
    }
    const qint64 previous = lastTickMs_;
    lastTickMs_ = now;
    if (demo_) {
        const auto snap = agentspeed::demoSnapshot(now, todayStart, sourceSets());
        publish(snap, agentspeed::demoCompletions(previous, now), now, todayStart);
        const auto sample = std::make_shared<const agentspeed::report::Sample>(agentspeed::report::Sample::from(snap, {}));
        emit lanTick({sample, steadyMs(), now, std::nullopt});
        return;
    }
    if (monitor_ && now - lastTrafficSaveMs_ >= 60'000) {
        if (lastTrafficSaveMs_ > 0) emit trafficSave(monitor_->trafficToday(now));
        lastTrafficSaveMs_ = now;
    }
    std::vector<agentspeed::Completion> completions;
    std::optional<qint64> observed;
    if (now - lastPollMs_ >= 1000) {
        const auto readStart = steadyMs();
        if (monitor_->poll(now, todayStart)) observed = readStart;
        lastPollMs_ = now;
        completions = monitor_->takeCompletions();
    }
    // The hosts' lines arrive between local reads (REMOTE 7); applying them is an observation like a read.
    if (const auto applyStart = steadyMs(); applyRemote(now)) {
        if (!observed) observed = applyStart;
        auto remote = monitor_->takeCompletions();
        completions.insert(completions.end(), remote.begin(), remote.end());
    }
    if (now - lastEstimateMs_ >= 5'000) feedEstimate(now);
    const auto snap = monitor_->snapshot(now, todayStart);
    publish(snap, completions, now, todayStart);
    const auto traffic = agentspeed::report::TrafficSample::from(snap.traffic, options_.trafficIncludeTools, options_.config.enabled, monitor_->epoch());
    const ReportTick tick{std::make_shared<const agentspeed::report::Sample>(agentspeed::report::Sample::from(snap, traffic)), steadyMs(), now, observed};
    emit reportTick(tick);
    emit lanTick(tick);
}

// QUOTAS 10.3: the responses the engine holds (this computer's and the hosts'), priced, for the spend ledger.
void MonitorWorker::feedEstimate(qint64 now) {
    lastEstimateMs_ = now;
    const auto& estimator = options_.estimator;
    if (!estimator || !monitor_) return;
    const auto table = options_.config.prices ? options_.config.prices->current() : agentspeed::pricing::PriceBook::bundled();
    std::vector<std::pair<std::string, agentspeed::quota::estimate::Response>> responses;
    monitor_->forEachPriced([&](const agentspeed::ParsedResponse& r, const std::string& host, std::optional<std::int64_t> cost) {
        if (!agentspeed::history::isQuotaSource(r.source)) return;
        const auto machine = host == agentspeed::remote::kLocalHost ? std::string(agentspeed::quota::estimate::kLocal) : host;
        responses.emplace_back(machine + "\x1f" + r.key, agentspeed::quota::estimate::liveResponseOf(r, machine, cost, *table));
    });
    estimator->setPriceVersion(table->version());
    estimator->putLive(std::move(responses));
}

void MonitorWorker::setReportWatch(bool on, qint64 responses, qint64 calls) {
    std::lock_guard lock(optionsMutex_);
    watchOn_ = on;
    watchResponses_ = responses;
    watchCalls_ = calls;
}

std::vector<agentspeed::hosts::Subset> MonitorWorker::allSets() const {
    std::vector<agentspeed::hosts::Subset> sets;
    for (const auto& sources : sets_) sets.push_back({sources, std::nullopt});
    for (const auto& board : options_.boards) sets.push_back({board.sources, board.hosts});
    for (const auto& orb : options_.orbs) sets.push_back({orb.sources, orb.hosts});
    return sets;
}

std::vector<agentspeed::hosts::Subset> MonitorWorker::boardSets() const {
    std::vector<agentspeed::hosts::Subset> sets;
    for (const auto& board : options_.boards) sets.push_back({board.sources, board.hosts});
    return sets;
}

std::vector<agentspeed::hosts::Subset> MonitorWorker::orbSets() const {
    std::vector<agentspeed::hosts::Subset> sets;
    for (const auto& orb : options_.orbs) sets.push_back({orb.sources, orb.hosts});
    return sets;
}

std::vector<std::optional<std::vector<agentspeed::SourceKind>>> MonitorWorker::sourceSets() const {
    std::vector<std::optional<std::vector<agentspeed::SourceKind>>> sets;
    for (const auto& subset : allSets()) sets.push_back(subset.sources);
    return sets;
}
