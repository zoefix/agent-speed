import QtQuick
import QtQuick.Layouts

// DESIGN 15 Dashboard: this computer's CPU and memory in two columns, each with its percent, the last 60 s on a fixed
// 0–100 % chart and a caption. Always shown; the values are read only while the dashboard is open (METRICS 12.1).
ColumnLayout {
    id: section
    // The SystemUsageService.
    property var usage
    // The pointer over either chart as a fraction of its width (-1: none); both charts show that second.
    property real pointer: -1
    readonly property var samples: usage ? usage.samples : []
    readonly property int hoverIndex: nearest(samples, pointer >= 0 ? pointer : usage ? usage.previewPointer : -1)
    spacing: 0

    // The sample nearest the pointer's time, with now at the right edge.
    function nearest(rows, fraction) {
        if (fraction < 0 || rows.length === 0) return -1
        const time = rows[rows.length - 1][0] - 60000 * (1 - fraction)
        let best = -1
        let distance = Infinity
        for (let i = 0; i < rows.length; ++i) {
            const d = Math.abs(rows[i][0] - time)
            if (d < distance) {
                distance = d
                best = i
            }
        }
        return best
    }

    SectionHeader {
        text: S.tr2(S.rev, "system.title")
        tip: S.tr2(S.rev, "system.hint")
    }

    Item {
        Layout.fillWidth: true
        implicitHeight: cpuColumn.implicitHeight

        SystemUsageColumn {
            id: cpuColumn
            width: (parent.width - 16) / 2
            label: S.tr2(S.rev, "system.cpu")
            percent: section.usage ? section.usage.cpu : -1
            percentText: section.usage ? section.usage.cpuText : "–"
            samples: section.samples
            valueColumn: 1
            hoverIndex: section.hoverIndex
            caption: section.usage ? section.usage.logicalText : "–"
            spoken: section.usage ? section.usage.cpuSpoken : ""
            chartSpoken: section.usage ? section.usage.cpuChartSpoken : ""
            onPointerMoved: fraction => section.pointer = fraction
        }
        SystemUsageColumn {
            x: cpuColumn.width + 16
            width: cpuColumn.width
            label: S.tr2(S.rev, "system.memory")
            percent: section.usage ? section.usage.memory : -1
            percentText: section.usage ? section.usage.memoryText : "–"
            samples: section.samples
            valueColumn: 2
            hoverIndex: section.hoverIndex
            caption: section.usage ? section.usage.amountText : "–"
            captionTip: S.tr2(S.rev, "system.memory.amount.hint")
            spoken: section.usage ? section.usage.memorySpoken : ""
            chartSpoken: section.usage ? section.usage.memoryChartSpoken : ""
            onPointerMoved: fraction => section.pointer = fraction
        }
    }
}
