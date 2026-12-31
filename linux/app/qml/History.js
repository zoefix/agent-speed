.pragma library

// Day rows of the history window, aggregated for a source filter and a date range (DESIGN 4b).

function pad(n) { return n < 10 ? "0" + n : String(n) }
function iso(d) { return d.getFullYear() + "-" + pad(d.getMonth() + 1) + "-" + pad(d.getDate()) }
function addDays(d, n) { var c = new Date(d.getFullYear(), d.getMonth(), d.getDate()); c.setDate(c.getDate() + n); return c }
function parse(text) { var p = text.split("-"); return new Date(+p[0], +p[1] - 1, +p[2]) }

// [from, to] ISO dates for a range id; `first` is the oldest date with data.
function bounds(range, first) {
    var today = new Date()
    var t = iso(today)
    switch (range) {
    case "today": return [t, t]
    case "yesterday": var y = iso(addDays(today, -1)); return [y, y]
    case "7d": return [iso(addDays(today, -6)), t]
    case "30d": return [iso(addDays(today, -29)), t]
    case "90d": return [iso(addDays(today, -89)), t]
    case "year": return [today.getFullYear() + "-01-01", t]
    default: return [first || t, t]
    }
}

function dayCount(from, to) { return Math.round((parse(to) - parse(from)) / 86400000) + 1 }

// DESIGN 4b, item 3: what the chart and a single day measure, in the order the control offers it, with the string that
// names the chart. A name the app does not know is the output.
var metrics = ["output", "total", "cost", "traffic"]
function metricOf(name) { return metrics.indexOf(name) >= 0 ? name : "output" }
function metricName(metric) { return metric === "total" ? "history.chart.total.hint" : "history.chart." + metricOf(metric) }

function emptyDay(date) {
    return { date: date, requests: 0, input: 0, cachedInput: 0, cacheWriteInput: 0, output: 0, reasoning: 0, measuredOutput: 0,
             measuredMs: 0, unfinalized: 0, agents: 0, cost: null, unpriced: 0, hasCost: false, peak: null, models: {},
             bySource: {}, inputBySource: {}, costBySource: {} }
}

// Per-day totals between `from` and `to` (inclusive), for one source or all. A day with agent traffic of the selection
// is a day with data even without token usage (DESIGN 10). Sources in `excluded` (subscriptions, DESIGN 9) keep their
// tokens but add no cost.
function days(rows, source, from, to, traffic, disabled, includeTools, excluded) {
    var byDate = {}
    var off = {}
    for (var o = 0; o < (disabled || []).length; ++o) off[disabled[o]] = true
    for (var k = 0; k < (traffic || []).length; ++k) {
        var t = traffic[k]
        if (t.date < from || t.date > to || t.key === "machine" || off[t.key]) continue
        if (source !== "all" && t.key !== source) continue
        if (t.rx + t.tx + (includeTools ? t.rxTools + t.txTools : 0) > 0 && !byDate[t.date]) byDate[t.date] = emptyDay(t.date)
    }
    for (var i = 0; i < rows.length; ++i) {
        var r = rows[i]
        if (r.date < from || r.date > to) continue
        if (source !== "all" && r.source !== source) continue
        var d = byDate[r.date] || (byDate[r.date] = emptyDay(r.date))
        d.requests += r.requests; d.input += r.input; d.cachedInput += r.cachedInput; d.cacheWriteInput += r.cacheWriteInput
        d.output += r.output; d.reasoning += r.reasoning; d.measuredOutput += r.measuredOutput; d.measuredMs += r.measuredMs
        d.unfinalized += r.unfinalized; d.agents += r.agents
        const free = source === "all" && excluded && excluded.indexOf(r.source) >= 0
        if (!free && r.cost !== undefined && r.cost !== null) { d.cost = (d.cost || 0) + r.cost; d.hasCost = true }
        if (!free && r.unpriced) d.unpriced += r.unpriced
        if (source === "all" && r.peak !== undefined && r.peak !== null) d.peak = Math.max(d.peak || 0, r.peak)
        d.bySource[r.source] = (d.bySource[r.source] || 0) + r.output
        d.inputBySource[r.source] = (d.inputBySource[r.source] || 0) + r.input
        if (!free && r.cost !== undefined && r.cost !== null) d.costBySource[r.source] = (d.costBySource[r.source] || 0) + r.cost
        for (var m = 0; m < r.models.length; ++m) {
            var model = r.models[m]
            var key = model.name || "?"
            var t = d.models[key] || (d.models[key] = { name: key, requests: 0, output: 0, measuredOutput: 0, measuredMs: 0, cost: 0, unknown: false })
            t.requests += model.requests; t.output += model.output; t.measuredOutput += model.measuredOutput; t.measuredMs += model.measuredMs
            if (model.cost === undefined || model.cost === null) t.unknown = true
            else t.cost += model.cost
        }
    }
    var out = []
    for (var date in byDate) out.push(byDate[date])
    out.sort(function(a, b) { return a.date < b.date ? -1 : a.date > b.date ? 1 : 0 })
    return out
}

