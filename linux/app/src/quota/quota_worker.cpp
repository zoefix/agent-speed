#include "quota/quota_worker.hpp"

#include <QDateTime>
#include <QElapsedTimer>
#include <algorithm>
#include <QMetaObject>

#include "agentspeed/quota/bridge.hpp"
#include "agentspeed/quota/cli_cache.hpp"
#include "agentspeed/quota/cli_quota.hpp"
#include "agentspeed/quota/codex.hpp"
#include "agentspeed/quota/codex_sign_in.hpp"
#include "agentspeed/quota/desktop_reader.hpp"
#include "agentspeed/quota/estimate/estimator.hpp"
#include "agentspeed/quota/estimate/sign_in.hpp"
#include "agentspeed/quota/paths.hpp"
#include "agentspeed/quota/presence.hpp"
#include "agentspeed/quota/sources.hpp"
#include "agentspeed/quota/vendor_service.hpp"
#include "agentspeed/traffic_linux.hpp"
#include "quota/quota_transport.hpp"
#include "quota/secret_service.hpp"

namespace quota = agentspeed::quota;
using agentspeed::SourceKind;

namespace {

constexpr std::int64_t kBridgeCheckMs = 60'000;
// QUOTAS 10.3: the estimate is built at most this often, and no sooner than so many times what the last build took.
constexpr std::int64_t kEstimateIntervalMs = 5'000;
constexpr std::int64_t kEstimateRestFactor = 20;

// The home as the readers see it, with the user's own environment.
agentspeed::traffic::Env linuxEnv() {
    agentspeed::traffic::Env env;
    env.platform = agentspeed::traffic::Platform::Linux;
    if (const char* home = std::getenv("HOME")) env.home = home;
    const auto self = agentspeed::traffic::sampler::ownProcess();
    env.appPid = self.first;
    env.appStart = self.second;
    return env;
}

QString code(const std::optional<quota::VendorStatus>& status) {
    return status ? QString::fromUtf8(quota::vendorStatusId(status->kind)) : QString();
}

// The settings file as Settings shows it, `~` for the home.
QString abbreviated(const std::string& path) {
    const auto home = quota::homeFolder(quota::processEnvironment());
    if (!home.empty() && home != "/" && path.rfind(home + "/", 0) == 0) return QStringLiteral("~") + QString::fromStdString(path.substr(home.size()));
    return QString::fromStdString(path);
}

}  // namespace

QuotaWorker::QuotaWorker(std::shared_ptr<quota::CodexCollector> codex, QString helperSource, std::shared_ptr<quota::estimate::Estimator> estimator)
    : codex_(std::move(codex)), helperSource_(std::move(helperSource)), estimator_(std::move(estimator)) {}

QuotaWorker::~QuotaWorker() {
    if (transport_) transport_->abortAll();
    // QUOTAS 10.4: estimate.json at quit.
    if (estimator_ && estimatedMs_) estimator_->save(QDateTime::currentMSecsSinceEpoch(), true);
}

void QuotaWorker::start() {
    const auto environment = quota::processEnvironment();
    transport_ = std::make_unique<QuotaTransport>();
    secrets_ = std::make_unique<SecretService>();
    quota::VendorServiceOptions options;
    options.wake = [this] { QMetaObject::invokeMethod(this, &QuotaWorker::tick, Qt::QueuedConnection); };
    options.log = [](std::string_view host, int status) { qInfo("quota: %.*s %d", static_cast<int>(host.size()), host.data(), status); };
    // QUOTAS 9.4: agy's usage report, on this computer only (never on a remote host).
    options.agyReport = std::make_shared<quota::AgyReporter>(quota::VendorEnvironment::system());
    vendors_ = std::make_unique<quota::VendorService>(quota::VendorEnvironment::system(), *transport_, *secrets_, std::move(options));
    desktop_ = std::make_unique<quota::desktop::Reader>(quota::desktopCacheFolder(environment));
    const auto paths = quota::bridge::Paths::forComputer(environment);
    cliFile_ = std::make_unique<quota::cli::FileReader>(paths.quotaFile());
    cliCache_ = std::make_unique<quota::cli::CacheReader>(quota::claudeAccountFile(environment));
    bridge_ = std::make_unique<quota::bridge::Bridge>(paths);
    codexMarker_ = std::make_unique<quota::SignInMarker>(quota::SignInKind::Codex, quota::codexAuthFile(environment));
    claudeMarker_ = std::make_unique<quota::SignInMarker>(quota::SignInKind::ClaudeCode, quota::claudeAccountFile(environment));
    codexHomes_ = std::make_unique<quota::CodexHomeSignIns>(agentspeed::paths::OrcaCodexFolders::of(environment, quota::homeFolder(environment)));
    codexAccount_ = std::make_unique<quota::estimate::AccountFile>(quota::estimate::AccountSource::Codex, quota::codexAuthFile(environment));
    claudeAccount_ = std::make_unique<quota::estimate::AccountFile>(quota::estimate::AccountSource::ClaudeCode, quota::claudeAccountFile(environment));
    running_ = std::make_unique<quota::RunningSources>(linuxEnv());
    processes_ = std::make_unique<agentspeed::traffic::sampler::ProcessReader>();
    timer_ = new QTimer(this);
    timer_->setInterval(1000);
    connect(timer_, &QTimer::timeout, this, &QuotaWorker::tick);
    timer_->start();
    tick();
}

