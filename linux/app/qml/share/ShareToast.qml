import QtQuick
import QtQuick.Controls

// The capsule over the card's foot: a character download in progress, else the last export's confirmation.
Rectangle {
    id: toast
    readonly property bool loading: share.loadingText.length > 0
    readonly property string message: loading ? share.loadingText : share.notice
    property string shown
    onMessageChanged: if (message.length > 0) shown = message
    implicitWidth: row.implicitWidth + 28
    implicitHeight: 34
    radius: height / 2
    color: Theme.dark ? Qt.rgba(0.16, 0.17, 0.2, 0.92) : Qt.rgba(1, 1, 1, 0.94)
    border.width: 1
    border.color: Theme.cardLine
    opacity: message.length > 0 ? 1 : 0
    visible: opacity > 0
    scale: message.length > 0 ? 1 : 0.96
    Behavior on opacity { NumberAnimation { duration: 220; easing.type: Easing.OutCubic } }
    Behavior on scale { NumberAnimation { duration: 220; easing.type: Easing.OutCubic } }
    Accessible.role: Accessible.StaticText
    Accessible.name: shown

    Row {
        id: row
        anchors.centerIn: parent
        spacing: 8
        BusyIndicator {
            visible: toast.loading
            running: visible
            anchors.verticalCenter: parent.verticalCenter
            implicitWidth: 16
            implicitHeight: 16
        }
        Glyph {
            visible: !toast.loading
            anchors.verticalCenter: parent.verticalCenter
            width: 15
            height: 15
            name: "checkCircle"
            color: Theme.good
        }
        Text {
            anchors.verticalCenter: parent.verticalCenter
            text: toast.shown
            color: Theme.ink
            font.pixelSize: 12
            font.weight: Font.Medium
        }
    }
}
