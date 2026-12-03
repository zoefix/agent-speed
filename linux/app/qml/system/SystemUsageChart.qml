import QtQuick
import "Sparkline.js" as Sparkline

// DESIGN 15 Dashboard: the last 60 s of one system value, drawn as the Network sparkline on a fixed 0–100 % scale above
// a hairline at 0. Samples sit at their times with the newest at the right edge, so a chart that has just started fills
// in from the right; the oldest known 8 px always fade in; an unknown sample breaks the line. Hover or drag reports the
// pointer; `hoverIndex` stands the crosshair on that sample.
Canvas {
    id: chart
    // [time ms, CPU percent, memory percent] rows, -1 unknown; `valueIndex` picks the value.
    property var samples: []
    property int valueIndex: 1
    property int hoverIndex: -1
    // The pointer as a fraction of the width while it hovers or drags; -1 when it leaves.
    signal pointerMoved(real fraction)

    readonly property real spanMs: 60000
    readonly property real fade: 8
    readonly property color ink: Theme.ink
    readonly property color crosshair: Theme.ink3
    implicitHeight: 28
    antialiasing: true

    // 1 px lines stay whole at both edges and at 0 and 100 %.
    function xAt(time) {
        const end = samples[samples.length - 1][0]
        return 0.5 + (1 - (end - time) / spanMs) * Math.max(0, width - 1)
    }
    function yAt(value) {
        const zero = height - 0.5
        return zero - Math.min(100, Math.max(0, value)) / 100 * (zero - 0.5)
    }

    onSamplesChanged: requestPaint()
    onHoverIndexChanged: requestPaint()
    onWidthChanged: requestPaint()
    onInkChanged: requestPaint()

    onPaint: {
        const ctx = getContext("2d")
        ctx.reset()
        const zero = height - 0.5
        const n = samples.length
        if (n > 0) {
            let run = []
            let oldest = null
            const flush = () => {
                if (run.length === 1) {
                    ctx.beginPath()
                    ctx.arc(run[0].x, run[0].y, 0.75, 0, 2 * Math.PI)
                    ctx.fillStyle = Qt.rgba(ink.r, ink.g, ink.b, Sparkline.line)
                    ctx.fill()
                } else {
                    Sparkline.area(ctx, run, zero, ink, Sparkline.fill, Sparkline.line)
                }
                run = []
            }
            for (let i = 0; i < n; ++i) {
                const value = samples[i][valueIndex]
                if (value >= 0) {
                    run.push({ x: xAt(samples[i][0]), y: yAt(value) })
                    if (oldest === null) oldest = run[0].x
                } else if (run.length > 0) {
                    flush()
                }
            }
            if (run.length > 0) flush()
            // The soft leading edge: from the oldest known sample, 8 px (or what is left of the width) fade in from
            // transparent; under 1 px there is nothing to fade, so the newest sample always shows.
            const span = oldest === null ? 0 : Math.min(fade, width - oldest)
            if (span >= 1) {
                const gradient = ctx.createLinearGradient(oldest, 0, oldest + span, 0)
                gradient.addColorStop(0, Qt.rgba(0, 0, 0, 1))
                gradient.addColorStop(1, Qt.rgba(0, 0, 0, 0))
                ctx.globalCompositeOperation = "destination-out"
                ctx.fillStyle = gradient
                ctx.fillRect(0, 0, oldest + span, height)
            }
        }
        ctx.globalCompositeOperation = "destination-over"
        ctx.fillStyle = Qt.rgba(ink.r, ink.g, ink.b, 0.08)
        ctx.fillRect(0, height - 1, width, 1)
        ctx.globalCompositeOperation = "source-over"
        if (hoverIndex >= 0 && hoverIndex < n) {
            ctx.fillStyle = crosshair
            ctx.fillRect(Math.round(xAt(samples[hoverIndex][0]) - 0.5), 0, 1, height)
        }
    }

    MouseArea {
        anchors.fill: parent
        hoverEnabled: true
        preventStealing: true
        function report(x) { chart.pointerMoved(Math.min(1, Math.max(0, (x - 0.5) / Math.max(1, chart.width - 1)))) }
        onPositionChanged: mouse => report(mouse.x)
        onPressed: mouse => report(mouse.x)
        onExited: if (!pressed) chart.pointerMoved(-1)
        onReleased: if (!containsMouse) chart.pointerMoved(-1)
        onCanceled: chart.pointerMoved(-1)
    }
}