bool QuotaWorker::on(std::string_view key) const { return settings_.switchesOn.contains(key); }

bool QuotaWorker::enabled(SourceKind source) const { return settings_.enabled.contains(source); }

void QuotaWorker::setSettings(QuotaWorkerSettings settings) {
    if (settings == settings_) return;
    // A switch turned on reads its local files at once.
    for (const auto& key : settings.switchesOn) {
        if (!settings_.switchesOn.contains(key)) readLocalNow_ = true;
    }
    settings_ = std::move(settings);
    if (timer_) tick();
}

void QuotaWorker::checkNow() {
    readLocalNow_ = true;
    bridgeCheckedMs_.reset();
    cliCheckedMs_.reset();
    if (timer_) tick();
}

void QuotaWorker::refreshBridge(std::int64_t nowMs) {
    const bool bridgeOn = on("quotaClaudeCli");
    if (!bridgeOn) {
        cliState_ = cliFailure_.isEmpty() ? QStringLiteral("off") : cliFailure_;
        bridgeCheckedMs_.reset();
        helperInstalled_ = false;
        return;
    }
    // At every launch while it is on, the copy follows the helper beside the app (QUOTAS 5.1).
    if (!helperInstalled_) helperInstalled_ = bridge_->installHelper(helperSource_.toStdString());
    if (!bridgeCheckedMs_ || nowMs - *bridgeCheckedMs_ >= kBridgeCheckMs) {
        bridgeCheckedMs_ = nowMs;
        cliState_ = QString::fromUtf8(quota::bridge::statusId(bridge_->status()));
    }
    // Ours: waiting until the quota file exists, then ok, as soon as the 5 s reader sees it (QUOTAS 5.4).
    if (cliState_ == QLatin1String("waiting") || cliState_ == QLatin1String("ok")) {
        cliState_ = cliFile_->hasFile() ? QStringLiteral("ok") : QStringLiteral("waiting");
    }
}

void QuotaWorker::enableCli() {
    if (!bridge_) return;
    const auto result = bridge_->turnOn(helperSource_.toStdString());
    if (result == quota::bridge::TurnOnResult::On) {
        cliFailure_.clear();
        helperInstalled_ = true;
        bridgeCheckedMs_.reset();
        emit cliEnabled(true, {});
    } else {
        cliFailure_ = result == quota::bridge::TurnOnResult::Unreadable ? QStringLiteral("unreadable") : QStringLiteral("failed");
        emit cliEnabled(false, cliFailure_);
    }
    tick();
}

void QuotaWorker::disableCli() {
    if (!bridge_) return;
    bridge_->turnOff();
    cliFailure_.clear();
    emit cliDisabled();
    tick();
}

void QuotaWorker::saveZcodeKey(QString key) {
    if (!secrets_) return;
    auto bytes = key.toStdString();
    key.fill(QLatin1Char('\0'));
    key.clear();
    if (secrets_->store(quota::zcodeKeyAttributes(), "Agent Speed ZCode API key", bytes)) zcodeKeySaved_ = true;
    std::fill(bytes.begin(), bytes.end(), '\0');
    if (vendors_) vendors_->zcodeKeyChanged();
    tick();
}

void QuotaWorker::removeZcodeKey() {
    if (!secrets_) return;
    secrets_->remove(quota::zcodeKeyAttributes());
    zcodeKeySaved_ = secrets_->has(quota::zcodeKeyAttributes());
    if (vendors_) vendors_->zcodeKeyChanged();
    tick();
}

