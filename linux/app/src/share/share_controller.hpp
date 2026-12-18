#pragma once

#include <QImage>
#include <QObject>
#include <QSet>
#include <QString>
#include <QTimer>
#include <QVariantList>
#include <map>
#include <memory>
#include <optional>
#include <tuple>
#include <vector>

#include "agentspeed/history.hpp"
#include "agentspeed/share/period.hpp"
#include "agentspeed/share/report.hpp"
#include "agentspeed/share/titles.hpp"
#include "share/share_character.hpp"
#include "share/share_content.hpp"

class Catalog;
class CharacterLibrary;
class HistoryModel;
class Preferences;
class Strings;

namespace agentspeed::pricing {
class PriceBook;
}

// The share window's state (SHARE 7): which card, its title draw and character, and the export actions. Remembers the
// last kind (`shareKind`) and the cost switch (`shareShowsCost`); rebuilds only while the window is open.
class ShareController : public QObject {
    Q_OBJECT
    Q_PROPERTY(QString kind READ kind NOTIFY changed)
    Q_PROPERTY(QString periodLabel READ periodLabel NOTIFY changed)
    Q_PROPERTY(bool canGoEarlier READ canGoEarlier NOTIFY changed)
    Q_PROPERTY(bool canGoLater READ canGoLater NOTIFY changed)
    Q_PROPERTY(QString careerSource READ careerSource NOTIFY changed)
    Q_PROPERTY(QVariantList careerAgents READ careerAgents NOTIFY changed)
    Q_PROPERTY(bool showsCost READ showsCost NOTIFY changed)
    Q_PROPERTY(bool isEmpty READ isEmpty NOTIFY changed)
    Q_PROPERTY(bool canExport READ canExport NOTIFY changed)
    Q_PROPERTY(QString loadingText READ loadingText NOTIFY changed)
    Q_PROPERTY(double loadingProgress READ loadingProgress NOTIFY changed)
    Q_PROPERTY(QString notice READ notice NOTIFY noticeChanged)
    Q_PROPERTY(QString cardLabel READ cardLabel NOTIFY changed)
    Q_PROPERTY(QString spokenSummary READ spokenSummary NOTIFY changed)
    Q_PROPERTY(int cardRevision READ cardRevision NOTIFY cardChanged)

public:
    static constexpr const char* kKindKey = "shareKind";
    static constexpr const char* kShowsCostKey = "shareShowsCost";

    ShareController(const Strings& strings, const Preferences& prefs, const Catalog& catalog,
                    std::shared_ptr<agentspeed::pricing::PriceBook> prices, const HistoryModel& history, CharacterLibrary* characters,
                    QObject* parent = nullptr);

    QString kind() const { return QString::fromLatin1(agentspeed::share::kindId(kind_).data()); }
    QString periodLabel() const;
    bool canGoEarlier() const;
    bool canGoLater() const { return kind_ != agentspeed::share::Kind::Career && offset_ < 0; }
    QString careerSource() const;
    QVariantList careerAgents() const;
    bool showsCost() const { return showsCost_; }
    bool isEmpty() const { return report_.isEmpty(); }
    bool isBusy() const { return !loadingText_.isEmpty(); }
    bool canExport() const { return !report_.isEmpty() && !isBusy(); }
    QString loadingText() const { return loadingText_; }
    double loadingProgress() const { return loadingProgress_; }
    QString notice() const { return notice_; }
    QString cardLabel() const;
    QString spokenSummary() const;
    int cardRevision() const { return cardRevision_; }

    const share::CardContent& content() const { return content_; }
    const share::CharacterArt* art() const { return art_ ? &*art_ : nullptr; }
    const agentspeed::share::Report& report() const { return report_; }
    QString fileName() const;
    QImage renderImage() const;

    // Development aids: fixed usage in place of the stored history (nullopt: the history again), and the week start
    // (1 = Sunday; 0: the system locale's).
    void setUsageOverride(std::optional<std::vector<agentspeed::history::DailyUsage>> days);
    void setFirstWeekday(int weekday);

    // Every entry (SHARE 7): asks for the window on `kind` (`day` … `career`; empty: the card it showed last).
    Q_INVOKABLE void open(const QString& kind = QString()) { emit windowRequested(kind); }
    Q_INVOKABLE void setOpen(bool open);
    Q_INVOKABLE void selectKind(const QString& kind);
    Q_INVOKABLE void step(int delta);
    Q_INVOKABLE void selectCareer(const QString& source);
    Q_INVOKABLE void setShowsCost(bool shows);
    // Draws a new title for the card shown.
    Q_INVOKABLE void reroll();
    Q_INVOKABLE void copy();
    Q_INVOKABLE void save();

signals:
    void windowRequested(const QString& kind);
    void changed();
    void cardChanged();
    void noticeChanged();

private:
    using CardKey = std::tuple<int, int, int, QString>;

    void rebuild();
    void scheduleRebuild();
    CardKey cardKey() const;
    std::int64_t today() const;
    int firstWeekday() const;
    std::optional<agentspeed::SourceKind> careerKind() const { return kind_ == agentspeed::share::Kind::Career ? careerSource_ : std::nullopt; }
    const std::vector<agentspeed::history::DailyUsage>& usage() const;
    void resolveCharacter();
    void showNotice(const QString& text);

    const Strings& strings_;
    const Preferences& prefs_;
    const Catalog& catalog_;
    std::shared_ptr<agentspeed::pricing::PriceBook> prices_;
    const HistoryModel& history_;
    CharacterLibrary* characters_;
    agentspeed::share::TitleDeck deck_;

    bool open_ = false;
    agentspeed::share::Kind kind_ = agentspeed::share::Kind::Week;
    int offset_ = 0;
    std::optional<agentspeed::SourceKind> careerSource_;
    std::vector<agentspeed::SourceKind> careerAgents_;
    bool showsCost_ = true;
    agentspeed::share::Report report_;
    share::CardContent content_;
    std::optional<share::CharacterArt> art_;
    QString loadingText_;
    double loadingProgress_ = 0;
    QString notice_;
    int cardRevision_ = 0;
    std::map<CardKey, std::optional<agentspeed::share::Title>> titles_;
    QSet<QString> requestedDownloads_, failedDownloads_;
    std::optional<std::vector<agentspeed::history::DailyUsage>> override_;
    int firstWeekday_ = 0;
    QTimer rebuildTimer_;
    QTimer noticeTimer_;
};