function addTo(sum, part) { for (var key in part) sum[key] = (sum[key] || 0) + part[key] }

function totals(list) {
    var t = emptyDay("")
    var best = null
    for (var i = 0; i < list.length; ++i) {
        var d = list[i]
        t.requests += d.requests; t.input += d.input; t.cachedInput += d.cachedInput; t.output += d.output
        t.measuredOutput += d.measuredOutput; t.measuredMs += d.measuredMs; t.unpriced += d.unpriced; t.agents += d.agents
        if (d.hasCost) { t.cost = (t.cost || 0) + d.cost; t.hasCost = true }
        addTo(t.bySource, d.bySource); addTo(t.inputBySource, d.inputBySource); addTo(t.costBySource, d.costBySource)
        for (var m in d.models) {
            var x = d.models[m]
            var y = t.models[m] || (t.models[m] = { name: m, requests: 0, output: 0, measuredOutput: 0, measuredMs: 0 })
            y.requests += x.requests; y.output += x.output; y.measuredOutput += x.measuredOutput; y.measuredMs += x.measuredMs
        }
        if (!best || d.output > best.output) best = d
    }
    // 活躍 N 天 counts days with token usage only; a day with traffic alone is listed but not active (DESIGN 10).
    t.activeDays = list.filter(function(d) { return d.requests > 0 || d.output > 0 }).length
    t.best = best
    return t
}

// A day's (or a range's) value of a metric, and a source's part of it: tokens, or known micro-USD. The total is the input
// (cache reads and writes included) plus the output, `total` of METRICS 3.2, as the share cards count tokens. Traffic has
// days of its own (trafficByDate).
function metricValue(day, metric) {
    return metric === "total" ? day.input + day.output : metric === "cost" ? day.cost || 0 : day.output
}
function sourceValue(day, metric, source) {
    if (metric === "total") return (day.inputBySource[source] || 0) + (day.bySource[source] || 0)
    return (metric === "cost" ? day.costBySource : day.bySource)[source] || 0
}

// Stacking order of a range: the source with the most of the metric first (drawn at the bottom).
function sourceOrder(total, metric) {
    return Object.keys(total.bySource).sort(function(a, b) {
        return sourceValue(total, metric, b) - sourceValue(total, metric, a) || (a < b ? -1 : 1)
    })
}

// The bars of one day (DESIGN 4b, item 1), most of the metric first: every source, or the models of the chosen one.
// `value` is null without a known cost; `share` is the part of the day's metric. The history has no input and no traffic
// per model, so models keep the output for those metrics (`measure`). `traffic` is the day of trafficByDate.
function breakdown(day, source, metric, traffic) {
    var bytes = metric === "traffic" && traffic ? traffic.bySource : {}
    // One source with traffic but no token usage has no models: it shows the source's one bar (DESIGN 10).
    var bySource = source === "all" || (source in bytes && day.requests + day.input + day.output === 0)
    var measure = bySource || metric === "cost" ? metric : "output"
    var rows = []
    if (bySource) {
        var keys = Object.keys(day.bySource)
        for (var b in bytes) if (keys.indexOf(b) < 0 && bytes[b].rx + bytes[b].tx > 0) keys.push(b)
        for (var k = 0; k < keys.length; ++k) {
            var s = keys[k]
            var value = measure === "traffic" ? (s in bytes ? bytes[s].rx + bytes[s].tx : 0)
                      : measure === "cost" && !(s in day.costBySource) ? null : sourceValue(day, measure, s)
            rows.push({ source: s, name: "", output: day.bySource[s] || 0, value: value })
        }
    } else {
        for (var m in day.models) {
            var x = day.models[m]
            rows.push({ source: source, name: m, output: x.output, value: measure === "output" ? x.output : x.unknown ? null : x.cost })
        }
    }
    var whole = rows.reduce(function(a, r) { return a + (r.value || 0) }, 0)
    for (var i = 0; i < rows.length; ++i) rows[i].share = whole > 0 ? (rows[i].value || 0) / whole : 0
    rows.sort(function(a, b) { return (b.value || 0) - (a.value || 0) || b.output - a.output })
    return { measure: measure, bySource: bySource, rows: rows }
}