void QuotaWorker::tick() {
    if (!timer_) return;
    const auto nowMs = QDateTime::currentMSecsSinceEpoch();
    const bool codexOn = enabled(SourceKind::Codex) && on("quotaCodex");
    const bool desktopOn = enabled(SourceKind::ClaudeDesktop) && on("quotaClaudeDesktop");
    const bool cliOn = enabled(SourceKind::ClaudeCode) && on("quotaClaudeCli");
    bool anyOn = codexOn || desktopOn || cliOn;
    for (const auto& route : quota::sourceRoutes()) anyOn = anyOn || (enabled(route.source) && on(route.switchKey));

    // QUOTAS 6: a light listing every 15 s while any route reads (the card, the vendors' cadence, Desktop's start).
    if (anyOn && (!listedMs_ || nowMs - *listedMs_ >= quota::RunningSources::kListIntervalMs)) {
        listedMs_ = nowMs;
        running_->update(processes_->read());
    } else if (!anyOn) {
        listedMs_.reset();
    }
    const auto& running = running_->running();

    codex_->setEnabled(codexOn);
    desktop_->tick({nowMs, desktopOn, running_->runs(SourceKind::ClaudeDesktop), running_->claudeDesktopStarted()});
    // The quota file every 5 s while the bridge is on (QUOTAS 5.5 Reader), at once when it turns on.
    if (!cliOn) {
        cliCheckedMs_.reset();
        cliFile_->refresh(false);
    } else if (!cliCheckedMs_ || nowMs - *cliCheckedMs_ >= quota::cli::FileReader::kCheckIntervalMs) {
        cliCheckedMs_ = nowMs;
        cliFile_->refresh(true);
    }
    // Claude Code's usage cache with the signed-in marker's cadence (QUOTAS 5.6, 6).
    cliCache_->refresh(nowMs, cliOn);
    cliSnapshot_ = quota::cli::joined(cliFile_->snapshot(), cliCache_->snapshot());
    refreshBridge(nowMs);
    // Whether a ZCode key is saved, asked of the keyring only once its switch is on (nothing is unlocked or read).
    if (!zcodeKeyKnown_ && enabled(SourceKind::ZCode) && on("quotaZcode")) {
        zcodeKeyKnown_ = true;
        zcodeKeySaved_ = secrets_->has(quota::zcodeKeyAttributes());
    }
    codexMarker_->refresh(nowMs, codexOn);
    claudeMarker_->refresh(nowMs, cliOn);
    codexHomes_->refresh(nowMs, codexOn, estimator_ && estimator_->available() ? &estimator_->salt() : nullptr);

    quota::VendorInputs inputs;
    inputs.nowMs = nowMs;
    inputs.networkEnabled = settings_.networkEnabled;
    inputs.enabledSources = settings_.enabled;
    inputs.switchesOn = settings_.switchesOn;
    inputs.qoderConsent = on("quotaQoder");
    inputs.workBuddyConsent = on("quotaWorkBuddy");
    inputs.zcodeRegion = quota::requests::zaiRegionFromId(settings_.zcodeRegion.toStdString()).value_or(quota::requests::ZaiRegion::Global);
    inputs.running = running;
    inputs.dashboardOpen = settings_.dashboardOpen;
    inputs.readLocalNow = readLocalNow_;
    readLocalNow_ = false;
    vendors_->tick(inputs);
    feedEstimate(nowMs, codexOn, cliOn, desktopOn);
    publish(nowMs);
}

void QuotaWorker::feedEstimate(std::int64_t nowMs, bool codexOn, bool cliOn, bool desktopOn) {
    namespace est = quota::estimate;
    if (!estimator_ || !estimator_->available()) return;
    const auto& salt = estimator_->salt();
    estimator_->setCodexEnabled(codexOn);
    codexAccount_->refresh(nowMs, codexOn, salt);
    estimator_->setCodexAccount(nowMs, codexAccount_->account());
    estimator_->addCodexHomeKeys(codexHomes_->keys());
    // Desktop shares the CLI's account only by the CLI's organization (QUOTAS 10.1).
    claudeAccount_->refresh(nowMs, cliOn || (desktopOn && enabled(SourceKind::ClaudeCode)), salt);
    estimator_->setClaudeAccount(nowMs, claudeAccount_->account());
    const auto feed = [&](SourceKind source, const std::optional<quota::Snapshot>& snapshot, std::optional<std::string> orgKey) {
        if (!snapshot || snapshot->windows.empty()) return;
        // Claude Code's windows each have their own time (QUOTAS 5.6 Estimate): the estimator takes those that moved
        // forward whenever the snapshot changes, though its newest time may stay.
        if (source == SourceKind::ClaudeCode) {
            if (cliFed_ == snapshot) return;
            cliFed_ = snapshot;
        } else {
            const auto fed = fedMs_.find(source);
            if (fed != fedMs_.end() && fed->second == snapshot->observedMs) return;
            fedMs_[source] = snapshot->observedMs;
        }
        est::SnapshotEvent event;
        event.source = std::string(agentspeed::sourceId(source));
        event.observedMs = snapshot->observedMs;
        event.windows = snapshot->windows;
        event.orgKey = std::move(orgKey);
        estimator_->addSnapshot(std::move(event));
    };
    if (cliOn) feed(SourceKind::ClaudeCode, cliSnapshot_, std::nullopt);
    if (desktopOn) {
        const auto& url = desktop_->snapshotUrl();
        feed(SourceKind::ClaudeDesktop, desktop_->snapshot(), url ? est::desktopOrgKey(*url, salt) : std::nullopt);
    }
    const auto& readings = vendors_->readings();
    for (const auto route : quota::kVendorRoutes) {
        if (route == quota::VendorRoute::GrokBuildLive) continue;
        const auto source = quota::vendorRouteSource(route);
        const auto sources = route == quota::VendorRoute::Qoder ? std::vector<SourceKind>{SourceKind::Qoder, SourceKind::QoderCli}
                                                                : std::vector<SourceKind>{source};
        for (const auto s : sources) {
            if (enabled(s) && on(quota::routeOf(s)->switchKey)) feed(s, readings.snapshot(s), std::nullopt);
        }
    }
}

