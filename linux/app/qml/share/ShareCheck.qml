import QtQuick

// A checkbox in the app's own style: a rounded square that fills with the accent and a white check.
Item {
    id: check
    property string text
    property bool checked: false
    signal toggled(bool checked)
    implicitWidth: row.implicitWidth
    implicitHeight: 28
    activeFocusOnTab: true
    Accessible.role: Accessible.CheckBox
    Accessible.name: text
    Accessible.checkable: true
    Accessible.checked: checked
    Accessible.onToggleAction: toggled(!checked)
    Accessible.onPressAction: toggled(!checked)
    Keys.onSpacePressed: toggled(!checked)

    Row {
        id: row
        anchors.verticalCenter: parent.verticalCenter
        spacing: 8
        Rectangle {
            id: box
            anchors.verticalCenter: parent.verticalCenter
            width: 17
            height: 17
            radius: 5
            color: check.checked ? Theme.accent : (Theme.dark ? Qt.rgba(1, 1, 1, 0.06) : "white")
            border.width: check.checked ? 0 : 1
            border.color: Theme.dark ? Qt.rgba(1, 1, 1, 0.22) : Qt.rgba(0, 0, 0, 0.22)
            Behavior on color { ColorAnimation { duration: 120 } }
            Rectangle {
                anchors.centerIn: parent
                width: parent.width + 5
                height: parent.height + 5
                radius: parent.radius + 2.5
                color: "transparent"
                border.width: check.activeFocus ? 2 : 0
                border.color: Qt.rgba(Theme.accent.r, Theme.accent.g, Theme.accent.b, 0.5)
            }
            Glyph {
                anchors.centerIn: parent
                width: 13
                height: 13
                name: "check"
                color: "white"
                visible: check.checked
            }
        }
        Text {
            anchors.verticalCenter: parent.verticalCenter
            text: check.text
            color: Theme.ink
            font.pixelSize: 13
        }
    }
    MouseArea {
        anchors.fill: parent
        cursorShape: Qt.PointingHandCursor
        onClicked: check.toggled(!check.checked)
    }
}
