#include "share/share_controller.hpp"

#include <QDate>
#include <QFile>
#include <QLocale>
#include <QSettings>

#include "agentspeed/price_book.hpp"
#include "agentspeed/share/numbers.hpp"
#include "catalog.hpp"
#include "characters/character_library.hpp"
#include "history_service.hpp"
#include "preferences.hpp"
#include "share/share_card_painter.hpp"
#include "share/share_export.hpp"
#include "source_colors.hpp"
#include "strings.hpp"

namespace as = agentspeed::share;

namespace {

QString q(const std::string& s) { return QString::fromStdString(s); }
QString sourceKey(agentspeed::SourceKind source) { return q(std::string(agentspeed::sourceId(source))); }

as::TitlePool bundledTitles() {
    QFile file(QStringLiteral(":/assets/share-titles.json"));
    if (!file.open(QIODevice::ReadOnly)) return {};
    const QByteArray text = file.readAll();
    auto pool = as::TitlePool::decode(std::string_view(text.constData(), static_cast<std::size_t>(text.size())));
    if (!pool) qWarning("share: the bundled titles do not read");
    return pool.value_or(as::TitlePool());
}

as::TitleDeck::Storage settingsStorage() {
    return {[](const std::string& key) {
                std::vector<int> out;
                for (const auto& v : QSettings().value(q(key)).toList()) out.push_back(v.toInt());
                return out;
            },
            [](const std::string& key, const std::vector<int>& recent) {
                QVariantList list;
                for (const int i : recent) list << i;
                QSettings().setValue(q(key), list);
            }};
}

}  // namespace

ShareController::ShareController(const Strings& strings, const Preferences& prefs, const Catalog& catalog,
                                 std::shared_ptr<agentspeed::pricing::PriceBook> prices, const HistoryModel& history,
                                 CharacterLibrary* characters, QObject* parent)
    : QObject(parent), strings_(strings), prefs_(prefs), catalog_(catalog), prices_(std::move(prices)), history_(history),
      characters_(characters), deck_(bundledTitles(), settingsStorage()) {
    QSettings settings;
    kind_ = as::kindFromId(settings.value(QLatin1String(kKindKey)).toString().toStdString()).value_or(as::Kind::Week);
    showsCost_ = settings.value(QLatin1String(kShowsCostKey), true).toBool();
    rebuildTimer_.setSingleShot(true);
    rebuildTimer_.setInterval(0);
    connect(&rebuildTimer_, &QTimer::timeout, this, &ShareController::rebuild);
    noticeTimer_.setSingleShot(true);
    noticeTimer_.setInterval(2600);
    connect(&noticeTimer_, &QTimer::timeout, this, [this] {
        notice_.clear();
        emit noticeChanged();
    });
    connect(&history_, &HistoryModel::detailsChanged, this, &ShareController::scheduleRebuild);
    connect(&strings_, &Strings::changed, this, &ShareController::scheduleRebuild);
    connect(&prefs_, &Preferences::currencyChanged, this, &ShareController::scheduleRebuild);
    connect(&catalog_, &Catalog::changed, this, &ShareController::scheduleRebuild);
    if (characters_) {
        connect(characters_, &CharacterLibrary::changed, this, &ShareController::scheduleRebuild);
        connect(characters_, &CharacterLibrary::installedChanged, this, &ShareController::scheduleRebuild);
    }
    const auto period = as::period(kind_, 0, today(), firstWeekday(), as::firstDay(usage()));
    report_.period = period;
    content_ = share::content(report_, std::nullopt, strings_, {}, showsCost_, today());
}

const std::vector<agentspeed::history::DailyUsage>& ShareController::usage() const {
    static const std::vector<agentspeed::history::DailyUsage> none;
    if (override_) return *override_;
    const auto details = history_.details();
    return details ? details->days : none;
}

std::int64_t ShareController::today() const {
    const QDate date = QDate::currentDate();
    return as::dayOf(date.year(), date.month(), date.day());
}

int ShareController::firstWeekday() const {
    if (firstWeekday_ >= 1 && firstWeekday_ <= 7) return firstWeekday_;
    // Qt numbers Monday 1 … Sunday 7; SHARE 1 numbers Sunday 1 … Saturday 7.
    const int qt = QLocale::system().firstDayOfWeek();
    return qt == Qt::Sunday ? 1 : qt + 1;
}

