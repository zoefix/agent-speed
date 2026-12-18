#pragma once

#include <functional>

#include <QObject>
#include <QString>
#include <QVariantList>

class QAction;
class QMenu;
class QSystemTrayIcon;
class Strings;

// The StatusNotifierItem tray icon with the live number drawn into it (no text label on KDE).
class TrayIcon : public QObject {
    Q_OBJECT
public:
    TrayIcon(const Strings& strings, bool demo, QObject* parent = nullptr);
    ~TrayIcon() override;
    bool available() const;
    // Adds an orb's own items to its quick submenu (a `character` orb's character and readouts).
    std::function<void(QMenu*, const QString&, const QVariantMap&)> orbExtras;

public slots:
    void update(double liveOutput, const QString& compactText, const QString& tooltip);
    void setDemo(bool demo);
    // DESIGN 2b Master switch: one show / hide item; with one orb its click-through, with several a submenu per orb
    // (colour dots + name) with Show, Click-through and the orb's settings. `orbs`: the orb manager's list.
    void setOrbs(bool shown, const QVariantList& orbs);
    void retranslate();
    // UPDATES 4: a top item while an update is available (empty: none).
    void setUpdate(const QString& version);
    void notify(const QString& title, const QString& body);
    // DESIGN 11 Quick menu: while reporting is on and registered, an item with a submenu (pause, resume, leaderboard,
    // settings).
    void setReport(bool visible, const QString& text, bool paused, bool leaderboard);
    // DESIGN 2c: show / hide every board and add one.
    void setBoards(bool any, bool visible, bool canAdd);

signals:
    void toggleDashboard();
    void demoToggled(bool demo);
    void quitRequested();
    void settingsRequested();
    void aboutRequested();
    void sourcesRequested();
    void historyRequested();
    // SHARE 7: the share window on a card kind (`day` … `career`).
    void shareRequested(const QString& kind);
    void orbToggled(bool visible);
    void orbEdit(const QString& id, const QString& key, const QVariant& value);
    void orbSettings(const QString& id);
    void updateRequested();
    void reportPause(int hours);
    void reportResume();
    void reportLeaderboard();
    void reportSettings();
    void boardsToggled();
    void boardAdd();

private:
    QSystemTrayIcon* tray_;
    QMenu* menu_;
    QAction* open_;
    QAction* settings_;
    QAction* about_ = nullptr;
    QAction* history_;
    QMenu* shareMenu_ = nullptr;
    QAction* quit_;
    QAction* demo_;
    QAction* orb_;
    QAction* clickThrough_;
    QMenu* orbsMenu_ = nullptr;
    QAction* orbsItem_ = nullptr;
    QString singleOrb_;
    int orbCount_ = 1;
    QAction* update_;
    QAction* updateSeparator_;
    QMenu* reportMenu_ = nullptr;
    QAction* reportItem_ = nullptr;
    QAction* reportHour_ = nullptr;
    QAction* reportIndefinite_ = nullptr;
    QAction* reportResume_ = nullptr;
    QAction* reportLeaderboard_ = nullptr;
    QAction* reportSettings_ = nullptr;
    QAction* boardsToggle_ = nullptr;
    QAction* boardAdd_ = nullptr;
    bool boardsVisible_ = false;
    QString updateVersion_;
    const Strings& strings_;
    QString lastText_;
    int lastBand_ = -1;
    // The single orb's own items, shown in the tray menu itself (deleted on the next update).
    QMenu* singleExtras_ = nullptr;
};
