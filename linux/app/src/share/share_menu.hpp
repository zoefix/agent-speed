#pragma once

#include <QIcon>
#include <QString>
#include <QVector>
#include <functional>

class QMenu;
class QWidget;
class Strings;

// SHARE 7 Entries: `share.menu` with the share symbol and a submenu of the five card kinds (`share.kind.*`, career as
// `share.card.career` after a separator); each opens the share window on its kind.
namespace share {

struct KindEntry {
    QString id;
    QString titleKey;
    // Career follows the four reports after a separator.
    bool separatorBefore = false;
};
// The five kinds in menu order: `share.kind.day` … `share.kind.year`, then `share.card.career`.
QVector<KindEntry> kindEntries();
// The theme's share icon (`document-share`, else `emblem-shared`); null when the theme has neither.
QIcon shareIcon();
QString kindTitleKey(const QString& kind);
// The submenu, titled and with its icon; `open` gets the kind id (`day` … `career`).
QMenu* kindsMenu(const Strings& strings, std::function<void(const QString& kind)> open, QWidget* parent = nullptr);
// Its texts in the current language.
void retranslateKinds(QMenu* menu, const Strings& strings);

}  // namespace share