void ShareController::setUsageOverride(std::optional<std::vector<agentspeed::history::DailyUsage>> days) {
    override_ = std::move(days);
    rebuild();
}

void ShareController::setFirstWeekday(int weekday) {
    firstWeekday_ = weekday;
    rebuild();
}

void ShareController::setOpen(bool open) {
    if (open == open_) return;
    open_ = open;
    if (!open_) return;
    if (characters_) characters_->refreshForList();
    rebuild();
}

void ShareController::selectKind(const QString& id) {
    const auto kind = as::kindFromId(id.toStdString());
    if (!kind || *kind == kind_) return;
    kind_ = *kind;
    offset_ = 0;
    careerSource_.reset();
    QSettings().setValue(QLatin1String(kKindKey), id);
    rebuild();
}

void ShareController::step(int delta) {
    if (kind_ == as::Kind::Career) return;
    const int next = std::min(0, offset_ + delta);
    if (next == offset_ || (delta < 0 && !canGoEarlier())) return;
    offset_ = next;
    rebuild();
}

bool ShareController::canGoEarlier() const { return as::hasEarlier(report_.period, as::firstDay(usage())); }

void ShareController::selectCareer(const QString& id) {
    const auto source = id.isEmpty() ? std::nullopt : agentspeed::sourceFromId(id.toStdString());
    if (source == careerSource_) return;
    careerSource_ = source;
    rebuild();
}

QString ShareController::careerSource() const { return careerSource_ ? sourceKey(*careerSource_) : QString(); }

QVariantList ShareController::careerAgents() const {
    QVariantList out;
    for (const auto source : careerAgents_) {
        const auto key = sourceKey(source);
        out << QVariantMap{{QStringLiteral("id"), key},
                           {QStringLiteral("name"), strings_.t(QStringLiteral("source.") + key)},
                           {QStringLiteral("color"), sourceColor(key)}};
    }
    return out;
}

void ShareController::setShowsCost(bool shows) {
    if (shows == showsCost_) return;
    showsCost_ = shows;
    QSettings().setValue(QLatin1String(kShowsCostKey), shows);
    rebuild();
}

ShareController::CardKey ShareController::cardKey() const {
    const auto career = careerKind();
    return {static_cast<int>(kind_), offset_, career ? static_cast<int>(*career) : -1, strings_.language()};
}

void ShareController::reroll() {
    if (report_.isEmpty()) return;
    titles_[cardKey()] = deck_.draw(strings_.language().toStdString());
    rebuild();
}

void ShareController::scheduleRebuild() {
    if (open_ || override_) rebuildTimer_.start();
}

void ShareController::rebuild() {
    if (!open_ && !override_) return;
    rebuildTimer_.stop();
    const auto day = today();
    const auto& days = usage();
    const auto table = prices_ ? prices_->current() : nullptr;
    const auto period = as::period(kind_, offset_, day, firstWeekday(), as::firstDay(days, careerKind()));
    if (kind_ == as::Kind::Career) {
        const auto overall = as::build(days, period, std::nullopt, day, table.get());
        careerAgents_.clear();
        for (const auto& agent : overall.agents) careerAgents_.push_back(agent.source);
        if (careerSource_ && std::find(careerAgents_.begin(), careerAgents_.end(), *careerSource_) == careerAgents_.end()) {
            careerSource_.reset();
        }
    }
    report_ = as::build(days, period, careerKind(), day, table.get());
    const auto key = cardKey();
    if (!titles_.count(key) && !report_.isEmpty()) titles_[key] = deck_.draw(strings_.language().toStdString());
    const auto title = titles_.count(key) ? titles_[key] : std::nullopt;
    const share::Money money{prefs_.currency(), catalog_.rateFor(prefs_.currency())};
    auto content = share::content(report_, title, strings_, money, showsCost_, day);
    const auto previousArt = art_;
    resolveCharacter();
    if (!(content == content_) || !(art_ == previousArt)) {
        content_ = std::move(content);
        ++cardRevision_;
        emit cardChanged();
    }
    emit changed();
}

