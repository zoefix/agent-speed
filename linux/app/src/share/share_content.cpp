#include "share/share_content.hpp"

#include <algorithm>
#include <cmath>

#include "agentspeed/money.hpp"
#include "agentspeed/share/numbers.hpp"
#include "share/share_style.hpp"
#include "source_colors.hpp"
#include "strings.hpp"

namespace share {

namespace as = agentspeed::share;

namespace {

QString q(const std::string& s) { return QString::fromStdString(s); }
QString sourceKey(agentspeed::SourceKind source) { return q(std::string(agentspeed::sourceId(source))); }
QColor tintOf(agentspeed::SourceKind source) { return sourceColor(sourceKey(source)); }
QString sourceName(agentspeed::SourceKind source, const Strings& strings) {
    return strings.t(QStringLiteral("source.") + sourceKey(source));
}

QString compactText(std::int64_t value, const QString& language) {
    const auto c = as::compact(value, language.toStdString());
    return q(c.number + c.unit);
}

CardContent::Row row(const QString& name, const QColor& tint, std::int64_t tokens, std::int64_t top, std::int64_t costMicroUsd,
                     const QString& language, const Money& money) {
    CardContent::Row r;
    r.name = name;
    r.tint = tint;
    r.value = compactText(tokens, language);
    if (costMicroUsd > 0) r.detail = money.amountText(costMicroUsd, language);
    r.fraction = top > 0 ? std::min(1.0, std::max(0.015, static_cast<double>(tokens) / static_cast<double>(top))) : 0;
    return r;
}

QVector<CardContent::Row> agentRows(const as::Report& report, std::size_t limit, const Strings& strings, const Money& money, bool showsCost) {
    const QString language = strings.language();
    const auto& agents = report.agents;
    const std::size_t shown = agents.size() > limit ? limit - 1 : agents.size();
    QVector<CardContent::Row> rows;
    for (std::size_t i = 0; i < shown; ++i) {
        const auto& a = agents[i];
        rows << row(sourceName(a.source, strings), tintOf(a.source), a.tokens, report.tokens, showsCost ? a.costMicroUsd : 0, language,
                    money);
    }
    if (agents.size() > limit) {
        std::int64_t tokens = 0, spent = 0;
        for (std::size_t i = shown; i < agents.size(); ++i) {
            tokens += agents[i].tokens;
            spent += agents[i].costMicroUsd;
        }
        rows << row(strings.fmt(QStringLiteral("share.card.others"), {static_cast<qlonglong>(agents.size() - shown)}), kOthersTint, tokens,
                    report.tokens, showsCost ? spent : 0, language, money);
    }
    return rows;
}

QVector<CardContent::Row> modelRows(const as::Report& report, std::size_t limit, const Strings& strings, const Money& money, bool showsCost) {
    const QString language = strings.language();
    auto models = report.models;
    std::stable_sort(models.begin(), models.end(), [](const as::ModelUsage& a, const as::ModelUsage& b) {
        return a.output != b.output ? a.output > b.output : a.costMicroUsd > b.costMicroUsd;
    });
    std::int64_t top = 0;
    for (const auto& m : models) top += m.output;
    const QColor tint = report.source ? tintOf(*report.source) : kOthersTint;
    const std::size_t shown = models.size() > limit ? limit - 1 : models.size();
    QVector<CardContent::Row> rows;
    for (std::size_t i = 0; i < shown; ++i) {
        const auto& m = models[i];
        const QString name = m.name.empty() ? strings.t(QStringLiteral("share.card.unknownModel")) : q(m.name);
        rows << row(name, withAlpha(tint, std::clamp(1 - static_cast<double>(i) * 0.18, 0.25, 1.0)), m.output, top,
                    showsCost ? m.costMicroUsd : 0, language, money);
    }
    if (models.size() > limit) {
        std::int64_t output = 0, spent = 0;
        for (std::size_t i = shown; i < models.size(); ++i) {
            output += models[i].output;
            spent += models[i].costMicroUsd;
        }
        rows << row(strings.fmt(QStringLiteral("share.card.others"), {static_cast<qlonglong>(models.size() - shown)}), kOthersTint, output,
                    top, showsCost ? spent : 0, language, money);
    }
    return rows;
}

QVector<CardContent::Stat> stats(const as::Report& report, const Strings& strings, std::int64_t today) {
    const QString language = strings.language();
    const CardContent::Stat requests{strings.t(QStringLiteral("share.stat.requests")), q(as::grouped(report.requests))};
    QVector<CardContent::Stat> out;
    switch (report.period.kind) {
        case as::Kind::Day:
            out = {requests, {strings.t(QStringLiteral("share.stat.output")), compactText(report.output, language)}};
            break;
        case as::Kind::Week:
        case as::Kind::Month:
        case as::Kind::Year: {
            const auto counted = report.period.counted(today);
            const auto days = counted ? counted->count() : 0;
            out = {requests, {strings.t(QStringLiteral("share.stat.activeDays")), QStringLiteral("%1/%2").arg(report.activeDays).arg(days)}};
            break;
        }
        case as::Kind::Career:
            out = {{strings.t(QStringLiteral("share.stat.activeDays")), q(as::grouped(report.activeDays))}, requests};
            break;
    }
    if (const auto speed = report.averageSpeed()) {
        out << CardContent::Stat{strings.t(QStringLiteral("share.stat.speed")),
                                 QString::number(static_cast<qlonglong>(std::round(*speed))) + QLatin1Char(' ') + strings.t(QStringLiteral("unit.tokS"))};
    }
    return out;
}

}  // namespace

QString Money::amountText(std::int64_t microUsd, const QString& language) const {
    using namespace agentspeed::money;
    const auto& c = CurrencyTable::bundled().currencyOrUsd(currency.toStdString());
    const auto r = Decimal::parse(rate.toStdString()).value_or(Decimal(1));
    return q(format(amount(microUsd, r), c, language.toStdString(), Form::Amount).text);
}

QString dateText(std::int64_t day, DateStyle style, const QString& language) {
    static const char* const months[] = {"Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"};
    const auto c = as::civil(day);
    const bool spelled = language != QLatin1String("zh-Hant") && language != QLatin1String("zh-Hans") && language != QLatin1String("ja");
    const QString month = QString::fromLatin1(months[std::clamp(c.month, 1, 12) - 1]);
    switch (style) {
        case DateStyle::Date:
            return spelled ? QStringLiteral("%1 %2, %3").arg(month).arg(c.day).arg(c.year) : QStringLiteral("%1/%2/%3").arg(c.year).arg(c.month).arg(c.day);
        case DateStyle::MonthDay:
            return spelled ? QStringLiteral("%1 %2").arg(month).arg(c.day) : QStringLiteral("%1/%2").arg(c.month).arg(c.day);
        case DateStyle::YearMonth:
            return spelled ? QStringLiteral("%1 %2").arg(month).arg(c.year) : QStringLiteral("%1年%2月").arg(c.year).arg(c.month);
        case DateStyle::Weekday: {
            const int index = as::weekday(day) - 1;
            if (language == QLatin1String("zh-Hant")) return QStringLiteral("週") + QStringLiteral("日一二三四五六").mid(index, 1);
            if (language == QLatin1String("zh-Hans")) return QStringLiteral("周") + QStringLiteral("日一二三四五六").mid(index, 1);
            if (language == QLatin1String("ja")) return QStringLiteral("日月火水木金土").mid(index, 1);
            static const char* const names[] = {"Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"};
            return QString::fromLatin1(names[index]);
        }
    }
    return {};
}

QString kindText(const as::Report& report, const Strings& strings) {
    if (report.period.kind == as::Kind::Career) return strings.t(QStringLiteral("share.card.career"));
    return strings.t(QStringLiteral("share.kind.") + q(std::string(as::kindId(report.period.kind))));
}

QString rangeText(const as::Report& report, const Strings& strings, std::int64_t today) {
    const QString language = strings.language();
    const auto& range = report.period.range;
    switch (report.period.kind) {
        case as::Kind::Day:
            return dateText(range.start, DateStyle::Date, language) + QLatin1Char(' ') + dateText(range.start, DateStyle::Weekday, language);
        case as::Kind::Week: {
            const bool sameYear = as::civil(range.start).year == as::civil(range.end).year;
            return dateText(range.start, DateStyle::Date, language) + QStringLiteral(" – ") +
                   dateText(range.end, sameYear ? DateStyle::MonthDay : DateStyle::Date, language);
        }
        case as::Kind::Month: return dateText(range.start, DateStyle::YearMonth, language);
        case as::Kind::Year: return QString::number(as::civil(range.start).year);
        case as::Kind::Career: {
            const auto first = report.firstDay.value_or(range.start);
            return strings.fmt(QStringLiteral("share.card.since"),
                               {dateText(first, DateStyle::Date, language), q(as::grouped(today - first + 1))});
        }
    }
    return {};
}

CardContent content(const as::Report& report, const std::optional<as::Title>& title, const Strings& strings, const Money& money,
                    bool showsCost, std::int64_t today) {
    const QString language = strings.language();
    const auto champion = report.champion();
    const bool agentCard = report.source.has_value();
    CardContent c;
    c.language = language;
    c.kind = kindText(report, strings);
    c.range = rangeText(report, strings, today);
    c.isEmpty = report.isEmpty();
    c.emptyText = strings.t(QStringLiteral("share.empty"));
    c.heroEyebrow = strings.t(QStringLiteral("share.card.tokens"));
    const auto hero = as::compact(report.tokens, language.toStdString());
    c.heroNumber = q(hero.number);
    c.heroUnit = q(hero.unit);
    c.exact = strings.fmt(QStringLiteral("share.card.exact"), {q(as::grouped(report.tokens))});
    if (showsCost && report.costMicroUsd > 0) {
        c.cost = strings.fmt(QStringLiteral("share.card.cost"), {money.amountText(report.costMicroUsd, language)});
    }
    if (champion) {
        const QString eyebrow = agentCard ? QStringLiteral("share.card.champion.agent")
                                          : QStringLiteral("share.card.champion.") + q(std::string(as::kindId(report.period.kind)));
        c.champion = CardContent::Champion{strings.t(eyebrow), sourceName(*champion, strings), tintOf(*champion), title};
    }
    c.rowsTitle = strings.t(agentCard ? QStringLiteral("share.card.models") : QStringLiteral("share.card.agents"));
    for (const int limit : kRowLimits) {
        const auto n = static_cast<std::size_t>(limit);
        c.rowSets << (agentCard ? modelRows(report, n, strings, money, showsCost) : agentRows(report, n, strings, money, showsCost));
    }
    c.stats = stats(report, strings, today);
    c.footer = strings.t(QStringLiteral("share.card.footer"));
    c.address = QString::fromLatin1(kAddress);
    c.tint = champion ? tintOf(*champion) : kDefaultAccent;
    return c;
}

}  // namespace share
