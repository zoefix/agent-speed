.pragma library

// DESIGN 10 sparkline, shared by the Network chart and the System Usage charts (DESIGN 15): an area in the label color
// at 16 % under a 1 px line at 55 %.
var fill = 0.16
var line = 0.55

// Fills between the points ({x, y}, left to right) and the baseline `base`, then strokes the line through them.
function area(ctx, points, base, ink, fillAlpha, lineAlpha) {
    var n = points.length
    if (n < 2) return
    ctx.beginPath()
    ctx.moveTo(points[0].x, base)
    for (var i = 0; i < n; ++i) ctx.lineTo(points[i].x, points[i].y)
    ctx.lineTo(points[n - 1].x, base)
    ctx.closePath()
    ctx.fillStyle = Qt.rgba(ink.r, ink.g, ink.b, fillAlpha)
    ctx.fill()
    ctx.beginPath()
    ctx.moveTo(points[0].x, points[0].y)
    for (var j = 1; j < n; ++j) ctx.lineTo(points[j].x, points[j].y)
    ctx.strokeStyle = Qt.rgba(ink.r, ink.g, ink.b, lineAlpha)
    ctx.lineWidth = 1
    ctx.stroke()
}