// SHARE 4: the character of the vendor that used the most: installed, else downloaded now (checked against the
// catalog's size and SHA-256 like any pack), skipping packs the user set aside.
void ShareController::resolveCharacter() {
    art_.reset();
    loadingText_.clear();
    loadingProgress_ = 0;
    if (report_.isEmpty() || !characters_) return;
    std::vector<std::string> vendors;
    for (const auto& v : report_.vendors) vendors.push_back(v.vendor);
    if (const auto champion = report_.champion()) {
        if (const auto fallback = agentspeed::character::vendors::fallback(*champion);
            fallback && std::find(vendors.begin(), vendors.end(), *fallback) == vendors.end()) {
            vendors.push_back(*fallback);
        }
    }
    const QString language = strings_.language();
    const auto standsFor = [](const std::vector<std::string>& list, const std::string& vendor) {
        return std::find(list.begin(), list.end(), vendor) != list.end();
    };
    for (const auto& vendor : vendors) {
        const auto& installed = characters_->installed();
        const auto pack = std::find_if(installed.begin(), installed.end(), [&](const auto& p) { return standsFor(p.manifest.vendors, vendor); });
        if (pack != installed.end()) {
            if ((art_ = share::artFor(*pack, strings_))) return;
            continue;
        }
        const auto& catalog = characters_->catalog();
        if (!catalog) continue;
        const auto entry = std::find_if(catalog->characters.begin(), catalog->characters.end(),
                                        [&](const auto& e) { return standsFor(e.vendors, vendor); });
        if (entry == catalog->characters.end()) continue;
        const QString id = q(entry->id);
        if (characters_->setAside().contains(id) || failedDownloads_.contains(id)) continue;
        const QString name = q(entry->name.localized(language.toStdString()));
        if (const auto it = characters_->downloads().find(id); it != characters_->downloads().end()) {
            loadingText_ = strings_.fmt(QStringLiteral("share.character.loading"), {name});
            loadingProgress_ = it->second.progress;
            return;
        }
        if (requestedDownloads_.contains(id)) {
            // Asked for once and nothing is in flight, yet it is not installed: it failed; try the next vendor.
            failedDownloads_.insert(id);
            continue;
        }
        if (!characters_->networkEnabled()) continue;
        requestedDownloads_.insert(id);
        QTimer::singleShot(0, characters_, [library = characters_, id] { library->download(id); });
        loadingText_ = strings_.fmt(QStringLiteral("share.character.loading"), {name});
        return;
    }
}

QString ShareController::periodLabel() const {
    if (kind_ == as::Kind::Career || offset_ < -1) return share::rangeText(report_, strings_, today());
    return strings_.t(QStringLiteral("share.period.%1.%2").arg(kind()).arg(-offset_));
}

QString ShareController::cardLabel() const { return strings_.fmt(QStringLiteral("share.a11y.card"), {content_.kind}); }

QString ShareController::spokenSummary() const {
    const auto& c = content_;
    QStringList parts{c.range};
    if (c.isEmpty) {
        parts << c.emptyText;
    } else {
        parts << c.heroEyebrow + QLatin1Char(' ') + c.heroNumber + c.heroUnit;
        if (!c.cost.isEmpty()) parts << c.cost;
        if (c.champion) {
            QStringList champion{c.champion->eyebrow, c.champion->name};
            if (c.champion->title) champion << q(c.champion->title->title) << q(c.champion->title->motto);
            parts << champion.join(QLatin1Char(' '));
        }
        for (const auto& row : c.rows()) parts << row.name + QLatin1Char(' ') + row.value;
        for (const auto& stat : c.stats) parts << stat.label + QLatin1Char(' ') + stat.value;
    }
    return parts.join(QStringLiteral("，"));
}

QString ShareController::fileName() const {
    const auto& range = report_.period.range;
    const QString stamp = q(as::dayText(kind_ == as::Kind::Career ? range.end : range.start));
    const QString label = kind_ == as::Kind::Career && careerSource_ ? strings_.t(QStringLiteral("source.") + sourceKey(*careerSource_))
                                                                     : share::kindText(report_, strings_);
    return share::safeFileName(strings_.fmt(QStringLiteral("share.file"), {label, stamp})) + QStringLiteral(".png");
}

QImage ShareController::renderImage() const { return share::renderCard(content_, art()); }

void ShareController::copy() {
    if (!canExport()) return;
    share::copyImage(renderImage());
    showNotice(strings_.t(QStringLiteral("share.copied")));
}

void ShareController::save() {
    if (!canExport()) return;
    if (share::saveImage(renderImage(), fileName())) showNotice(strings_.t(QStringLiteral("share.saved")));
}

void ShareController::showNotice(const QString& text) {
    notice_ = text;
    emit noticeChanged();
    noticeTimer_.start();
}
