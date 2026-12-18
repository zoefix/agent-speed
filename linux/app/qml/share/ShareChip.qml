import QtQuick

// A career card's chip: the overview or one agent with its color dot; the selected one carries the accent.
Item {
    id: chip
    property string text
    property color tint: "transparent"
    property bool hasTint: false
    property bool selected: false
    signal clicked()
    implicitWidth: row.implicitWidth + 22
    implicitHeight: 26
    activeFocusOnTab: true
    Accessible.role: Accessible.RadioButton
    Accessible.name: text
    Accessible.checkable: true
    Accessible.checked: selected
    Accessible.onPressAction: clicked()
    Keys.onSpacePressed: clicked()
    Keys.onReturnPressed: clicked()

    Rectangle {
        anchors.fill: parent
        radius: height / 2
        color: chip.selected ? Qt.rgba(Theme.accent.r, Theme.accent.g, Theme.accent.b, 0.18)
                             : area.containsMouse ? Theme.hover : (Theme.dark ? Qt.rgba(1, 1, 1, 0.05) : Qt.rgba(0, 0, 0, 0.04))
        border.width: chip.activeFocus ? 1.5 : 1
        border.color: chip.selected || chip.activeFocus ? Qt.rgba(Theme.accent.r, Theme.accent.g, Theme.accent.b, 0.55)
                                                         : (Theme.dark ? Qt.rgba(1, 1, 1, 0.08) : Qt.rgba(0, 0, 0, 0.08))
        Behavior on color { ColorAnimation { duration: 150 } }
    }
    Row {
        id: row
        anchors.centerIn: parent
        spacing: 6
        Rectangle {
            visible: chip.hasTint
            anchors.verticalCenter: parent.verticalCenter
            width: 7
            height: 7
            radius: 3.5
            color: chip.tint
        }
        Text {
            anchors.verticalCenter: parent.verticalCenter
            text: chip.text
            color: Theme.ink
            font.pixelSize: 12
            font.weight: chip.selected ? Font.DemiBold : Font.Normal
        }
    }
    MouseArea {
        id: area
        anchors.fill: parent
        hoverEnabled: true
        cursorShape: Qt.PointingHandCursor
        onClicked: chip.clicked()
    }
}
