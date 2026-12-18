import QtQuick

// ‹ or › of the period navigator (`direction` -1 or 1).
Item {
    id: button
    property int direction: -1
    property string label
    signal clicked()
    implicitWidth: 28
    implicitHeight: 28
    activeFocusOnTab: true
    opacity: enabled ? 1 : 0.3
    Accessible.role: Accessible.Button
    Accessible.name: label
    Accessible.onPressAction: if (enabled) clicked()
    Keys.onSpacePressed: if (enabled) clicked()
    Keys.onReturnPressed: if (enabled) clicked()

    Rectangle {
        anchors.fill: parent
        radius: width / 2
        color: area.pressed ? Theme.pressed : area.containsMouse ? Theme.hover : "transparent"
        border.width: button.activeFocus ? 1.5 : 0
        border.color: Theme.accent
        Behavior on color { ColorAnimation { duration: 120 } }
    }
    Glyph {
        anchors.centerIn: parent
        width: 16
        height: 16
        name: "chevron"
        rotation: button.direction < 0 ? 90 : -90
        color: area.containsMouse ? Theme.ink : Theme.ink2
    }
    MouseArea {
        id: area
        anchors.fill: parent
        hoverEnabled: true
        cursorShape: Qt.PointingHandCursor
        enabled: button.enabled
        onClicked: button.clicked()
    }
}
