import QtQuick
import QtQuick.Controls

// SHARE 7 Entries: `share.menu` with the share symbol and the five card kinds (career after a separator); each opens
// the share window on its kind. As a submenu its title shows; as a popup `header` shows the title on top.
Menu {
    id: menu
    property bool header: false
    signal chosen(string kind)
    title: S.tr2(S.rev, "share.menu")
    icon.name: "document-share"

    function choose(kind) {
        share.open(kind)
        menu.chosen(kind)
    }

    MenuItem {
        visible: menu.header
        height: visible ? implicitHeight : 0
        enabled: false
        text: menu.title
        icon.name: "document-share"
    }
    MenuSeparator {
        visible: menu.header
        height: visible ? implicitHeight : 0
    }
    Repeater {
        model: ["day", "week", "month", "year"]
        MenuItem {
            required property string modelData
            text: S.tr2(S.rev, "share.kind." + modelData)
            onTriggered: menu.choose(modelData)
        }
    }
    MenuSeparator {}
    MenuItem {
        text: S.tr2(S.rev, "share.card.career")
        onTriggered: menu.choose("career")
    }
}
