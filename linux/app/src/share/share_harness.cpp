#include "share/share_harness.hpp"

#include <QCoreApplication>
#include <QDate>
#include <QDir>
#include <QQuickWindow>

#include "agentspeed/share/period.hpp"
#include "agentspeed/share/sample_history.hpp"
#include "appearance.hpp"
#include "share/share_controller.hpp"
#include "strings.hpp"

namespace {

namespace as = agentspeed::share;
using agentspeed::SourceKind;

// The sample Codex days under another agent and one model, so each vendor's character lights a card of its own.
std::vector<agentspeed::history::DailyUsage> relabelled(const std::vector<agentspeed::history::DailyUsage>& days, SourceKind source,
                                                        const std::string& model) {
    std::vector<agentspeed::history::DailyUsage> out;
    for (const auto& day : days) {
        if (day.key.source != SourceKind::Codex) continue;
        auto copy = day;
        copy.key.source = source;
        agentspeed::history::ModelTotals merged;
        for (const auto& [name, totals] : day.totals.models) {
            merged.requests += totals.requests;
            merged.output += totals.output;
            merged.measuredOutput += totals.measuredOutput;
            merged.measuredMs += totals.measuredMs;
            if (totals.costMicroUsd) merged.costMicroUsd = merged.costMicroUsd.value_or(0) + *totals.costMicroUsd;
        }
        copy.totals.models = {{model, merged}};
        out.push_back(std::move(copy));
    }
    return out;
}

}  // namespace

ShareHarness::ShareHarness(ShareController& controller, Strings& strings, std::function<QQuickWindow*()> openWindow, QString folder,
                           QObject* parent)
    : QObject(parent), controller_(controller), strings_(strings), openWindow_(std::move(openWindow)), folder_(std::move(folder)) {
    timer_.setSingleShot(true);
    connect(&timer_, &QTimer::timeout, this, &ShareHarness::next);
}

void ShareHarness::start() {
    QDir().mkpath(folder_);
    const QDate date = QDate::currentDate();
    const auto days = as::sampleHistory(as::dayOf(date.year(), date.month(), date.day()), 500);
    QStringList languages = qEnvironmentVariable("AGENT_SPEED_SHARE_LANGUAGES").split(QLatin1Char(','), Qt::SkipEmptyParts);
    if (languages.isEmpty()) languages = {QStringLiteral("zh-Hant"), QStringLiteral("zh-Hans"), QStringLiteral("en"), QStringLiteral("ja")};
    // A step returns how long to wait before the next one; -1 runs it again in 100 ms (a character still downloading).
    const auto settle = [this] { return controller_.isBusy() && ++waited_ < 300 ? -1 : (waited_ = 0); };
    steps_.push_back([this, days] {
        // The macOS references start weeks on Sunday.
        controller_.setFirstWeekday(qEnvironmentVariableIsSet("AGENT_SPEED_SHARE_WEEKDAY") ? qEnvironmentVariableIntValue("AGENT_SPEED_SHARE_WEEKDAY") : 1);
        controller_.setUsageOverride(days);
        return 0;
    });
    for (const auto& language : languages) {
        steps_.push_back([this, language] {
            strings_.setChoice(language);
            return 50;
        });
        for (const auto kind : as::kKinds) {
            const QString id = QString::fromLatin1(as::kindId(kind).data());
            steps_.push_back([this, id] {
                controller_.selectKind(id);
                return 50;
            });
            steps_.push_back(settle);
            steps_.push_back([this, language, id] {
                write(QStringLiteral("share-%1-%2").arg(language, id));
                return 0;
            });
        }
        steps_.push_back([this] {
            const auto agents = controller_.careerAgents();
            if (!agents.isEmpty()) controller_.selectCareer(agents.front().toMap().value(QStringLiteral("id")).toString());
            return 50;
        });
        steps_.push_back(settle);
        steps_.push_back([this, language] {
            if (!controller_.careerSource().isEmpty()) write(QStringLiteral("share-%1-career-%2").arg(language, controller_.careerSource()));
            controller_.selectCareer(QString());
            return 0;
        });
    }
    const std::vector<std::pair<SourceKind, std::string>> vendors = {
        {SourceKind::Codex, "gpt-6.1-sol"}, {SourceKind::Kimi, "kimi-k3"}, {SourceKind::Deepseek, "deepseek-v4"}, {SourceKind::Gemini, "gemini-3-pro"}};
    for (const auto& [source, model] : vendors) {
        steps_.push_back([this, days, source = source, model = model] {
            controller_.selectKind(QStringLiteral("month"));
            controller_.setUsageOverride(relabelled(days, source, model));
            return 50;
        });
        steps_.push_back(settle);
        steps_.push_back([this, source = source] {
            write(QStringLiteral("share-vendor-") + QString::fromLatin1(agentspeed::sourceId(source).data()));
            return 0;
        });
    }
    // The window, light then dark, on this week in the last language (the vendor cards' too).
    steps_.push_back([this, days, last = languages.back()] {
        strings_.setChoice(last);
        controller_.setUsageOverride(days);
        controller_.selectKind(QStringLiteral("week"));
        Appearance::instance().apply(QStringLiteral("light"));
        if (auto* window = openWindow_()) window->resize(760, 860);
        return 2500;
    });
    for (const char* mode : {"light", "dark"}) {
        const QString name = QString::fromLatin1(mode);
        if (name == QLatin1String("dark")) {
            steps_.push_back([] {
                Appearance::instance().apply(QStringLiteral("dark"));
                return 1500;
            });
        }
        steps_.push_back([this, name] {
            if (auto* window = openWindow_()) window->grabWindow().save(QDir(folder_).filePath(QStringLiteral("share-window-%1.png").arg(name)));
            return 0;
        });
    }
    steps_.push_back([] {
        QCoreApplication::quit();
        return 0;
    });
    timer_.start(500);
}

void ShareHarness::next() {
    if (steps_.empty()) return;
    const int wait = steps_.front()();
    if (wait < 0) {
        timer_.start(100);
        return;
    }
    steps_.pop_front();
    timer_.start(wait);
}

void ShareHarness::write(const QString& name) {
    const QImage image = controller_.renderImage();
    if (image.isNull() || !image.save(QDir(folder_).filePath(name + QStringLiteral(".png")))) qWarning("share %s: no image", qPrintable(name));
}
