import QtQuick

// The share window's large buttons: an optional glyph and a label; `accent` marks the default action.
Item {
    id: button
    property string text
    property string glyph
    property bool accent: false
    signal clicked()
    implicitWidth: content.implicitWidth + 28
    implicitHeight: 32
    activeFocusOnTab: true
    opacity: enabled ? 1 : 0.45
    Accessible.role: Accessible.Button
    Accessible.name: text
    Accessible.onPressAction: if (enabled) clicked()
    Keys.onSpacePressed: if (enabled) clicked()
    Keys.onReturnPressed: if (enabled) clicked()

    Rectangle {
        anchors.fill: parent
        radius: 8
        color: button.accent ? (area.pressed ? Qt.darker(Theme.accent, 1.15) : area.containsMouse ? Qt.lighter(Theme.accent, 1.06) : Theme.accent)
                             : area.pressed ? Theme.pressed : area.containsMouse ? Theme.hover : Theme.field
        border.width: button.activeFocus ? 1.5 : (button.accent ? 0 : 1)
        border.color: button.activeFocus ? (button.accent ? Qt.lighter(Theme.accent, 1.45) : Theme.accent) : Theme.border
        Behavior on color { ColorAnimation { duration: 120 } }
    }
    Row {
        id: content
        anchors.centerIn: parent
        spacing: 7
        Glyph {
            visible: button.glyph.length > 0
            anchors.verticalCenter: parent.verticalCenter
            width: 15
            height: 15
            name: button.glyph
            color: button.accent ? "white" : Theme.ink
        }
        Text {
            anchors.verticalCenter: parent.verticalCenter
            text: button.text
            color: button.accent ? "white" : Theme.ink
            font.pixelSize: 13
            font.weight: Font.Medium
        }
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
