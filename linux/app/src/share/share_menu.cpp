#include "share/share_menu.hpp"

#include <QMenu>

#include "agentspeed/share/period.hpp"
#include "strings.hpp"

namespace share {

QIcon shareIcon() { return QIcon::fromTheme(QStringLiteral("document-share"), QIcon::fromTheme(QStringLiteral("emblem-shared"))); }

QString kindTitleKey(const QString& kind) {
    return kind == QLatin1String("career") ? QStringLiteral("share.card.career") : QStringLiteral("share.kind.") + kind;
}

QVector<KindEntry> kindEntries() {
    QVector<KindEntry> out;
    for (const auto kind : agentspeed::share::kKinds) {
        const QString id = QString::fromLatin1(agentspeed::share::kindId(kind).data());
        out << KindEntry{id, kindTitleKey(id), kind == agentspeed::share::Kind::Career};
    }
    return out;
}

QMenu* kindsMenu(const Strings& strings, std::function<void(const QString& kind)> open, QWidget* parent) {
    auto* menu = new QMenu(parent);
    menu->setIcon(shareIcon());
    for (const auto& entry : kindEntries()) {
        if (entry.separatorBefore) menu->addSeparator();
        auto* action = menu->addAction(QString());
        action->setData(entry.id);
        QObject::connect(action, &QAction::triggered, menu, [open, id = entry.id] { open(id); });
    }
    retranslateKinds(menu, strings);
    return menu;
}

void retranslateKinds(QMenu* menu, const Strings& strings) {
    if (!menu) return;
    menu->setTitle(strings.t(QStringLiteral("share.menu")));
    for (auto* action : menu->actions()) {
        if (!action->isSeparator()) action->setText(strings.t(kindTitleKey(action->data().toString())));
    }
}

}  // namespace share