void QuotaWorker::publish(std::int64_t nowMs) {
    QuotaPublication out;
    const auto& readings = vendors_->readings();
    const auto runs = [&](SourceKind source) { return running_->runs(source) || readings.runs(source); };
    const auto codexShown = codex_->snapshot(nowMs);
    if (enabled(SourceKind::Codex) && on("quotaCodex")) {
        out.sources.push_back({SourceKind::Codex, codexShown, runs(SourceKind::Codex), codexMarker_->signedIn() || codexHomes_->signedIn()});
    }
    if (enabled(SourceKind::ClaudeCode) && on("quotaClaudeCli")) {
        out.sources.push_back({SourceKind::ClaudeCode, cliSnapshot_, runs(SourceKind::ClaudeCode), claudeMarker_->signedIn()});
    }
    if (enabled(SourceKind::ClaudeDesktop) && on("quotaClaudeDesktop")) {
        out.sources.push_back({SourceKind::ClaudeDesktop, desktop_->snapshot(), runs(SourceKind::ClaudeDesktop),
                               quota::desktopSignedIn(desktop_->snapshot(), nowMs)});
    }
    for (const auto route : quota::kVendorRoutes) {
        if (route == quota::VendorRoute::GrokBuildLive) continue;
        const auto source = quota::vendorRouteSource(route);
        const auto sources = route == quota::VendorRoute::Qoder ? std::vector<SourceKind>{SourceKind::Qoder, SourceKind::QoderCli}
                                                                : std::vector<SourceKind>{source};
        for (const auto s : sources) {
            if (!enabled(s) || !on(quota::routeOf(s)->switchKey)) continue;
            out.sources.push_back({s, readings.snapshot(s), runs(s), readings.signedIn(s)});
        }
    }
    std::sort(out.sources.begin(), out.sources.end(), [](const auto& a, const auto& b) { return a.source < b.source; });
    for (const auto route : quota::kVendorRoutes) {
        const auto key = route == quota::VendorRoute::GrokBuildLive ? std::string(quota::kGrokLiveSwitch)
                                                                    : std::string(quota::routeOf(quota::vendorRouteSource(route))->switchKey);
        const auto status = readings.status(route);
        if (!status) continue;
        out.statuses[QString::fromStdString(key)] = {code(status), QString::fromStdString(status->host), status->okMs};
    }
    out.cliState = cliState_;
    out.cliPath = abbreviated(bridge_->paths().settingsFile);
    if (cliState_ != QLatin1String("off")) {
        const auto& snapshot = cliFile_->snapshot();
        out.statuses[QStringLiteral("quotaClaudeCli")] = {cliState_, {}, snapshot ? snapshot->observedMs : 0};
    }
    out.zcodeKeySaved = zcodeKeySaved_;
    // QUOTAS 10: the estimates of the shown sources.
    if (estimator_ && estimator_->available() &&
        (!estimatedMs_ || nowMs - *estimatedMs_ >= std::max(kEstimateIntervalMs, kEstimateRestFactor * estimateTookMs_))) {
        estimatedMs_ = nowMs;
        QElapsedTimer clock;
        clock.start();
        std::set<std::pair<std::string, std::string>> shown = settings_.hostShown;
        for (const auto& s : out.sources) {
            if (s.snapshot && !s.snapshot->windows.empty()) shown.emplace(std::string(quota::estimate::kLocal), std::string(agentspeed::sourceId(s.source)));
        }
        estimates_.clear();
        for (auto& [key, entries] : estimator_->build(nowMs, shown, codexShown)) estimates_[QString::fromStdString(key)] = std::move(entries);
        estimateTookMs_ = clock.elapsed();
        estimator_->save(nowMs);
    }
    out.estimates = estimates_;
    if (last_ && last_->sources == out.sources && last_->statuses == out.statuses && last_->cliState == out.cliState &&
        last_->cliPath == out.cliPath && last_->zcodeKeySaved == out.zcodeKeySaved && last_->estimates == out.estimates) {
        return;
    }
    last_ = out;
    emit published(std::move(out));
}
