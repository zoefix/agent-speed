import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import QtCore
import AgentSpeed.Share

// SHARE 7: pick a report or a career card, see it exactly as it will be shared, and send it on with one click.
Window {
    id: win
    width: 760
    height: 860
    minimumWidth: 600
    minimumHeight: 700
    title: S.tr2(S.rev, "share.window.title")
    color: Theme.panel

    Settings {
        category: "share"
        property alias windowWidth: win.width
        property alias windowHeight: win.height
    }

    // Opens on `kind` (`day` … `career`), or on the card it showed last.
    function present(kind) {
        if (kind !== undefined && kind !== null && String(kind).length > 0) share.selectKind(String(kind))
        show()
        raise()
        requestActivate()
    }
    onVisibleChanged: share.setOpen(visible)

    Shortcut {
        sequences: [StandardKey.Close]
        onActivated: win.close()
    }
    Shortcut {
        sequence: "Ctrl+C"
        enabled: share.canExport
        onActivated: share.copy()
    }
    Shortcut {
        sequence: "Ctrl+S"
        enabled: share.canExport
        onActivated: share.save()
    }
    Shortcut {
        sequence: "Ctrl+R"
        enabled: !share.isEmpty
        onActivated: share.reroll()
    }
    Shortcut {
        sequence: "Left"
        enabled: share.canGoEarlier
        onActivated: share.step(-1)
    }
    Shortcut {
        sequence: "Right"
        enabled: share.canGoLater
        onActivated: share.step(1)
    }

    // A soft vignette that lets the dark card stand out in either appearance.
    Rectangle {
        anchors.fill: parent
        gradient: Gradient {
            GradientStop { position: 0; color: Theme.panel }
            GradientStop { position: 1; color: Theme.dark ? Qt.darker(Theme.panel, 1.08) : Qt.darker(Theme.panel, 1.035) }
        }
    }

    ColumnLayout {
        anchors.fill: parent
        spacing: 0

        Segmented {
            Layout.alignment: Qt.AlignHCenter
            Layout.topMargin: 20
            fixedWidth: Math.min(400, win.width - 48)
            implicitHeight: 30
            value: share.kind
            options: ["day", "week", "month", "year", "career"].map(function(k) { return { value: k, label: S.tr2(S.rev, "share.kind." + k) } })
            onActivated: (v) => share.selectKind(v)
        }

        Item {
            Layout.fillWidth: true
            Layout.topMargin: 12
            Layout.preferredHeight: 34

            RowLayout {
                visible: share.kind !== "career"
                anchors.centerIn: parent
                spacing: 14
                ShareNavButton {
                    direction: -1
                    label: S.tr2(S.rev, "share.period.earlier")
                    enabled: share.canGoEarlier
                    onClicked: share.step(-1)
                }
                Text {
                    Layout.minimumWidth: 210
                    horizontalAlignment: Text.AlignHCenter
                    text: share.periodLabel
                    color: Theme.ink
                    font.pixelSize: 13
                    font.weight: Font.DemiBold
                    font.features: Theme.tabular
                }
                ShareNavButton {
                    direction: 1
                    label: S.tr2(S.rev, "share.period.later")
                    enabled: share.canGoLater
                    onClicked: share.step(1)
                }
            }

            Flickable {
                id: chips
                visible: share.kind === "career"
                anchors.fill: parent
                contentWidth: chipRow.width + 48
                contentHeight: height
                flickableDirection: Flickable.HorizontalFlick
                boundsBehavior: Flickable.StopAtBounds
                clip: true
                Row {
                    id: chipRow
                    x: Math.max(24, (chips.width - width) / 2)
                    anchors.verticalCenter: parent.verticalCenter
                    spacing: 8
                    ShareChip {
                        text: S.tr2(S.rev, "share.career.overview")
                        selected: share.careerSource.length === 0
                        onClicked: share.selectCareer("")
                    }
                    Repeater {
                        model: share.careerAgents
                        ShareChip {
                            required property var modelData
                            text: modelData.name
                            hasTint: true
                            tint: modelData.color
                            selected: share.careerSource === modelData.id
                            onClicked: share.selectCareer(modelData.id)
                        }
                    }
                }
            }
        }

        Item {
            id: stage
            Layout.fillWidth: true
            Layout.fillHeight: true
            Layout.leftMargin: 28
            Layout.rightMargin: 28
            Layout.topMargin: 16
            Layout.bottomMargin: 16
            readonly property real cardScale: Math.max(0.1, Math.min(width / 540, height / 675, 1.25))

            ShareCard {
                id: card
                anchors.centerIn: parent
                controller: share
                shadowMargin: 40
                width: 540 * stage.cardScale + 2 * shadowMargin
                height: 675 * stage.cardScale + 2 * shadowMargin
                Accessible.role: Accessible.Graphic
                Accessible.name: share.cardLabel
                Accessible.description: share.spokenSummary
            }
            ShareToast {
                anchors.horizontalCenter: parent.horizontalCenter
                y: card.y + card.height - card.shadowMargin - height - 18
            }
        }

        Rectangle {
            Layout.fillWidth: true
            implicitHeight: 1
            color: Theme.hairline
        }

        RowLayout {
            Layout.fillWidth: true
            Layout.leftMargin: 20
            Layout.rightMargin: 20
            Layout.topMargin: 14
            Layout.bottomMargin: 14
            spacing: 10
            ShareButton {
                glyph: "dice"
                text: S.tr2(S.rev, "share.action.reroll")
                enabled: !share.isEmpty
                onClicked: share.reroll()
            }
            ShareCheck {
                Layout.leftMargin: 6
                text: S.tr2(S.rev, "share.showCost")
                checked: share.showsCost
                onToggled: (on) => share.setShowsCost(on)
            }
            Item { Layout.fillWidth: true }
            ShareButton {
                text: S.tr2(S.rev, "share.action.save")
                enabled: share.canExport
                onClicked: share.save()
            }
            ShareButton {
                glyph: "copy"
                accent: true
                text: S.tr2(S.rev, "share.action.copy")
                enabled: share.canExport
                onClicked: share.copy()
            }
        }
    }
}
