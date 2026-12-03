import QtQuick
import QtQuick.Controls

// One column of the System Usage section (DESIGN 15 Dashboard): the label and the percent on one baseline, 6 px, the
// chart, 6 px, the caption. While a pointer is over either chart, a capsule with that second's time and percent takes
// the line's place, centred over the crosshair. One accessibility element with the chart as its child image.
Item {
    id: column
    property string label
    property int percent: -1
    property string percentText: "–"
    property var samples: []
    // The value's place in a sample row: 1 CPU, 2 memory.
    property int valueColumn: 1
    property int hoverIndex: -1
    property string caption
    property string captionTip
    property string spoken
    property string chartSpoken
    signal pointerMoved(real fraction)

    readonly property bool hovering: hoverIndex >= 0 && hoverIndex < samples.length
    // The hovered second, kept while the capsule fades out.
    property real hoverTime: 0
    property int hoverValue: -1
    property real hoverX: 0

    implicitHeight: captionText.y + captionText.implicitHeight
    Accessible.role: Accessible.Grouping
    Accessible.name: spoken

    // The label color, from 90 % the quota red, the tertiary `–` while unknown.
    function valueColor(value) { return value < 0 ? Theme.ink3 : value >= 90 ? Theme.danger : Theme.ink }
    function syncHover() {
        if (!hovering) return
        hoverTime = samples[hoverIndex][0]
        hoverValue = samples[hoverIndex][valueColumn]
        hoverX = 0.5 + (1 - (samples[samples.length - 1][0] - hoverTime) / chart.spanMs) * Math.max(0, width - 1)
    }
    onHoverIndexChanged: syncHover()
    onSamplesChanged: syncHover()
    onWidthChanged: syncHover()

    Item {
        id: line
        width: parent.width
        height: number.implicitHeight
        opacity: column.hovering ? 0 : 1
        Behavior on opacity { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }
        Text {
            anchors.left: parent.left
            anchors.right: number.left
            anchors.rightMargin: 8
            anchors.baseline: number.baseline
            text: column.label
            color: Theme.ink2
            font.pixelSize: 11
            font.weight: Font.Medium
            elide: Text.ElideRight
            Accessible.ignored: true
        }
        Text {
            id: number
            anchors.right: parent.right
            text: column.percentText
            color: column.valueColor(column.percent)
            font.pixelSize: 15
            font.weight: Font.DemiBold
            font.features: Theme.tabular
            Accessible.ignored: true
        }
    }

    Rectangle {
        id: capsule
        x: Math.max(0, Math.min(column.width - width, column.hoverX - width / 2))
        anchors.verticalCenter: line.verticalCenter
        width: readout.implicitWidth + 14
        height: readout.implicitHeight + 4
        radius: height / 2
        color: Theme.capsuleFill
        border.width: 1
        border.color: Theme.capsuleLine
        opacity: column.hovering ? 1 : 0
        visible: opacity > 0
        Behavior on opacity { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }
        Accessible.ignored: true
        Row {
            id: readout
            anchors.centerIn: parent
            spacing: 6
            Text {
                text: Qt.formatDateTime(new Date(column.hoverTime), "HH:mm:ss")
                color: Theme.ink2
                font.pixelSize: 10
                font.weight: Font.Medium
                font.features: Theme.tabular
            }
            Text {
                text: column.hoverValue < 0 ? "–" : column.hoverValue + "%"
                color: column.valueColor(column.hoverValue)
                font.pixelSize: 10
                font.weight: Font.DemiBold
                font.features: Theme.tabular
            }
        }
    }

    SystemUsageChart {
        id: chart
        y: line.height + 6
        width: parent.width
        height: 28
        samples: column.samples
        valueIndex: column.valueColumn
        hoverIndex: column.hoverIndex
        onPointerMoved: fraction => column.pointerMoved(fraction)
        Accessible.role: Accessible.Graphic
        Accessible.name: column.chartSpoken
    }

    Text {
        id: captionText
        y: chart.y + chart.height + 6
        width: parent.width
        text: column.caption
        color: Theme.ink2
        font.pixelSize: 11
        font.features: Theme.tabular
        elide: Text.ElideMiddle
        Accessible.ignored: true
        HoverHandler { id: captionHover }
        ToolTip.visible: captionHover.hovered && column.captionTip.length > 0
        ToolTip.delay: 450
        ToolTip.text: column.captionTip
    }
}