function speed(output, ms) { return ms > 0 ? output * 1000 / ms : -1 }

// METRICS 7: three significant digits; a value that rounds up to the next unit uses it (999 700 → 1.00M).
function compact(n) {
    var whole = Math.round(n)
    if (whole < 1000) return String(whole)
    var units = ["k", "M", "B"]
    for (var i = 0; i < units.length; ++i) {
        var scaled = whole / Math.pow(1000, i + 1)
        if (Math.round(scaled * 100) < 1000) return scaled.toFixed(2) + units[i]
        if (Math.round(scaled * 10) < 1000) return scaled.toFixed(1) + units[i]
        if (Math.round(scaled) < 1000 || i === units.length - 1) return Math.round(scaled) + units[i]
    }
}

function grouped(n) { return String(Math.round(n)).replace(/\B(?=(\d{3})+(?!\d))/g, ",") }

function delta(now, before) {
    if (!(before > 0)) return ""
    var p = (now - before) / before * 100
    return (p >= 0 ? "+" : "−") + Math.abs(p).toFixed(Math.abs(p) < 10 ? 1 : 0) + "%"
}

// DESIGN 10 Usage history: each day's traffic of the selection (tools per the setting), per source, and this computer's
// total, keyed by date.
function trafficByDate(traffic, source, from, to, disabled, includeTools) {
    var off = {}
    for (var o = 0; o < (disabled || []).length; ++o) off[disabled[o]] = true
    var out = {}
    for (var k = 0; k < (traffic || []).length; ++k) {
        var t = traffic[k]
        if (t.date < from || t.date > to) continue
        var d = out[t.date] || (out[t.date] = { rx: 0, tx: 0, rxTools: 0, txTools: 0, machineRx: 0, machineTx: 0, bySource: {}, sampledMs: 0, machineSampledMs: -1 })
        if (t.key === "machine") { d.machineRx += t.rx; d.machineTx += t.tx; d.machineSampledMs = t.sampledMs || 0; continue }
        d.sampledMs = Math.max(d.sampledMs, t.sampledMs || 0)
        if (off[t.key] || (source !== "all" && t.key !== source)) continue
        var rx = t.rx + (includeTools ? t.rxTools : 0), tx = t.tx + (includeTools ? t.txTools : 0)
        d.rx += rx; d.tx += tx; d.rxTools += t.rxTools; d.txTools += t.txTools
        var s = d.bySource[t.key] || (d.bySource[t.key] = { rx: 0, tx: 0 })
        s.rx += rx; s.tx += tx
    }
    return out
}

// DESIGN 10: whole minutes (at least one) as `time.minutes`, `time.hours` or `time.hoursMinutes`.
function duration(ms, tr) {
    var minutes = Math.floor(Math.max(ms, 60000) / 60000)
    if (minutes < 60) return fill(tr("time.minutes"), [minutes])
    var rest = minutes % 60
    return rest === 0 ? fill(tr("time.hours"), [minutes / 60]) : fill(tr("time.hoursMinutes"), [Math.floor(minutes / 60), rest])
}

// A day's traffic is partial when the recorded time falls more than two minutes short of the day so far.
function trafficPartial(day, date, todayIso) {
    if (!day) return false
    var recorded = day.machineSampledMs >= 0 ? day.machineSampledMs : day.sampledMs
    var elapsed = date === todayIso ? (Date.now() - parse(date).getTime()) / 1000 : 86400
    return recorded / 1000 < elapsed - 120
}

function recordedMs(day) { return day.machineSampledMs >= 0 ? day.machineSampledMs : day.sampledMs }

function fill(text, args) {
    var i = 0
    return text.replace(/%[@d]/g, function() { return args[i] !== undefined ? args[i++] : "" })
}
