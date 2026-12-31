#include <QAccessible>
#include <QDateTime>
#include <QApplication>
#include <QQmlApplicationEngine>
#include <QQmlEngine>
#include <QQmlComponent>
#include <QStandardPaths>
#include <QQmlContext>
#include <QQuickStyle>
#include <QQuickItem>
#include <QQuickWindow>
#include <QStyle>
#include <QThread>
#include <QTimer>

#include "agentspeed/price_book.hpp"
#include "app_state.hpp"
#include "appearance.hpp"
#include "board/board_store.hpp"
#include "board/board_windows.hpp"
#include "catalog.hpp"
#include "flyout.hpp"
#include "history_service.hpp"
#include "lan/lan_controller.hpp"
#include "graphics.hpp"
#include "monitor_worker.hpp"
#include "network_service.hpp"
#include "orb/orb_accessible.hpp"
#include "orb/orb_window.hpp"
#include "characters/character_library.hpp"
#include "orbs/character_demo.hpp"
#include "orbs/orb_manager.hpp"
#include "orb/character/character_session.hpp"
#include "orb/preview.hpp"
#include "hero/hero_item.hpp"
#include "preferences.hpp"
#include "agentspeed/quota/codex.hpp"
#include "agentspeed/quota/estimate/estimator.hpp"
#include "agentspeed/quota/paths.hpp"
#include "quota/quota_service.hpp"
#include "quota/quota_view.hpp"
#include "remote_hosts_view.hpp"
#include "remote_service.hpp"
#include "remote_trace.hpp"
#include "source_locations_view.hpp"
#include "report/report_controller.hpp"
#include "share/share_card_item.hpp"
#include "share/share_controller.hpp"
#include "share/share_harness.hpp"
#include "strings.hpp"
#include "system/system_usage_preview.hpp"
#include "system/system_usage_service.hpp"
#include "title_themes.hpp"
#include "tray_icon.hpp"
#include "tuck/edge_handle_accessible.hpp"

namespace {

// The settings pane between 網路流量 and 資料來源 (DESIGN 11); 遠端主機 follows 資料來源 (DESIGN 13).
constexpr int kApiPage = 5;
constexpr int kSourcesPage = 6;
constexpr int kAboutPage = 8;


std::vector<BoardSpec> boardSpecs(const BoardStore* store) {
    std::vector<BoardSpec> specs;
    if (!store) return specs;
    for (const auto& entry : store->boards()) {
        const auto b = entry.toMap();
        if (!b.value(QStringLiteral("visible")).toBool()) continue;
        BoardSpec spec;
        spec.id = b.value(QStringLiteral("id")).toString();
        const auto sources = b.value(QStringLiteral("sources"));
        if (sources.typeId() == QMetaType::QVariantList || sources.typeId() == QMetaType::QStringList) {
            std::vector<agentspeed::SourceKind> kinds;
            for (const auto& s : sources.toStringList())
                if (const auto kind = agentspeed::sourceFromId(s.toStdString())) kinds.push_back(*kind);
            spec.sources = kinds;
        }
        const auto hosts = b.value(QStringLiteral("hosts"));
        if (hosts.typeId() == QMetaType::QVariantList || hosts.typeId() == QMetaType::QStringList) {
            std::vector<std::string> ids;
            for (const auto& id : hosts.toStringList()) ids.push_back(id.toStdString());
            if (!ids.empty()) spec.hosts = ids;
        }
        specs.push_back(spec);
    }
    return specs;
}

const BoardStore* gBoards = nullptr;
const OrbsStore* gOrbs = nullptr;
std::shared_ptr<agentspeed::remote::Feed> gRemoteFeed;
std::shared_ptr<agentspeed::quota::CodexCollector> gCodexQuota;
std::shared_ptr<agentspeed::quota::estimate::Estimator> gEstimator;

WorkerOptions optionsFrom(const Preferences& prefs, const Catalog& catalog, const Strings& strings,
                          const std::shared_ptr<agentspeed::pricing::PriceBook>& prices) {
    WorkerOptions options;
    options.config = prefs.monitorConfig();
    options.config.prices = prices;
    options.currency = prefs.currency();
    options.rate = catalog.rateFor(options.currency);
    options.subscriptions = prefs.subscriptions();
    options.includeSubscriptions = prefs.includeSubscriptions();
    options.language = strings.language();
    options.trafficEnabled = prefs.trafficEnabled();
    options.trafficIncludeTools = prefs.trafficIncludeTools();
    options.trafficBits = prefs.trafficUnit() == QLatin1String("bits");
    options.redline = prefs.redline();
    options.totalMetric = prefs.metric() == QLatin1String("total");
    options.boards = boardSpecs(gBoards);
    if (gOrbs) options.orbs = orbSpecs(*gOrbs);
    options.remoteFeed = gRemoteFeed;
    options.codexQuota = gCodexQuota;
    options.estimator = gEstimator;
    return options;
}

}  // namespace

int main(int argc, char* argv[]) {
    // The flyout (and later the orbs) need global positions and keep-above, which Wayland does not give clients:
    // run on XWayland whenever it is there.
    if (qEnvironmentVariableIsEmpty("QT_QPA_PLATFORM") && !qEnvironmentVariableIsEmpty("DISPLAY")) {
        qputenv("QT_QPA_PLATFORM", "xcb");
    }
    QApplication app(argc, argv);
    // DESIGN 2b Accessibility: each orb window is one element with its label, hint and actions; DESIGN 7: an edge handle
    // is a button.
    QAccessible::installFactory(&orb::OrbAccessible::factory);
    QAccessible::installFactory(&tuck::HandleAccessible::factory);
    QApplication::setApplicationName(QStringLiteral("Agent Speed"));
    QApplication::setApplicationVersion(QStringLiteral(AGENTSPEED_VERSION));
    QApplication::setOrganizationName(QStringLiteral("zoefix"));
    QGuiApplication::setDesktopFileName(QStringLiteral("agent-speed"));
    QApplication::setQuitOnLastWindowClosed(false);
    QQuickStyle::setStyle(QStringLiteral("Fusion"));
    const bool softwareRendering = chooseGraphicsBackend();
    // Development aid: AGENT_SPEED_ORB_SESSION=<script.json> with --orb-session=<folder> plays the living pack at
    // AGENT_SPEED_ORB_PACK through the scripted session offscreen, saves its frames there and quits.
    for (const auto& arg : app.arguments()) {
        if (arg.startsWith(QStringLiteral("--orb-session="))) {
            return orb::runCharacterSession(qEnvironmentVariable("AGENT_SPEED_ORB_SESSION"),
                                            qEnvironmentVariable("AGENT_SPEED_ORB_PACK").toStdString(), arg.mid(14));
        }
    }

    const bool demo = app.arguments().contains(QStringLiteral("--demo"));
    const bool hidden = app.arguments().contains(QStringLiteral("--hidden"));
    // Development aid: --snapshot=<file.png> renders the dashboard (offscreen works too), saves it and quits;
    // --snapshot-dark does the same with a dark palette.
    QString snapshotPath;
    bool snapshotDark = false;
    for (const auto& arg : app.arguments()) {
        if (arg.startsWith(QStringLiteral("--snapshot="))) snapshotPath = arg.mid(11);
        if (arg.startsWith(QStringLiteral("--snapshot-dark="))) {
            snapshotPath = arg.mid(16);
            snapshotDark = true;
        }
    }
    if (app.arguments().contains(QStringLiteral("--dark"))) snapshotDark = true;
    Preferences prefs;
    Appearance::instance().apply(snapshotDark ? QStringLiteral("dark") : prefs.appearance());
    QObject::connect(&prefs, &Preferences::appearanceChanged, &app, [&] { Appearance::instance().apply(prefs.appearance()); });
    Strings strings;
    strings.setChoice(prefs.language());
    QObject::connect(&prefs, &Preferences::languageChanged, &app, [&] { strings.setChoice(prefs.language()); });
    AppState state(demo);
    BoardStore boardStore;
    gBoards = &boardStore;
    OrbsStore orbStore;
    gOrbs = &orbStore;
    auto prices = std::make_shared<agentspeed::pricing::PriceBook>();
    Catalog catalog(strings, prices);
    // REMOTE: the remote hosts over the user's ssh, their live side fed to the monitor worker.
    RemoteService remote(prefs, prices);
    remote.setSelectionStores(&orbStore, &boardStore);
    gRemoteFeed = remote.feed();
    gCodexQuota = std::make_shared<agentspeed::quota::CodexCollector>();
    // QUOTAS 10: the quota estimate, its install id and estimate.json in `<data>/quota`; hosts get the account salt
    // (REMOTE 11.1).
    gEstimator = std::make_shared<agentspeed::quota::estimate::Estimator>(
        agentspeed::quota::quotaFolderOf(agentspeed::quota::dataFolder(agentspeed::quota::processEnvironment())));
    remote.setEstimateSalt(QString::fromStdString(gEstimator->saltText()));

    QThread thread;
    thread.setObjectName(QStringLiteral("monitor"));
    auto* worker = new MonitorWorker(&strings, demo, optionsFrom(prefs, catalog, strings, prices));
    const auto pushOptions = [&](bool reconfigure) { worker->setOptions(optionsFrom(prefs, catalog, strings, prices), reconfigure); };
    // METRICS 2.1: a list that still reads the same folders keeps the running monitor.
    auto readSources = std::make_shared<agentspeed::MonitorConfig>(prefs.monitorConfig());
    QObject::connect(&prefs, &Preferences::sourcesChanged, &app, [=, &prefs] {
        auto next = prefs.monitorConfig();
        const bool reconfigure = !next.readsSame(*readSources);
        *readSources = std::move(next);
        pushOptions(reconfigure);
    });
    for (auto signal : {&Preferences::currencyChanged, &Preferences::subscriptionsChanged, &Preferences::includeSubscriptionsChanged,
                        &Preferences::trafficChanged, &Preferences::redlineChanged, &Preferences::metricChanged}) {
        QObject::connect(&prefs, signal, &app, [=] { pushOptions(false); });
    }
    QObject::connect(&strings, &Strings::changed, &app, [=] { pushOptions(false); });
    worker->moveToThread(&thread);
    QObject::connect(&thread, &QThread::started, worker, &MonitorWorker::start);
    QObject::connect(&thread, &QThread::finished, worker, &QObject::deleteLater);
    QObject::connect(worker, &MonitorWorker::snapshotReady, &state, &AppState::applySnapshot);
    QObject::connect(&state, &AppState::demoChanged, worker, &MonitorWorker::setDemo);

    // The daily history (METRICS 8) on its own thread, sharing the price book with the monitor.
    qRegisterMetaType<PerfRecords>();
    qRegisterMetaType<PerfBaselines>();
    qRegisterMetaType<HistoryDetails>();
    HistoryModel historyModel(&strings);
    historyModel.setPrices(prices);
    historyModel.setDisabledSources(prefs.disabledSources());
    QObject::connect(&prefs, &Preferences::sourcesChanged, &historyModel, [&] { historyModel.setDisabledSources(prefs.disabledSources()); });
    QThread historyThread;
    historyThread.setObjectName(QStringLiteral("history"));
    auto* historyWorker = new HistoryWorker(
        prices, QStandardPaths::writableLocation(QStandardPaths::AppDataLocation) + QStringLiteral("/history.sqlite"));
    historyWorker->setEstimator(gEstimator);
    historyWorker->moveToThread(&historyThread);
    const auto pushHistoryScope = [&] {
        const auto config = prefs.monitorConfig();
        historyWorker->setScope(config.locations, config.enabled);
    };
    pushHistoryScope();
    QObject::connect(&prefs, &Preferences::sourcesChanged, &app, pushHistoryScope);
    QObject::connect(&historyThread, &QThread::started, historyWorker, &HistoryWorker::start);
    QObject::connect(&historyThread, &QThread::finished, historyWorker, &QObject::deleteLater);
    QObject::connect(historyWorker, &HistoryWorker::daysReady, &historyModel, &HistoryModel::applyRows);
    QObject::connect(historyWorker, &HistoryWorker::analyzing, &historyModel, &HistoryModel::setAnalyzing);
    QObject::connect(historyWorker, &HistoryWorker::perfReady, &historyModel, &HistoryModel::applyPerf);
    QObject::connect(historyWorker, &HistoryWorker::progress, &historyModel, &HistoryModel::applyProgress);
    QObject::connect(historyWorker, &HistoryWorker::detailsReady, &historyModel, &HistoryModel::applyDetails);
    QObject::connect(historyWorker, &HistoryWorker::hostsReady, &historyModel, &HistoryModel::applyHosts);
    QObject::connect(historyWorker, &HistoryWorker::remoteTooLarge, &historyModel, &HistoryModel::applyTooLarge);
    remote.attachHistory(historyWorker);
    qRegisterMetaType<TrafficRows>();
    QObject::connect(worker, &MonitorWorker::trafficSave, historyWorker, &HistoryWorker::saveTraffic);
    QObject::connect(
        historyWorker, &HistoryWorker::trafficRestored, historyWorker, [worker](TrafficRows rows) { worker->restoreTraffic(std::move(rows)); },
        Qt::DirectConnection);
    QObject::connect(historyWorker, &HistoryWorker::trafficReady, &historyModel, &HistoryModel::applyTraffic);
    QObject::connect(
        historyWorker, &HistoryWorker::perfReady, historyWorker,
        [worker](PerfRecords, PerfBaselines baselines) { worker->setPerfBaselines(std::move(baselines)); }, Qt::DirectConnection);
    QObject::connect(&historyModel, &HistoryModel::refreshRequested, historyWorker, &HistoryWorker::analyze);
    QObject::connect(&historyModel, &HistoryModel::clearRequested, historyWorker, &HistoryWorker::clear);
    // Peaks are stored only for days observed live (METRICS 8).
    double recordedPeak = 0;
    QString recordedDay;
    QObject::connect(&state, &AppState::snapshotChanged, &app, [&] {
        const auto snap = state.snapshot();
        if (snap.value(QStringLiteral("demo")).toBool()) return;
        const auto day = QDate::currentDate().toString(Qt::ISODate);
        const double peak = snap.value(QStringLiteral("peak")).toDouble();
        if (day != recordedDay) {
            recordedDay = day;
            recordedPeak = 0;
        }
        if (peak > recordedPeak + 0.5) {
            recordedPeak = peak;
            QMetaObject::invokeMethod(historyWorker, "recordPeak", Qt::QueuedConnection, Q_ARG(QString, day), Q_ARG(double, peak));
        }
    });

    TitleThemes themes(strings, prefs);
    TrayIcon tray(strings, demo);
    QObject::connect(&strings, &Strings::changed, &tray, &TrayIcon::retranslate);
    OrbManager orbs(strings, prefs, orbStore);
    // CHARACTERS 2: the installed character packs, the catalog and the downloads, under the master switch.
    CharacterLibrary characters(CharacterLibrary::standardStore(QStringLiteral(AGENTSPEED_VERSION)),
                                std::make_unique<NetworkCharacterTransport>(QByteArrayLiteral("AgentSpeed/" AGENTSPEED_VERSION " (Linux)")),
                                &strings);
    characters.networkEnabled = [&prefs] { return prefs.networkEnabled(); };
    orbs.setCharacters(&characters);
    QObject::connect(&prefs, &Preferences::networkEnabledChanged, &characters, [&] {
        characters.networkChanged();
        if (prefs.networkEnabled()) orbs.resumeCharacterDownloads();
    });
    orb::PreviewItem::setUnit(strings.t(QStringLiteral("unit.tokS")));
    qmlRegisterType<orb::PreviewItem>("AgentSpeed.Orb", 1, 0, "OrbPreview");
    HeroItem::setContext(&themes, &strings);
    qmlRegisterType<HeroItem>("AgentSpeed.Orb", 1, 0, "HeroOrb");

    // QUOTAS: the quotas as the dashboard, Settings and the orbs show them (outlives the engine). AGENT_SPEED_QUOTA_DEMO
    // shows fixed quotas of every route in demo mode (screenshots).
    QuotaView quotas(strings);
    if (demo && qEnvironmentVariableIsSet("AGENT_SPEED_QUOTA_DEMO")) quotas.loadDemo(QDateTime::currentMSecsSinceEpoch());
    // QUOTAS 10.8: the estimate's amounts in the display currency.
    const auto pushQuotaMoney = [&] { quotas.setMoney({prefs.currency(), catalog.rateFor(prefs.currency())}); };
    pushQuotaMoney();
    QObject::connect(&prefs, &Preferences::currencyChanged, &app, pushQuotaMoney);
    QObject::connect(&catalog, &Catalog::changed, &app, pushQuotaMoney);
    orbs.setQuotas(&quotas);
    QuotaService quotaService(prefs, quotas, remote, gCodexQuota, gEstimator);
    // DESIGN 13: the hosts as the settings, pickers, dashboard and history show them (outlives the engine).
    RemoteHostsView hostsView(remote, prefs, state, historyModel, strings);
    // DESIGN 5 資料來源: every source's location list.
    SourceLocationsView locations(prefs);
    // DESIGN 14: the local network feed, fed by every engine tick (demo mode included), under the master switch; it
    // outlives the QML engine that reads it.
    LanController lan(prefs, strings);
    // METRICS 12, DESIGN 15: this computer's CPU and memory, read only while the dashboard is open.
    SystemUsageService systemUsage(strings);
    system_usage_preview::applyFromEnvironment(systemUsage);
    // SHARE: the share window's state and its card preview (outlives the engine).
    ShareController share(strings, prefs, catalog, prices, historyModel, &characters);
    qmlRegisterType<ShareCardItem>("AgentSpeed.Share", 1, 0, "ShareCard");
    QQmlApplicationEngine engine;
    const bool popup = tray.available() || !snapshotPath.isEmpty();
    engine.setInitialProperties({{QStringLiteral("flyout"), popup}});
    engine.rootContext()->setContextProperty(QStringLiteral("S"), &strings);
    engine.rootContext()->setContextProperty(QStringLiteral("appState"), &state);
    engine.rootContext()->setContextProperty(QStringLiteral("softwareRendering"), softwareRendering);
    engine.rootContext()->setContextProperty(QStringLiteral("prefs"), &prefs);
    engine.rootContext()->setContextProperty(QStringLiteral("catalog"), &catalog);
    engine.rootContext()->setContextProperty(QStringLiteral("orbs"), &orbs);
    engine.rootContext()->setContextProperty(QStringLiteral("characters"), &characters);
    engine.rootContext()->setContextProperty(QStringLiteral("themes"), &themes);
    engine.rootContext()->setContextProperty(QStringLiteral("boardStore"), &boardStore);
    orbs.setTitles(&themes);
    engine.rootContext()->setContextProperty(QStringLiteral("history"), &historyModel);
    engine.rootContext()->setContextProperty(QStringLiteral("remote"), &remote);
    engine.rootContext()->setContextProperty(QStringLiteral("hostsView"), &hostsView);
    engine.rootContext()->setContextProperty(QStringLiteral("locations"), &locations);
    engine.rootContext()->setContextProperty(QStringLiteral("quotas"), &quotas);
    engine.rootContext()->setContextProperty(QStringLiteral("systemUsage"), &systemUsage);
    engine.rootContext()->setContextProperty(QStringLiteral("share"), &share);
    orbs.setHostsView(&hostsView);
    installRemoteTrace(state, historyModel);
    // NETWORK 1–4 and UPDATES: price sync, exchange rates and the update check, under the master switch.
    NetworkService network(prefs, strings, catalog, prices, QStandardPaths::writableLocation(QStandardPaths::AppDataLocation));
    engine.rootContext()->setContextProperty(QStringLiteral("network"), &network);
    QObject::connect(&network, &NetworkService::tableAdded, &app, [&] {
        worker->requestReprice();
        remote.pricesChanged();
        QMetaObject::invokeMethod(historyWorker, "analyze", Qt::QueuedConnection);
    });
    QObject::connect(&catalog, &Catalog::changed, &app, [=] { pushOptions(false); });
    // DESIGN 11: live reporting, fed by every live engine tick.
    qRegisterMetaType<ReportTick>();
    ReportController report(prefs, strings, prices, QStandardPaths::writableLocation(QStandardPaths::AppDataLocation));
    report.setEstimator(gEstimator);
    engine.rootContext()->setContextProperty(QStringLiteral("report"), &report);
    QObject::connect(worker, &MonitorWorker::reportTick, &report, &ReportController::onTick);
    engine.rootContext()->setContextProperty(QStringLiteral("lan"), &lan);
    QObject::connect(worker, &MonitorWorker::lanTick, &lan, &LanController::onTick);
    QObject::connect(&app, &QCoreApplication::aboutToQuit, &lan, &LanController::shutdown);
    report.setWatchSink([worker, &remote](bool on, qint64 responses, qint64 calls) {
        worker->setReportWatch(on, responses, calls);
        remote.setWatch(on);
    });
    // DESIGN 2c: the boards, their windows fed by every snapshot.
    BoardWindows boardWindows(boardStore, engine, strings);
    engine.rootContext()->setContextProperty(QStringLiteral("boardWindows"), &boardWindows);
    QObject::connect(&boardStore, &BoardStore::changed, &app, [=] { pushOptions(false); });
    QObject::connect(&state, &AppState::snapshotChanged, &boardWindows, [&] { boardWindows.apply(state.snapshot().value(QStringLiteral("boards")).toMap()); });
    engine.loadFromModule(QStringLiteral("AgentSpeed"), QStringLiteral("Dashboard"));
    if (engine.rootObjects().isEmpty()) return 1;
    auto* window = qobject_cast<QQuickWindow*>(engine.rootObjects().constFirst());
    QQmlComponent settingsComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("SettingsWindow"));
    QObject* settingsWindow = nullptr;
    const auto openSettings = [&](int page) {
        if (!settingsWindow) {
            settingsWindow = settingsComponent.create(engine.rootContext());
            if (!settingsWindow) {
                qWarning() << settingsComponent.errorString();
                return;
            }
        }
        QMetaObject::invokeMethod(settingsWindow, "present", Q_ARG(QVariant, page));
    };
    QObject::connect(window, SIGNAL(settingsRequested()), &tray, SIGNAL(settingsRequested()));
    QObject::connect(window, SIGNAL(sourcesRequested()), &tray, SIGNAL(sourcesRequested()));
    QQmlComponent historyComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("HistoryWindow"));
    QObject* historyWindow = nullptr;
    // `host` (DESIGN 13): a dashboard host row opens the window on that host, all sources.
    const auto openHistory = [&](const QString& source, const QString& host = QString()) {
        if (!historyWindow) {
            historyWindow = historyComponent.create(engine.rootContext());
            if (!historyWindow) {
                qWarning() << historyComponent.errorString();
                return;
            }
        }
        QMetaObject::invokeMethod(historyWindow, "present", Q_ARG(QVariant, source), Q_ARG(QVariant, host));
    };
    QObject::connect(window, SIGNAL(historyRequested()), &tray, SIGNAL(historyRequested()));
    QObject::connect(&tray, &TrayIcon::historyRequested, &app, [&] { openHistory(QString()); });
    QObject::connect(&state, &AppState::historyRequested, &app, [&](const QString& source) { openHistory(source); });
    QObject::connect(&state, &AppState::hostHistoryRequested, &app, [&](const QString& host) { openHistory(QStringLiteral("all"), host); });
    // SHARE 7: one share window, opened on a card kind from every entry (empty: the card it showed last).
    QQmlComponent shareComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("ShareWindow"));
    QObject* shareWindow = nullptr;
    const auto openShare = [&](const QString& kind) {
        if (!shareWindow) {
            shareWindow = shareComponent.create(engine.rootContext());
            if (!shareWindow) {
                qWarning() << shareComponent.errorString();
                return;
            }
        }
        QMetaObject::invokeMethod(shareWindow, "present", Q_ARG(QVariant, kind));
    };
    QObject::connect(&share, &ShareController::windowRequested, &app, openShare);
    QObject::connect(&tray, &TrayIcon::shareRequested, &app, openShare);
    QObject::connect(&tray, &TrayIcon::settingsRequested, &app, [&] { openSettings(-1); });
    QObject::connect(&tray, &TrayIcon::sourcesRequested, &app, [&] { openSettings(kSourcesPage); });
    QObject::connect(&tray, &TrayIcon::aboutRequested, &app, [&] { openSettings(kAboutPage); });
    QObject::connect(&report, &ReportController::settingsRequested, &app, [&] { openSettings(kApiPage); });
    QObject::connect(&tray, &TrayIcon::reportSettings, &app, [&] { openSettings(kApiPage); });
    QObject::connect(&tray, &TrayIcon::reportPause, &report, &ReportController::pause);
    QObject::connect(&tray, &TrayIcon::reportResume, &report, &ReportController::resume);
    QObject::connect(&tray, &TrayIcon::reportLeaderboard, &report, [&] { report.openLink(report.leaderboardUrl()); });
    QObject::connect(&report, &ReportController::changed, &tray, [&] {
        tray.setReport(report.menuVisible(), report.menuText(), report.paused(), !report.leaderboardUrl().isEmpty());
    });
    // The preview and the consent sheet are windows of their own (DESIGN 11).
    QQmlComponent previewComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("ReportPreviewWindow"));
    QQmlComponent consentComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("ReportConsentWindow"));
    QQmlComponent devicesComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("ReportDevicesWindow"));
    QQuickWindow* previewWindow = nullptr;
    QQuickWindow* consentWindow = nullptr;
    QQuickWindow* devicesWindow = nullptr;
    const auto present = [&](QQmlComponent& component, QQuickWindow*& slot) {
        if (!slot) {
            slot = qobject_cast<QQuickWindow*>(component.create(engine.rootContext()));
            if (!slot) {
                qWarning() << component.errorString();
                return;
            }
        }
        slot->show();
        slot->raise();
        slot->requestActivate();
    };
    QObject::connect(&report, &ReportController::previewRequested, &app, [&] { present(previewComponent, previewWindow); });
    QObject::connect(&report, &ReportController::consentRequested, &app, [&] { present(consentComponent, consentWindow); });
    QObject::connect(&report, &ReportController::devicesRequested, &app, [&] { present(devicesComponent, devicesWindow); });
    // The update window (UPDATES 4), from the tray item, the notification, the dashboard pill or Settings.
    QQmlComponent updateComponent(&engine, QStringLiteral("AgentSpeed"), QStringLiteral("UpdateWindow"));
    QQuickWindow* updateWindow = nullptr;
    const auto openUpdate = [&] {
        if (!updateWindow) {
            updateWindow = qobject_cast<QQuickWindow*>(updateComponent.create(engine.rootContext()));
            if (!updateWindow) {
                qWarning() << updateComponent.errorString();
                return;
            }
        }
        updateWindow->show();
        updateWindow->raise();
        updateWindow->requestActivate();
    };
    QObject::connect(&network, &NetworkService::updateWindowRequested, &app, openUpdate);
    QObject::connect(&tray, &TrayIcon::updateRequested, &app, openUpdate);
    QObject::connect(&network, &NetworkService::updateChanged, &tray, [&] {
        tray.setUpdate(network.updateState() == QLatin1String("available") ? network.availableVersion() : QString());
    });
    QObject::connect(&network, &NetworkService::updateFound, &tray, [&](const QString& version) {
        tray.notify(strings.fmt(QStringLiteral("update.available.title"), {version}), strings.t(QStringLiteral("update.notification.body")));
    });
    Flyout flyout(window, popup);
    // QUOTAS 9.1: while the dashboard is open, the vendors may be asked for agents that are not running.
    QObject::connect(window, &QWindow::visibleChanged, &quotaService, [&](bool visible) { quotaService.setDashboardOpen(visible); });
    QObject::connect(window, &QWindow::visibleChanged, &systemUsage, &SystemUsageService::setActive);
    // DESIGN 4: the invitation's link opens 資料來源, where the confirmation asks.
    QObject::connect(&quotas, &QuotaView::cliSettingsRequested, &app, [&] { openSettings(kSourcesPage); });
    QObject::connect(&state, &AppState::snapshotChanged, &tray, [&] {
        const auto snap = state.snapshot();
        const auto live = snap.value(QStringLiteral("liveText")).toString();
        QString tip = strings.t(QStringLiteral("app.name")) + QStringLiteral(" — ") + live + QLatin1Char(' ') +
                      strings.t(QStringLiteral("unit.tokS"));
        // DESIGN 10: the taskbar tooltip adds the highest 性能 and the project that supplies it, then the note.
        const auto sets = snap.value(QStringLiteral("scoreSets")).toList();
        if (!sets.isEmpty()) {
            const auto top = sets.front().toMap();
            if (top.value(QStringLiteral("shown"), -1).toLongLong() >= 0) {
                tip += QLatin1Char('\n') + strings.fmt(QStringLiteral("perf.tooltip.top"),
                                                       {top.value(QStringLiteral("fullText")).toString(), top.value(QStringLiteral("project")).toString()});
                tip += QLatin1Char('\n') + strings.t(QStringLiteral("perf.tooltip.note"));
            }
        }
        tray.update(snap.value(QStringLiteral("liveOutput")).toDouble(), snap.value(QStringLiteral("compactText")).toString(),
                    tip);
    });
    QObject::connect(&tray, &TrayIcon::demoToggled, &state, &AppState::setDemo);
    QObject::connect(&state, &AppState::demoChanged, &tray, &TrayIcon::setDemo);
    // Quitting sends a leaving report when it can go out within 1 s (METRICS 11.5).
    const auto quitApp = [&] { report.quitApp(); };
    QObject::connect(&tray, &TrayIcon::quitRequested, &app, quitApp);
    QObject::connect(&tray, &TrayIcon::toggleDashboard, &flyout, &Flyout::toggle);
    QObject::connect(&boardWindows, &BoardWindows::dashboardRequested, &flyout, &Flyout::toggle);
    QObject::connect(&boardWindows, &BoardWindows::settingsRequested, &app, [&] { openSettings(1); });
    QObject::connect(&tray, &TrayIcon::boardsToggled, &boardStore, [&] { boardStore.setAllVisible(!boardStore.anyVisible()); });
    QObject::connect(&tray, &TrayIcon::boardAdd, &boardStore, [&] { boardStore.add(); });
    const auto syncBoardMenu = [&] { tray.setBoards(!boardStore.boards().isEmpty(), boardStore.anyVisible(), boardStore.canAdd()); };
    QObject::connect(&boardStore, &BoardStore::changed, &tray, syncBoardMenu);
    syncBoardMenu();

    // DESIGN 2b: the orbs, each fed its own values of every snapshot.
    QObject::connect(&state, &AppState::snapshotChanged, &orbs, [&] { orbs.applySnapshot(state.snapshot()); });
    QObject::connect(&orbs, &OrbManager::specsChanged, &app, [=] { pushOptions(false); });
    QObject::connect(&orbs, &OrbManager::dashboardRequested, &flyout, &Flyout::toggle);
    QObject::connect(&orbs, &OrbManager::shareRequested, &app, openShare);
    QObject::connect(&orbs, &OrbManager::quitRequested, &app, quitApp);
    QObject::connect(&orbs, &OrbManager::settingsRequested, &app, [&] { openSettings(1); });
    tray.orbExtras = [&orbs](QMenu* menu, const QString& id, const QVariantMap& orb) {
        if (orb.value(QStringLiteral("style")).toString() != QLatin1String("character")) return;
        orbs.addCharacterMenu(menu, id);
        orbs.addReadoutsMenu(menu, id);
    };
    const auto syncOrbMenu = [&] { tray.setOrbs(orbs.shown(), orbs.list()); };
    QObject::connect(&orbs, &OrbManager::listChanged, &tray, syncOrbMenu);
    QObject::connect(&orbs, &OrbManager::shownChanged, &tray, syncOrbMenu);
    QObject::connect(&tray, &TrayIcon::orbToggled, &orbs, &OrbManager::setShown);
    QObject::connect(&tray, &TrayIcon::orbEdit, &orbs, &OrbManager::set);
    QObject::connect(&tray, &TrayIcon::orbSettings, &app, [&](const QString& id) {
        orbs.select(id);
        openSettings(1);
    });
    syncOrbMenu();
    const auto arguments = app.arguments();
    network.start();
    if (orbs.anyCharacterOrb()) {
        characters.refreshInBackground();
        orbs.resumeCharacterDownloads();
    }
    report.start();
    lan.start();
    // Development aid: --report-selftest=<http://127.0.0.1:port> reports to a local reference server.
    for (const auto& arg : arguments) {
        if (arg.startsWith(QStringLiteral("--report-selftest=")) && !report.startSelfTest(arg.mid(18))) qWarning("report selftest: loopback http only");
    }
    // After a one-click update the new instance says so once (UPDATES 4).
    if (const auto at = arguments.indexOf(QStringLiteral("--after-update")); at >= 0) {
        QTimer::singleShot(1500, &tray, [&] {
            tray.notify(strings.t(QStringLiteral("app.name")),
                        strings.fmt(QStringLiteral("update.done"), {QCoreApplication::applicationVersion()}));
        });
    }
    const bool offscreenShot = !snapshotPath.isEmpty() ||
                               std::any_of(arguments.begin(), arguments.end(),
                                           [](const QString& a) {
                                               return a.startsWith(QStringLiteral("--settings-snapshot=")) ||
                                                      a.startsWith(QStringLiteral("--history-snapshot=")) ||
                                                      a.startsWith(QStringLiteral("--card-snapshot=")) ||
                                                      a.startsWith(QStringLiteral("--share-snapshots="));
                                           });
    if (!offscreenShot) orbs.start();
    // Development aid: --orb-traffic=<mode> sets the first orb's readout (sources, machine, intelligence, off);
    // --orb-style=<key> its instrument (led, needle, liquid, reactor, minimal); --orb-size=<pt> its diameter.
    for (const auto& arg : arguments) {
        if (arg.startsWith(QStringLiteral("--orb-traffic="))) orbs.set(orbStore.orbs().front().id, QStringLiteral("traffic"), arg.mid(14));
        // AGENT_SPEED_ORB_CHARACTER locks the first orb to a character (as the macOS frame harness).
        if (arg.startsWith(QStringLiteral("--orb-style=")) && qEnvironmentVariableIsSet("AGENT_SPEED_ORB_CHARACTER")) {
            orbs.setCharacter(orbStore.orbs().front().id, qEnvironmentVariable("AGENT_SPEED_ORB_CHARACTER"));
        }
        // AGENT_SPEED_ORB_READOUTS: demo readings for character orbs, and the cards it switches on the first orb.
        if (arg.startsWith(QStringLiteral("--orb-style=")) && character_demo::enabled()) {
            const auto switches = character_demo::switches();
            for (auto it = switches.begin(); it != switches.end(); ++it) {
                orbs.setCharacterReadout(orbStore.orbs().front().id, it.key(), it.value().toBool());
            }
        }
        // AGENT_SPEED_ORB_STYLE_DELAY (ms) switches the style later, once the orb shows live agents.
        if (arg.startsWith(QStringLiteral("--orb-style="))) {
            const QString key = arg.mid(12);
            const int delay = qEnvironmentVariableIntValue("AGENT_SPEED_ORB_STYLE_DELAY");
            QTimer::singleShot(std::max(0, delay), &orbs, [&orbs, &orbStore, key] { orbs.set(orbStore.orbs().front().id, QStringLiteral("style"), key); });
        }
        if (arg.startsWith(QStringLiteral("--orb-size="))) orbs.set(orbStore.orbs().front().id, QStringLiteral("size"), arg.mid(11).toInt());
        // --orb-hosts=<all|id[,id…]> sets the first orb's hosts (DESIGN 13).
        if (arg.startsWith(QStringLiteral("--orb-hosts="))) {
            const auto value = arg.mid(12);
            orbs.setHosts(orbStore.orbs().front().id, value == QLatin1String("all") ? QVariant(value) : QVariant(value.split(QLatin1Char(','))));
        }
        // --orb-sources=<key[,key…]> sets the first orb's sources (METRICS 1 keys).
        if (arg.startsWith(QStringLiteral("--orb-sources="))) {
            for (const auto& key : arg.mid(14).split(QLatin1Char(','), Qt::SkipEmptyParts)) orbs.setSource(orbStore.orbs().front().id, key, true);
        }
        // --orb-do=<add|duplicate|split|merge|undo> runs that action on the first orb after 3 s.
        if (arg.startsWith(QStringLiteral("--orb-do="))) {
            const QString action = arg.mid(9);
            QTimer::singleShot(3000, &orbs, [&orbs, &orbStore, action] {
                const QString id = orbStore.orbs().front().id;
                if (action == QLatin1String("add")) orbs.add(id);
                else if (action == QLatin1String("duplicate")) orbs.duplicate(id);
                else if (action == QLatin1String("split")) orbs.split(id);
                else if (action == QLatin1String("merge")) orbs.merge(id);
                else if (action == QLatin1String("undo")) orbs.undo();
            });
        }
    }
    // Development aid: --orb-snapshots=<prefix> saves the orb every 4 s, 16 times, then quits;
    // AGENT_SPEED_ORB_SHOT_MS and AGENT_SPEED_ORB_SHOTS change the interval and the count (a frame sequence).
    QString orbShots;
    for (const auto& arg : app.arguments()) {
        if (arg.startsWith(QStringLiteral("--orb-snapshots="))) orbShots = arg.mid(16);
    }
    int orbShot = 0;
    QTimer orbShotTimer;
    if (!orbShots.isEmpty()) {
        orbs.forceDark(app.arguments().contains(QStringLiteral("--orb-dark")));
        QObject::connect(&orbShotTimer, &QTimer::timeout, &app, [&] {
            if (auto* first = orbs.first()) first->snapshot().save(orbShots + QStringLiteral("-%1.png").arg(orbShot, 2, 10, QLatin1Char('0')));
            const int count = qEnvironmentVariableIntValue("AGENT_SPEED_ORB_SHOTS");
            if (++orbShot >= (count > 0 ? count : 16)) QApplication::quit();
        });
        const int interval = qEnvironmentVariableIntValue("AGENT_SPEED_ORB_SHOT_MS");
        orbShotTimer.start(interval > 0 ? interval : 4000);
    }
    // Development aid: --plate-snapshots=<prefix> widens the first orb's plate to its chip after 3 s and saves the plate
    // every 50 ms for 0.8 s, then quits.
    QString plateShots;
    for (const auto& arg : app.arguments()) {
        if (arg.startsWith(QStringLiteral("--plate-snapshots="))) plateShots = arg.mid(18);
    }
    int plateShot = 0;
    QTimer plateShotTimer;
    if (!plateShots.isEmpty()) {
        QTimer::singleShot(3000, &app, [&] {
            orbs.showChip(orbs.firstId(), 2);
            plateShotTimer.start(50);
        });
        QObject::connect(&plateShotTimer, &QTimer::timeout, &app, [&] {
            orbs.platePicture(orbs.firstId()).save(plateShots + QStringLiteral("-%1.png").arg(plateShot, 2, 10, QLatin1Char('0')));
            if (++plateShot >= 16) QApplication::quit();
        });
    }
    // Without a tray (GNOME without the AppIndicator extension) the dashboard is the only way in.
    if (!hidden || !tray.available()) flyout.present();
    // Development aid: --settings[=page] opens the settings window; --settings-snapshot=<file.png> saves it and quits;
    // --history[=source] opens the history window, --history-snapshot=<file.png> saves it after the first analysis.
    QString settingsShot, historyShot;
    for (const auto& arg : app.arguments()) {
        if (arg.startsWith(QStringLiteral("--history-snapshot="))) {
            historyShot = arg.mid(19);
        } else if (arg.startsWith(QStringLiteral("--history-"))) {
            // The window's own aids (--history-range=, --history-host=, …) open it on every source.
            openHistory(QString());
        } else if (arg.startsWith(QStringLiteral("--history"))) {
            openHistory(arg.contains(QLatin1Char('=')) ? arg.section(QLatin1Char('='), 1) : QString());
        } else if (arg.startsWith(QStringLiteral("--settings-snapshot="))) {
            settingsShot = arg.mid(20);
        } else if (arg.startsWith(QStringLiteral("--settings"))) {
            openSettings(arg.contains(QLatin1Char('=')) ? arg.section(QLatin1Char('='), 1).toInt() : 0);
        } else if (arg.startsWith(QStringLiteral("--sources-pick="))) {
            // --sources-pick=<list>:<path> adds a location as a folder pick would; a refusal shows its dialog.
            const auto value = arg.mid(15);
            const auto colon = value.indexOf(QLatin1Char(':'));
            if (colon > 0) {
                QTimer::singleShot(1500, &app, [&locations, list = value.left(colon), path = value.mid(colon + 1)] { locations.add(list, path); });
            }
        }
    }
    // AGENT_SPEED_SHOT_DELAY (ms) waits longer before a snapshot (a connection to settle); AGENT_SPEED_SHOT_WIDTH renders
    // the settings or history window at that width.
    const int shotDelay = qEnvironmentVariableIntValue("AGENT_SPEED_SHOT_DELAY");
    const int shotWidth = qEnvironmentVariableIntValue("AGENT_SPEED_SHOT_WIDTH");
    if (!historyShot.isEmpty()) {
        if (!historyWindow) openHistory(QString());
        if (auto* quick = qobject_cast<QQuickWindow*>(historyWindow); quick && shotWidth > 0) quick->resize(shotWidth, quick->height());
        QTimer::singleShot(shotDelay > 0 ? shotDelay : 12000, &app, [&] {
            if (auto* quick = qobject_cast<QQuickWindow*>(historyWindow)) {
                // AGENT_SPEED_SHOT_HEIGHT renders a taller window, so the sections below the fold are in the image.
                if (const int tall = qEnvironmentVariableIntValue("AGENT_SPEED_SHOT_HEIGHT"); tall > 0) {
                    quick->resize(quick->width(), tall);
                    QCoreApplication::processEvents();
                }
                quick->grabWindow().save(historyShot);
            }
            QApplication::quit();
        });
    }
    if (!settingsShot.isEmpty()) {
        if (!settingsWindow) openSettings(0);
        if (const int tall = qEnvironmentVariableIntValue("AGENT_SPEED_SHOT_HEIGHT"); tall > 0) {
            if (auto* quick = qobject_cast<QQuickWindow*>(settingsWindow)) quick->resize(quick->width(), tall);
        }
        if (auto* quick = qobject_cast<QQuickWindow*>(settingsWindow); quick && shotWidth > 0) quick->resize(shotWidth, quick->height());
        // AGENT_SPEED_SHOT_SCROLL scrolls the visible page down this many points first.
        if (const int scroll = qEnvironmentVariableIntValue("AGENT_SPEED_SHOT_SCROLL"); scroll > 0) {
            QTimer::singleShot(1500, &app, [&, scroll] {
                if (auto* quick = qobject_cast<QQuickWindow*>(settingsWindow)) {
                    const auto items = quick->findChildren<QQuickItem*>();
                    for (auto* item : items) {
                        if (!item->isVisible() || !item->inherits("QQuickFlickable")) continue;
                        const double room = item->property("contentHeight").toDouble() - item->height();
                        if (room > 0) item->setProperty("contentY", std::min<double>(scroll, room));
                    }
                }
            });
        }
        QTimer::singleShot(shotDelay > 0 ? shotDelay : 3500, &app, [&] {
            if (auto* quick = qobject_cast<QQuickWindow*>(settingsWindow)) quick->grabWindow().save(settingsShot);
            QApplication::quit();
        });
    }
    if (!snapshotPath.isEmpty()) {
        QTimer::singleShot(shotDelay > 0 ? shotDelay : 3000, &app, [&] {
            // AGENT_SPEED_SHOT_SCROLL scrolls the panel down this many points first.
            if (const int scroll = qEnvironmentVariableIntValue("AGENT_SPEED_SHOT_SCROLL"); scroll > 0) {
                for (auto* item : window->findChildren<QQuickItem*>()) {
                    if (!item->isVisible() || !item->inherits("QQuickFlickable")) continue;
                    const double room = item->property("contentHeight").toDouble() - item->height();
                    if (room > 0) item->setProperty("contentY", std::min<double>(scroll, room));
                }
                QCoreApplication::processEvents();
            }
            window->grabWindow().save(snapshotPath);
            QApplication::quit();
        });
    }
    // Development aid: --card-snapshot=<file.png>[:row] opens the score card of a dashboard row, saves it and quits.
    for (const auto& arg : arguments) {
        if (!arg.startsWith(QStringLiteral("--card-snapshot="))) continue;
        auto spec = arg.mid(16);
        int row = 0;
        if (const auto colon = spec.lastIndexOf(QLatin1Char(':')); colon > 0) {
            row = spec.mid(colon + 1).toInt();
            spec = spec.left(colon);
        }
        QTimer::singleShot(shotDelay > 0 ? std::max(500, shotDelay - 1000) : 2500, &app, [&, row] {
            window->show();
            QMetaObject::invokeMethod(window, "showCardFor", Q_ARG(QVariant, row));
        });
        QTimer::singleShot(shotDelay > 0 ? shotDelay : 3500, &app, [&, spec] {
            if (auto* card = qobject_cast<QQuickWindow*>(window->property("card").value<QObject*>())) card->grabWindow().save(spec);
            QApplication::quit();
        });
    }

    // Development aid: --orb-menu-snapshot=<prefix> saves the first orb's context menu and its Hosts, Size, Style and
    // character submenus (<prefix>-menu.png, -hosts.png, -size.png, -style.png, …), then quits.
    for (const auto& arg : arguments) {
        if (!arg.startsWith(QStringLiteral("--orb-menu-snapshot="))) continue;
        QTimer::singleShot(2500, &app, [&, prefix = arg.mid(20)] {
            for (const auto& [name, picture] : orbs.menuPictures(orbs.firstId())) picture.save(prefix + QLatin1Char('-') + name + QStringLiteral(".png"));
            QApplication::quit();
        });
    }
    // Development aid: --share[=kind] opens the share window; --share-snapshots=<folder> saves every share card and the
    // window from sample history, then quits (ShareHarness).
    std::unique_ptr<ShareHarness> shareHarness;
    for (const auto& arg : arguments) {
        if (arg.startsWith(QStringLiteral("--share-snapshots="))) {
            shareHarness = std::make_unique<ShareHarness>(
                share, strings,
                [&] {
                    if (!shareWindow) openShare(QString());
                    return qobject_cast<QQuickWindow*>(shareWindow);
                },
                arg.mid(18));
            shareHarness->start();
        } else if (arg == QLatin1String("--share") || arg.startsWith(QStringLiteral("--share="))) {
            QTimer::singleShot(500, &app, [&, kind = arg.section(QLatin1Char('='), 1)] { openShare(kind); });
        }
    }
    // Development aid: --board-add adds a board when there is none (the editor and its Hosts rows show).
    if (arguments.contains(QStringLiteral("--board-add")) && boardStore.boards().isEmpty()) boardStore.add();
    // Development aid: --board-snapshot=<file.png>[:style[:size]] adds a board, saves its window and quits.
    for (const auto& arg : arguments) {
        if (!arg.startsWith(QStringLiteral("--board-snapshot="))) continue;
        const auto parts = arg.mid(17).split(QLatin1Char(':'));
        const auto id = boardStore.add();
        if (parts.size() > 1) boardStore.set(id, QStringLiteral("style"), parts[1]);
        if (parts.size() > 2) boardStore.set(id, QStringLiteral("size"), parts[2]);
        QTimer::singleShot(5000, &app, [&, id, path = parts[0]] {
            if (auto* w = boardWindows.window(id)) w->grabWindow().save(path);
            boardStore.remove(id);
            QApplication::quit();
        });
    }

    thread.start();
    historyThread.start();
    quotaService.start();
    const int code = app.exec();
    quotaService.stop();
    // Quitting closes every relay's stdin and ends every ssh (REMOTE 4.4).
    remote.stop();
    // Today's traffic is saved at quit (METRICS 10.9), before both threads stop.
    TrafficRows lastTraffic;
    QMetaObject::invokeMethod(worker, [&] { lastTraffic = worker->trafficToday(); }, Qt::BlockingQueuedConnection);
    QMetaObject::invokeMethod(historyWorker, [&] { historyWorker->saveTraffic(lastTraffic); }, Qt::BlockingQueuedConnection);
    historyWorker->cancel();
    historyThread.quit();
    historyThread.wait();
    thread.quit();
    thread.wait();
    return code;
}
