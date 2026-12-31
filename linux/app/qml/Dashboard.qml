import QtQuick
import QtQuick.Controls
import QtQuick.Effects
import QtQuick.Layouts
import QtCore
import "Format.js" as Format
import "Heat.js" as Heat
import "Sync.js" as Sync
import AgentSpeed.Orb

// DESIGN 4: the dashboard, a 368-wide flyout beside the tray (or a plain window where there is no tray).
Window {
    id: root
    property bool flyout: true
    readonly property int margin: flyout ? 24 : 0
    // Set by the flyout from the work area; taller content scrolls inside the panel.
    property int maxPanelHeight: 100000
    readonly property int wantedHeight: Math.ceil(frame.height) + margin * 2
    readonly property var snap: appState.snapshot
    readonly property int collapsedRows: 6

    width: 368 + margin * 2
    color: flyout ? "transparent" : Theme.panel
    title: S.tr2(S.rev, "app.name")
    flags: flyout ? (Qt.Tool | Qt.FramelessWindowHint | Qt.WindowStaysOnTopHint | Qt.NoDropShadowWindowHint) : Qt.Window

    signal dismissed()
    signal settingsRequested()
    signal sourcesRequested()
    readonly property bool loading: root.snap.nowMs === undefined
    readonly property bool noSources: {
        if (loading || root.snap.demo === true) return false
        const sources = root.snap.sources || []
        for (let i = 0; i < sources.length; ++i) if (sources[i].enabled && sources[i].available) return false
        return true
    }
    readonly property bool showContent: !loading && !noSources
    // DESIGN 4: what could not be read fully — known limits with an info mark, read failures with a warning mark.
    readonly property var warningLines: {
        const w = root.snap.warnings || {}
        const out = []
        if (w.partialHistory) out.push({ text: S.tr2(S.rev, "warning.partialHistory"), alert: false })
        if ((w.unreadableFiles || 0) > 0) out.push({ text: Format.fill(S.tr2(S.rev, "warning.unreadable"), [w.unreadableFiles]), alert: true })
        if ((w.malformedLines || 0) > 0) out.push({ text: Format.fill(S.tr2(S.rev, "warning.malformed"), [w.malformedLines]), alert: true })
        if ((w.unfinalized || 0) > 0) out.push({ text: Format.fill(S.tr2(S.rev, "warning.unfinalized"), [w.unfinalized]), alert: false })
        const unsupported = w.unsupported || []
        for (let i = 0; i < unsupported.length; ++i)
            out.push({ text: Format.fill(S.tr2(S.rev, "warning.unsupportedFormat"), [S.tr2(S.rev, "source." + unsupported[i])]), alert: true })
        return out
    }
    signal historyRequested()
    readonly property bool moneyLive: prefs.liveUnit === "cost"
    readonly property bool bothUnits: prefs.liveUnit === "both"

    Settings {
        id: dashboardState
        category: "dashboard"
        property bool agentsExpanded: false
    }

    ListModel { id: sourceModel }
    ListModel { id: agentModel }
    // DESIGN 13 Dashboard → Hosts, only while remote hosts exist.
    ListModel { id: hostModel }
    function applyHosts() {
        var rows = []
        var raw = hostsView.dashboard
        // The quota demo's host joins an empty Hosts section (screenshots).
        if (raw.length === 0 && root.snap.demo === true) {
            const demo = quotas.demoHosts || []
            raw = demo.length > 0 ? [{ key: "local", name: hostsView.localName, dot: "connected", connected: true, live: 1074, liveText: "1074",
                                       todayText: "492.2k" }] : []
            for (let e = 0; e < demo.length; ++e)
                raw.push({ key: demo[e].key, name: demo[e].name, dot: "connected", connected: true, live: 181, liveText: "181", todayText: "87.4k" })
        }
        for (var h = 0; h < raw.length; ++h) {
            var r = raw[h]
            rows.push({ key: r.key, name: r.name, dot: r.dot, connected: r.connected, word: r.word || "", live: r.live || 0,
                        liveText: r.liveText || "0", todayText: r.todayText || "0", todayCostText: r.todayCostText || "" })
        }
        Sync.sync(hostModel, rows, "key")
    }
    Connections {
        target: hostsView
        function onDashboardChanged() { root.applyHosts() }
    }
    Connections {
        target: quotas
        function onChanged() {
            root.applySnapshot()
            root.applyHosts()
        }
    }

    function applySnapshot() {
        var s = appState.snapshot
        var sources = []
        var rawSources = s.sources || []
        // DESIGN 4: a source with a quota observed within the last 24 hours is listed too, its today values at 0.
        var listed = quotas.listed || []
        for (var i = 0; i < rawSources.length; ++i) {
            var src = rawSources[i]
            if (!src.enabled || !(src.live > 0 || src.today > 0 || listed.indexOf(src.source) >= 0)) continue
            sources.push({ key: src.source, source: src.source, name: src.name, todayText: src.todayText, live: src.live })
        }
        // The demo's snapshot names only some sources: the rest of the quota demo joins in source order.
        if (root.snap.demo === true) {
            const order = ["codex", "claudeCode", "claudeDesktop", "deepseek", "opencode", "gemini", "omp", "antigravity", "workbuddy",
                           "workbuddyAi", "zcode", "kimi", "grokBuild", "pi", "openclaw", "hermes", "droid", "devin", "qoder", "qoderCli",
                           "codebuddyCode", "openbitfun", "commandCode", "minimaxCode", "alma"]
            for (let q = 0; q < listed.length; ++q) {
                if (sources.some(r => r.source === listed[q])) continue
                sources.push({ key: listed[q], source: listed[q], name: S.tr2(S.rev, "source." + listed[q]), todayText: "0", live: 0 })
            }
            sources.sort((a, b) => order.indexOf(a.source) - order.indexOf(b.source))
        }
        Sync.sync(sourceModel, sources, "key")
        root.sourceRev++

        var raw = s.agents || []
        var shown = dashboardState.agentsExpanded ? raw : raw.slice(0, collapsedRows)
        var facts = Sync.tree(shown)
        var agents = []
        for (var j = 0; j < shown.length; ++j) {
            var a = shown[j]
            var detail = a.model ? a.model + " · " + a.sourceName : a.sourceName
            agents.push({
                key: a.id, source: a.source, project: a.project || a.sourceName, detail: detail, hostName: a.hostName || "", phase: a.phase,
                live: a.live, depth: a.depth, continues: facts[j].continues, hasChildren: facts[j].hasChildren,
                rails: facts[j].rails, effort: a.effort || "", effortLevel: a.effortLevel, effortTop: a.effortTop,
                effortConfigured: a.effortConfigured, speedConfigured: a.speedConfigured, modesA11y: a.modesA11y || "",
                bolts: a.bolts, perf: a.perf, perfForm: a.perfForm, perfProvisional: a.perfProvisional, perfA11y: a.perfA11y || "", looping: a.looping,
                trafficSuffix: a.trafficSuffix || "", status: a.status || "", liveText: a.liveText || "0"
            })
        }
        Sync.sync(agentModel, agents, "key")
        measurePerf(shown)
        // The capsule column is as wide as the widest capsule among the visible rows (DESIGN 4).
        var widest = 0, deepest = 0
        for (var c = 0; c < shown.length; ++c) {
            widest = Math.max(widest, capsuleWidth(shown[c], true))
            deepest = Math.max(deepest, shown[c].depth)
        }
        // The name block keeps 72 px at the deepest indent, or every capsule drops its word.
        var room = 328 - deepest * 12 - 16 - 10 - 10 - perfCellWidth - 6 - 52 - (widest > 0 ? 8 : 0)
        capsuleWords = room - widest >= 72
        if (!capsuleWords) {
            widest = 0
            for (var w = 0; w < shown.length; ++w) widest = Math.max(widest, capsuleWidth(shown[w], false))
        }
        capsuleColumn = widest
        if (scoreCard.visible) {
            var info = cardInfo(cardKey)
            if (info) scoreCard.info = info
            else hideCard()
        }
    }

    // DESIGN 4 Quota lines: the columns every line of a section shares. The reset cell shows the long reset while no
    // line of the section has an amount, else the short one (user's choice 2026-11-11: `US$4,938 / ≈5,742  週五`), or
    // none when even that does not fit beside the bar at its shortest; the tooltip opens with the long reset whenever the
    // row does not show it. Each line's age shows only where it still fits after the reset (a line that cannot hold both
    // keeps the reset; its tooltip keeps the age).
    FontMetrics { id: quotaLabelMetrics; font.pixelSize: 11; font.weight: Font.Medium }
    FontMetrics { id: quotaPercentMetrics; font.pixelSize: 12; font.weight: Font.DemiBold; font.features: Theme.tabular }
    FontMetrics { id: quotaAmountMetrics; font.pixelSize: 11; font.weight: Font.Medium; font.features: Theme.tabular }
    FontMetrics { id: quotaResetMetrics; font.pixelSize: 11 }
    function quotaWidth(metrics, text) { return text.length > 0 ? Math.ceil(metrics.advanceWidth(text)) + 1 : 0 }
    function quotaFit(groups, width) {
        var label = 0, amount = 0, shortReset = 0, reset = 0
        // A cell as wide as `≈100%`, its `≈` kerned 1 px to the digits (QuotaLine).
        var percent = quotaWidth(quotaPercentMetrics, "≈100%") + 1
        for (var g = 0; g < groups.length; ++g) {
            for (var i = 0; i < groups[g].length; ++i) {
                var each = groups[g][i]
                label = Math.max(label, quotaWidth(quotaLabelMetrics, each.label))
                amount = Math.max(amount, quotaWidth(quotaAmountMetrics, (each.amount || "") + (each.cap || "")))
                shortReset = Math.max(shortReset, quotaWidth(quotaResetMetrics, each.short || ""))
            }
        }
        var fixed = label + percent + (amount > 0 ? amount + 8 : 0) + 3 * 8
        // Where the amounts leave the bar under 40 px even without resets, the label column gives way (its labels elide).
        var squeeze = Math.min(label, Math.max(0, 40 - (width - fixed)))
        label -= squeeze
        fixed -= squeeze
        var form = amount <= 0 ? "long" : shortReset > width - fixed - 52 ? "none" : "short"
        var room = width - fixed - 88
        var fitted = []
        for (var k = 0; k < groups.length; ++k) {
            var out = []
            for (var j = 0; j < groups[k].length; ++j) {
                var line = Object.assign({}, groups[k][j])
                if (form !== "long") {
                    line.reset = form === "short" ? (line.short || "") : ""
                } else if (line.reset.length > 0 && line.tooltip.startsWith(line.reset + "\n")) {
                    line.tooltip = line.tooltip.substring(line.reset.length + 1)
                }
                var tail = line.reset
                if (line.age.length > 0) {
                    var both = line.reset.length > 0 ? line.reset + " · " + line.age : line.age
                    if (Math.ceil(quotaResetMetrics.advanceWidth(both)) + 1 > room) {
                        line.tooltip = line.tooltip.length > 0 ? line.tooltip + "\n" + line.age : line.age
                        line.age = ""
                    } else {
                        tail = both
                    }
                }
                if (tail.length > 0) reset = Math.max(reset, Math.ceil(quotaResetMetrics.advanceWidth(tail)) + 1)
                out.push(line)
            }
            fitted.push(out)
        }
        // The bar keeps at least 52 px; the reset column gives way first.
        reset = Math.min(reset, Math.max(0, width - fixed - 52))
        return { groups: fitted, label: label, percent: percent, amount: amount, reset: reset }
    }
    // Development aid: --quota-tooltip=<source>:<label> keeps that Sources line's tooltip open (snapshots).
    readonly property string quotaTipPin: {
        const args = Qt.application.arguments
        for (let i = 0; i < args.length; ++i) if (args[i].startsWith("--quota-tooltip=")) return args[i].substring(16)
        return ""
    }
    property int sourceRev: 0
    readonly property var sourceQuota: {
        root.sourceRev
        const keys = []
        const groups = []
        for (let i = 0; i < sourceModel.count; ++i) {
            const key = sourceModel.get(i).source
            const lines = (quotas.lines || {})[key] || []
            keys.push(key)
            groups.push(lines)
        }
        const fit = quotaFit(groups, 328 - 22)
        const map = {}
        for (let k = 0; k < keys.length; ++k) {
            for (const line of fit.groups[k]) line.pinned = root.quotaTipPin === keys[k] + ":" + line.label
            map[keys[k]] = fit.groups[k]
        }
        return { lines: map, label: fit.label, percent: fit.percent, amount: fit.amount, reset: fit.reset, rev: quotas.revision }
    }

    // DESIGN 13 Host quotas: every host's source sub-lines, their lines indented under the source's name, in columns
    // shared by the section.
    readonly property var hostQuota: {
        const byHost = quotas.hostLines || {}
        const keys = [], groups = [], owners = []
        for (let i = 0; i < hostModel.count; ++i) {
            const key = hostModel.get(i).key
            const sources = byHost[key] || []
            for (let k = 0; k < sources.length; ++k) {
                keys.push(key)
                owners.push(sources[k])
                groups.push(sources[k].lines)
            }
        }
        const fit = quotaFit(groups, 328 - 22 - 12)
        const hosts = {}
        for (let g = 0; g < keys.length; ++g) {
            if (!hosts[keys[g]]) hosts[keys[g]] = []
            hosts[keys[g]].push({ source: owners[g].source, name: owners[g].name, spoken: owners[g].spoken, lines: fit.groups[g] })
        }
        return { hosts: hosts, label: fit.label, percent: fit.percent, amount: fit.amount, reset: fit.reset,
                 rev: quotas.revision + hostModel.count }
    }

    property real capsuleColumn: 0
    property bool capsuleWords: true
    FontMetrics { id: capsuleMetrics; font.pixelSize: 11; font.weight: Font.Medium }
    FontMetrics { id: capsuleMarkMetrics; font.pixelSize: 10; font.weight: Font.Medium }
    FontMetrics { id: perfMetrics; font.pixelSize: 12; font.weight: Font.Medium }
    FontMetrics { id: captionMetrics; font.pixelSize: 11; font.weight: Font.Medium }
    // DESIGN 12 Number formats: the cell is measured with `8,888`; a wider text (1.28M) widens it at once and it narrows
    // 6 s after the last value that needed it.
    property real perfWide: 0
    readonly property real perfCellWidth: Math.ceil(Math.max(perfMetrics.advanceWidth("8,888"), captionMetrics.advanceWidth(S.tr2(S.rev, "intel.glyph")), perfWide))
    Timer { id: perfNarrow; interval: 6000; onTriggered: root.perfWide = 0 }
    function measurePerf(agents) {
        var widest = 0
        for (var i = 0; i < agents.length; ++i) {
            if (agents[i].perf >= 0) widest = Math.max(widest, perfMetrics.advanceWidth(agents[i].perfText || ""))
        }
        if (widest > perfMetrics.advanceWidth("8,888")) {
            perfWide = Math.max(perfWide, widest)
            perfNarrow.restart()
        }
    }

    function capsuleWidth(a, withWord) {
        var parts = []
        if (a.effortLevel >= 0) parts.push(18.5)
        var wordShown = a.effort && (withWord || (a.effortLevel < 0 && a.bolts === 0))
        if (wordShown) parts.push(capsuleMetrics.advanceWidth(a.effort.toLowerCase()))
        var configuredForm = (!a.effort || a.effortConfigured) && (a.bolts === 0 || a.speedConfigured)
        if (configuredForm && (wordShown || (!a.effort && withWord))) parts.push(capsuleMarkMetrics.advanceWidth(S.tr2(S.rev, "mode.configured.mark")))
        if (a.bolts > 0) parts.push(a.bolts > 1 ? 15 : 9)
        if (parts.length === 0) return 0
        var sum = 12 + 5 * (parts.length - 1)
        for (var i = 0; i < parts.length; ++i) sum += parts[i]
        return Math.ceil(sum)
    }

    // The score card (DESIGN 12): 0.45 s of hover shows it beside the panel; another row switches at once; it hides
    // 0.15 s after the pointer leaves.
    property string cardKey: ""
    property string hoverKey: ""
    property Item hoverItem: null
    function cardInfo(key) {
        var rows = (appState.snapshot.agents || [])
        for (var i = 0; i < rows.length; ++i) {
            if (rows[i].id === key) return rows[i].card
        }
        return null
    }
    function rowHover(key, item, hovered) {
        if (hovered) {
            hoverKey = key
            hoverItem = item
            cardHide.stop()
            if (scoreCard.visible) openCard()
            else cardShow.restart()
        } else if (hoverKey === key) {
            hoverKey = ""
            cardShow.stop()
            if (scoreCard.visible) cardHide.restart()
        }
    }
    function openCard() {
        var info = cardInfo(hoverKey)
        if (!info || !hoverItem) return
        const changed = cardKey !== hoverKey
        cardKey = hoverKey
        scoreCard.info = info
        var top = hoverItem.mapToItem(null, 0, 0).y
        var scr = root.screen
        scoreCard.availableHeight = scr ? scr.desktopAvailableHeight : 10000
        var towardLeft = !scr || (root.x + root.width / 2 > scr.virtualX + scr.width / 2)
        scoreCard.x = towardLeft ? root.x + frame.x - 8 - 320 - scoreCard.pad : root.x + frame.x + frame.width + 8 - scoreCard.pad
        var y = root.y + top - scoreCard.pad
        if (scr) {
            var minY = scr.virtualY + 8 - scoreCard.pad
            var maxY = scr.virtualY + scr.desktopAvailableHeight - 8 - scoreCard.height + scoreCard.pad
            y = Math.max(minY, Math.min(y, maxY))
        }
        scoreCard.y = y
        scoreCard.visible = true
        if (changed) scoreCard.fit()
    }
    // Keyboard: Space on a focused row (or its press action, `a11y.perf.card`) shows the card; again hides it.
    function cardToggle(key, item) {
        if (scoreCard.visible && cardKey === key) {
            hideCard()
            return
        }
        hoverKey = key
        hoverItem = item
        cardShow.stop()
        cardHide.stop()
        openCard()
    }
    function hideCard() {
        cardShow.stop()
        cardHide.stop()
        scoreCard.visible = false
        cardKey = ""
    }
    Timer { id: cardShow; interval: 450; onTriggered: root.openCard() }
    Timer { id: cardHide; interval: 150; onTriggered: root.hideCard() }
    onVisibleChanged: if (!visible) hideCard()
    ScoreCard { id: scoreCard; visible: false }
    property alias card: scoreCard
    // Development aid (--card-snapshot): the card of the row at `index` without hovering.
    function showCardFor(index) {
        var rows = appState.snapshot.agents || []
        if (index >= rows.length) return
        hoverKey = rows[index].id
        hoverItem = agentList.itemAtIndex(index)
        openCard()
    }

    Connections {
        target: appState
        function onSnapshotChanged() {
            root.applySnapshot()
            if (root.snap.demo === true && hostModel.count === 0) root.applyHosts()
        }
    }
    Component.onCompleted: {
        applySnapshot()
        applyHosts()
    }

    Shortcut {
        sequence: "Escape"
        onActivated: scoreCard.visible ? root.hideCard() : root.dismissed()
    }

    Item {
        id: frame
        x: root.margin
        y: root.margin
        width: 368
        height: Math.min(column.implicitHeight + 40, root.maxPanelHeight)

        // The shadow is drawn from a hidden copy under the panel, so the panel still shows where effects cannot run.
        Rectangle {
            id: shadowCaster
            anchors.fill: parent
            radius: 14
            color: "black"
            visible: false
        }
        // Without a GPU the effect cannot run: a few faint stacked outlines stand in for the blur.
        Repeater {
            model: root.flyout && softwareRendering ? 7 : 0
            Rectangle {
                required property int index
                x: -(index + 1) * 2
                y: -(index + 1) * 2 + 4
                width: frame.width + (index + 1) * 4
                height: frame.height + (index + 1) * 4
                radius: 14 + (index + 1) * 2
                color: "transparent"
                border.width: 2
                border.color: Qt.rgba(0, 0, 0, (Theme.dark ? 0.09 : 0.035) * (1 - index / 7))
            }
        }
        MultiEffect {
            anchors.fill: shadowCaster
            source: shadowCaster
            visible: root.flyout && !softwareRendering
            shadowEnabled: true
            shadowColor: "#000000"
            shadowOpacity: Theme.dark ? 0.5 : 0.18
            shadowBlur: 1.0
            blurMax: 20
            shadowVerticalOffset: 5
        }
        Rectangle {
            anchors.fill: parent
            radius: root.flyout ? 14 : 0
            color: Theme.panel
            border.width: root.flyout ? 1 : 0
            border.color: Theme.border
        }

        Flickable {
            id: scroller
            anchors.fill: parent
            anchors.margins: 1
            contentWidth: width
            contentHeight: column.implicitHeight + 38
            interactive: contentHeight > height
            boundsBehavior: Flickable.StopAtBounds
            clip: interactive
            ScrollBar.vertical: ScrollBar {
                id: panelBar
                policy: scroller.interactive ? ScrollBar.AlwaysOn : ScrollBar.AlwaysOff
                padding: 3
                background: null
                contentItem: Rectangle {
                    implicitWidth: panelBar.hovered || panelBar.pressed ? 6 : 4
                    radius: width / 2
                    color: Theme.ink3
                    opacity: panelBar.hovered || panelBar.pressed || scroller.moving ? 0.9 : 0.45
                    Behavior on opacity { NumberAnimation { duration: 150 } }
                }
            }

            ColumnLayout {
                id: column
                x: 19
                y: 19
                width: 328
                spacing: 0

                // SHARE 7: a right-click anywhere in the content lists the card kinds to share.
                TapHandler {
                    acceptedButtons: Qt.RightButton
                    onTapped: shareKinds.popup()
                }

                ReportInviteCard {}

                // Hero
                RowLayout {
                    Layout.fillWidth: true
                    spacing: 18

                    // DESIGN 4 Hero: the 112 pt orb (ring effects capped at Soft) with the hero vehicle or title badge.
                    Item {
                        Layout.preferredWidth: 112
                        Layout.preferredHeight: 112
                        HeroOrb {
                            anchors.centerIn: parent
                            width: 150
                            height: 150
                            diameter: 112
                            dark: Theme.dark
                            redline: prefs.redline
                            effects: orbs.effectsLevel
                            snapshot: root.snap
                            running: root.visible
                        }
                    }

                    ColumnLayout {
                        Layout.fillWidth: true
                        Layout.alignment: Qt.AlignVCenter
                        spacing: 4

                        Item {
                            id: valueRow
                            property real shown: root.snap.liveOutput || 0
                            Layout.fillWidth: true
                            implicitHeight: bigValue.implicitHeight
                            // DESIGN 9 Accessibility: the hero reads like the orb; money with the currency's name.
                            Accessible.role: Accessible.StaticText
                            Accessible.name: {
                                var title = heroTitle.text
                                if (!root.moneyLive) return Format.fill(S.tr2(S.rev, "a11y.orb"), [Format.speed(valueRow.shown), title])
                                if (root.snap.costLiveUnknown) return Format.fill(S.tr2(S.rev, "a11y.orb.costUnknown"), [title])
                                var number = root.snap.costLiveNumber || "0"
                                var amount = number.charAt(0) === "≥" ? Format.fill(S.tr2(S.rev, "a11y.orb.costAtLeast"), [number.substr(1)]) : number
                                return Format.fill(S.tr2(S.rev, "a11y.orb.cost"), [amount, S.tr2(S.rev, "currency." + (prefs.currency || "USD")), title])
                            }
                            Text {
                                id: bigValue
                                text: root.moneyLive ? (root.snap.costLiveNumber || "0") : Format.speed(valueRow.shown)
                                color: Theme.ink
                                font.pixelSize: 44
                                font.weight: Font.Bold
                                font.features: Theme.tabular
                                font.letterSpacing: -0.5
                            }
                            Text {
                                anchors.left: bigValue.right
                                anchors.leftMargin: 6
                                anchors.baseline: bigValue.baseline
                                text: root.moneyLive ? (root.snap.costSymbol || "$") + "/s" : S.tr2(S.rev, "unit.tokS")
                                color: Theme.ink2
                                font.pixelSize: 14
                                font.weight: Font.Medium
                            }
                        }
                        // The speed title of the General title theme, in the heat color (idle in the secondary color).
                        Text {
                            id: heroTitle
                            Layout.fillWidth: true
                            readonly property int level: root.snap.titleLevel || 0
                            text: { themes.rev; var t = themes.title(level); return S.language === "en" ? t.toUpperCase() : t }
                            color: level > 0 ? Theme.heatText(Heat.color(root.snap.heat || 0)) : Theme.ink3
                            font.pixelSize: 13
                            font.weight: Font.DemiBold
                            font.letterSpacing: S.language === "en" ? 0.6 : 0.4
                            elide: Text.ElideRight
                            Behavior on color { ColorAnimation { duration: 250 } }
                        }
                        Text {
                            visible: root.bothUnits
                            Layout.fillWidth: true
                            text: (root.snap.costLiveText || "") + " · " + S.tr2(S.rev, "cost.apiEquivalent")
                            color: Theme.ink2
                            font.pixelSize: 13
                            font.features: Theme.tabular
                            elide: Text.ElideRight
                        }
                        Text {
                            Layout.fillWidth: true
                            text: Format.fill(S.tr2(S.rev, "agents.context"), [root.snap.generating || 0, root.snap.tools || 0])
                            color: Theme.ink2
                            font.pixelSize: 13
                            font.features: Theme.tabular
                            elide: Text.ElideRight
                        }
                        Text {
                            Layout.fillWidth: true
                            text: Format.fill(S.tr2(S.rev, "today.summary"), [root.snap.todayOutputText || "0", (root.snap.agents || []).length])
                            color: Theme.ink3
                            font.pixelSize: 12
                            font.features: Theme.tabular
                            elide: Text.ElideRight
                        }
                    }
                }

                // DESIGN 4 states: the first read of today's logs, and no history folder for any enabled source.
                ColumnLayout {
                    visible: !root.showContent
                    Layout.fillWidth: true
                    Layout.topMargin: 28
                    Layout.bottomMargin: 28
                    spacing: 10
                    Glyph {
                        Layout.alignment: Qt.AlignHCenter
                        Layout.preferredWidth: 44
                        Layout.preferredHeight: 44
                        name: "gauge"
                        color: root.loading ? Heat.color(0.18) : Theme.ink3
                        Accessible.ignored: true
                    }
                    Text {
                        Layout.fillWidth: true
                        horizontalAlignment: Text.AlignHCenter
                        text: S.tr2(S.rev, root.loading ? "state.loading" : "state.noSources")
                        color: Theme.ink2
                        font.pixelSize: 13
                        wrapMode: Text.WordWrap
                    }
                    PillButton {
                        visible: !root.loading
                        Layout.alignment: Qt.AlignHCenter
                        text: S.tr2(S.rev, "menu.settings")
                        onClicked: {
                            root.dismissed()
                            root.sourcesRequested()
                        }
                    }
                }

                ColumnLayout {
                    visible: root.showContent
                    Layout.fillWidth: true
                    spacing: 0

                    Hairline {}

                    // Live chart
                    SectionHeader {
                        text: S.tr2(S.rev, "dashboard.live")
                        trailing: (root.snap.estimatedShare || 0) > 0 ? S.tr2(S.rev, "chart.estimated") : ""
                    }
                    LiveChart {
                        Layout.fillWidth: true
                        Layout.preferredHeight: 96
                        values: root.snap.history || []
                        peak: root.snap.peak || 0
                        peakCaption: S.tr2(S.rev, "today.peak")
                        unit: S.tr2(S.rev, "unit.tokS")
                    }

                    Hairline {}

                    // Sources
                    SectionHeader {
                        text: S.tr2(S.rev, "dashboard.sources")
                        trailing: sourceModel.count > 0 ? S.tr2(S.rev, "unit.tokS") : ""
                    }
                    Text {
                        visible: sourceModel.count === 0
                        Layout.fillWidth: true
                        text: S.tr2(S.rev, "dashboard.sources.empty")
                        color: Theme.ink2
                        font.pixelSize: 13
                        wrapMode: Text.Wrap
                    }
                    ListView {
                        id: sourceList
                        Layout.fillWidth: true
                        Layout.preferredHeight: contentHeight
                        visible: sourceModel.count > 0
                        interactive: false
                        model: sourceModel
                        delegate: SourceRow {
                            width: sourceList.width
                            quotaItems: root.sourceQuota.lines[source] || []
                            quotaSpoken: (quotas.spoken || {})[source] || ""
                            invite: source === "claudeCode" && quotas.invite
                            labelWidth: root.sourceQuota.label
                            percentWidth: root.sourceQuota.percent
                            amountWidth: root.sourceQuota.amount
                            resetWidth: root.sourceQuota.reset
                            onInviteAccepted: quotas.openCliSettings()
                            onInviteDismissed: prefs.quotaCliInviteDismissed = true
                        }
                        add: Transition { NumberAnimation { property: "opacity"; from: 0; to: 1; duration: 220 } }
                        remove: Transition { NumberAnimation { property: "opacity"; to: 0; duration: 180 } }
                        displaced: Transition { NumberAnimation { property: "y"; duration: 220; easing.type: Easing.OutCubic } }
                    }

                    // Hosts (DESIGN 13): between Sources and Agents, while remote hosts exist.
                    Hairline { visible: hostsSection.visible }
                    ColumnLayout {
                        id: hostsSection
                        visible: (hostsView.shown || (root.snap.demo === true && (quotas.demoHosts || []).length > 0)) && hostModel.count > 0
                        Layout.fillWidth: true
                        spacing: 0
                        SectionHeader {
                            text: S.tr2(S.rev, "remote.hosts")
                            trailing: S.tr2(S.rev, "unit.tokS")
                        }
                        ListView {
                            id: hostList
                            Layout.fillWidth: true
                            Layout.preferredHeight: contentHeight
                            interactive: false
                            model: hostModel
                            delegate: HostRow {
                                width: hostList.width
                                quotaSources: root.hostQuota.hosts[key] || []
                                labelWidth: root.hostQuota.label
                                percentWidth: root.hostQuota.percent
                                amountWidth: root.hostQuota.amount
                                resetWidth: root.hostQuota.reset
                            }
                            add: Transition { NumberAnimation { property: "opacity"; from: 0; to: 1; duration: 220 } }
                            remove: Transition { NumberAnimation { property: "opacity"; to: 0; duration: 180 } }
                            displaced: Transition { NumberAnimation { property: "y"; duration: 220; easing.type: Easing.OutCubic } }
                        }
                    }

                    Hairline {}

                    // Agents
                    SectionHeader {
                        text: S.tr2(S.rev, "dashboard.agents")
                        trailing: agentModel.count > 0 ? S.tr2(S.rev, "unit.tokS") : ""
                        secondary: agentModel.count > 0 ? S.tr2(S.rev, "intel.glyph") : ""
                        secondaryTip: S.tr2(S.rev, "agents.intel.hint")
                        // The 性能 caption's right edge sits on the 性能 column's: the live slot (52) and the 6 px gap.
                        secondaryEdge: 58
                    }
                    RowLayout {
                        visible: agentModel.count === 0
                        Layout.fillWidth: true
                        Layout.topMargin: 2
                        Layout.bottomMargin: 2
                        spacing: 8
                        Glyph { name: "gauge"; color: Theme.ink3; Layout.preferredWidth: 16; Layout.preferredHeight: 16 }
                        Text {
                            Layout.fillWidth: true
                            text: S.tr2(S.rev, "agents.empty")
                            color: Theme.ink2
                            font.pixelSize: 13
                            elide: Text.ElideRight
                        }
                    }
                    ListView {
                        id: agentList
                        Layout.fillWidth: true
                        Layout.preferredHeight: Math.min(contentHeight, 12 * 40)
                        visible: agentModel.count > 0
                        interactive: contentHeight > height
                        boundsBehavior: Flickable.StopAtBounds
                        clip: interactive
                        model: agentModel
                        ScrollBar.vertical: ScrollBar { policy: agentList.interactive ? ScrollBar.AsNeeded : ScrollBar.AlwaysOff }
                        delegate: AgentRow {
                            width: agentList.width
                            capsuleColumn: root.capsuleColumn
                            capsuleWords: root.capsuleWords
                            perfWidth: root.perfCellWidth
                            onHoverChanged: hovered => root.rowHover(key, this, hovered)
                            onCardRequested: root.cardToggle(key, this)
                            onActiveFocusChanged: if (activeFocus && scoreCard.visible && root.cardKey !== key) root.cardToggle(key, this)
                        }
                        add: Transition { NumberAnimation { property: "opacity"; from: 0; to: 1; duration: 220 } }
                        remove: Transition { NumberAnimation { property: "opacity"; to: 0; duration: 180 } }
                        displaced: Transition { NumberAnimation { property: "y"; duration: 220; easing.type: Easing.OutCubic } }
                    }
                    Item {
                        id: disclosure
                        readonly property int total: (root.snap.agents || []).length
                        visible: total > root.collapsedRows
                        Layout.fillWidth: true
                        implicitHeight: 30
                        Rectangle {
                            anchors.fill: parent
                            anchors.leftMargin: -6
                            anchors.rightMargin: -6
                            radius: 7
                            color: disclosureArea.containsMouse ? Theme.hover : "transparent"
                        }
                        Row {
                            anchors.verticalCenter: parent.verticalCenter
                            spacing: 6
                            Glyph {
                                anchors.verticalCenter: parent.verticalCenter
                                width: 12
                                height: 12
                                name: "chevron"
                                color: Theme.ink2
                                rotation: dashboardState.agentsExpanded ? 180 : 0
                                Behavior on rotation { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }
                            }
                            Text {
                                anchors.verticalCenter: parent.verticalCenter
                                text: dashboardState.agentsExpanded ? S.tr2(S.rev, "agents.collapse")
                                                           : Format.fill(S.tr2(S.rev, "agents.expand"), [disclosure.total - root.collapsedRows])
                                color: Theme.ink2
                                font.pixelSize: 12
                                font.weight: Font.Medium
                            }
                        }
                        MouseArea {
                            id: disclosureArea
                            anchors.fill: parent
                            hoverEnabled: true
                            cursorShape: Qt.PointingHandCursor
                            onClicked: {
                                dashboardState.agentsExpanded = !dashboardState.agentsExpanded
                                root.applySnapshot()
                            }
                        }
                        Accessible.role: Accessible.Button
                        Accessible.name: dashboardState.agentsExpanded ? S.tr2(S.rev, "agents.collapse")
                                                              : Format.fill(S.tr2(S.rev, "agents.expand.a11y"), [disclosure.total])
                    }

                    Hairline {}

                    // Today
                    SectionHeader { text: S.tr2(S.rev, "dashboard.today") }
                    GridLayout {
                        Layout.fillWidth: true
                        columns: 2
                        columnSpacing: 16
                        rowSpacing: 12
                        StatCell { caption: S.tr2(S.rev, "today.output"); value: root.snap.todayOutputText || "0" }
                        StatCell { caption: S.tr2(S.rev, "today.input"); value: root.snap.todayInputText || "0" }
                        StatCell { caption: S.tr2(S.rev, "today.requests"); value: root.snap.todayRequestsText || "0" }
                        StatCell {
                            caption: S.tr2(S.rev, "today.average")
                            value: root.snap.todayAverageText || "–"
                            unit: root.snap.todayAverageText && root.snap.todayAverageText !== "–" ? S.tr2(S.rev, "unit.tokS") : ""
                        }
                    }
                    // DESIGN 9 Today: the cost row under the grid, with its ⓘ breakdown.
                    RowLayout {
                        Layout.fillWidth: true
                        Layout.topMargin: 12
                        spacing: 6
                        Text {
                            text: S.tr2(S.rev, "today.cost")
                            color: Theme.ink2
                            font.pixelSize: 12
                        }
                        Text {
                            Layout.fillWidth: true
                            text: S.tr2(S.rev, "cost.apiEquivalent")
                            color: Theme.ink3
                            font.pixelSize: 11
                            elide: Text.ElideRight
                        }
                        Text {
                            text: root.snap.costTodayText || "–"
                            color: Theme.ink
                            font.pixelSize: 13
                            font.weight: Font.DemiBold
                            font.features: Theme.tabular
                        }
                        IconButton {
                            id: costInfoButton
                            glyph: "info"
                            label: S.tr2(S.rev, "today.cost")
                            implicitWidth: 22
                            implicitHeight: 22
                            onClicked: costInfo.open()
                            Popup {
                                id: costInfo
                                x: costInfoButton.width - width
                                y: costInfoButton.height + 4
                                width: 280
                                padding: 14
                                background: Rectangle { radius: 10; color: Theme.cardFill; border.width: 1; border.color: Theme.cardLine }
                                readonly property var rows: {
                                    const sources = (root.snap.sources || []).filter(s => s.enabled && (s.todayCost || 0) > 0 && (!s.subscribed || prefs.includeSubscriptions))
                                    return sources.sort((a, b) => b.todayCost - a.todayCost)
                                }
                                readonly property real total: rows.reduce((sum, s) => sum + s.todayCost, 0)
                                contentItem: Column {
                                    spacing: 6
                                    Repeater {
                                        model: costInfo.rows
                                        Column {
                                            required property var modelData
                                            width: 252
                                            spacing: 3
                                            Row {
                                                width: parent.width
                                                spacing: 6
                                                Rectangle { anchors.verticalCenter: parent.verticalCenter; width: 7; height: 7; radius: 3.5; color: Theme.sourceColor(parent.parent.modelData.source) }
                                                Text { width: parent.width - 13 - costText.width - 6; text: parent.parent.modelData.name; color: Theme.ink; font.pixelSize: 12; elide: Text.ElideRight }
                                                Text { id: costText; text: parent.parent.modelData.todayCostText; color: Theme.ink; font.pixelSize: 12; font.weight: Font.Medium; font.features: Theme.tabular }
                                            }
                                            Rectangle {
                                                x: 13
                                                width: parent.width - 13
                                                height: 3
                                                radius: 1.5
                                                color: Theme.track
                                                Rectangle {
                                                    width: costInfo.total > 0 ? parent.width * parent.parent.modelData.todayCost / costInfo.total : 0
                                                    height: 3
                                                    radius: 1.5
                                                    color: Theme.sourceColor(parent.parent.modelData.source)
                                                }
                                            }
                                        }
                                    }
                                    Text {
                                        visible: (root.snap.costUnpriced || 0) > 0
                                        width: 252
                                        text: Format.fill(S.tr2(S.rev, "cost.unpriced"), [root.snap.costUnpriced || 0])
                                        color: Theme.ink2
                                        font.pixelSize: 11
                                        wrapMode: Text.WordWrap
                                    }
                                    Text {
                                        readonly property var excluded: (root.snap.sources || []).filter(s => s.enabled && s.subscribed && !prefs.includeSubscriptions).map(s => s.name)
                                        visible: excluded.length > 0
                                        width: 252
                                        text: Format.fill(S.tr2(S.rev, "cost.subscriptionExcluded"), [excluded.join(S.tr2(S.rev, "list.separator"))])
                                        color: Theme.ink2
                                        font.pixelSize: 11
                                        wrapMode: Text.WordWrap
                                    }
                                    Text {
                                        readonly property string status: S.rev >= 0 && prefs.currency !== "USD" ? catalog.rateStatus(prefs.currency) : ""
                                        visible: status.length > 0
                                        width: 252
                                        text: status
                                        color: Theme.ink3
                                        font.pixelSize: 11
                                        wrapMode: Text.WordWrap
                                    }
                                }
                            }
                        }
                    }
                    RowLayout {
                        Layout.fillWidth: true
                        Layout.topMargin: 12
                        spacing: 8
                        Rectangle {
                            readonly property color tone: Heat.color(Heat.heatOf(root.snap.peak || 0, 2000))
                            Layout.preferredWidth: 8
                            Layout.preferredHeight: 8
                            radius: 4
                            color: tone
                        }
                        Text {
                            text: S.tr2(S.rev, "today.peak")
                            color: Theme.ink2
                            font.pixelSize: 12
                        }
                        Item { Layout.fillWidth: true }
                        Text {
                            text: (root.snap.peakText || "0") + " " + S.tr2(S.rev, "unit.tokS")
                            color: Theme.ink
                            font.pixelSize: 13
                            font.weight: Font.Medium
                            font.features: Theme.tabular
                        }
                    }

                    Hairline { visible: (root.snap.traffic || {}).enabled === true }

                    // Network (DESIGN 10)
                    TrafficSection {
                        visible: (root.snap.traffic || {}).enabled === true
                        Layout.fillWidth: true
                        traffic: root.snap.traffic || ({})
                    }

                    Hairline {}

                    // System usage (DESIGN 15)
                    SystemUsageSection {
                        Layout.fillWidth: true
                        usage: systemUsage
                    }

                }

                // DESIGN 4: notes about history that could not be read fully.
                Column {
                    visible: root.showContent && root.warningLines.length > 0
                    Layout.fillWidth: true
                    Layout.topMargin: 10
                    spacing: 4
                    Repeater {
                        model: root.warningLines
                        Row {
                            required property var modelData
                            width: parent.width
                            spacing: 5
                            Glyph {
                                y: 2
                                width: 10
                                height: 10
                                name: parent.modelData.alert ? "alertCircle" : "info"
                                color: Theme.ink2
                            }
                            Text {
                                width: parent.width - 15
                                text: parent.modelData.text
                                color: Theme.ink2
                                font.pixelSize: 11
                                wrapMode: Text.WordWrap
                            }
                        }
                    }
                }

                Hairline {}

                // Footer
                Text {
                    id: explanation
                    visible: info.checked
                    Layout.fillWidth: true
                    Layout.bottomMargin: 10
                    // DESIGN 9 Metric info: the cost explanation follows as a second paragraph.
                    text: S.tr2(S.rev, "metric.info") + "\n\n" + S.tr2(S.rev, "cost.info")
                    color: Theme.ink2
                    font.pixelSize: 12
                    lineHeight: 1.3
                    wrapMode: Text.Wrap
                }
                RowLayout {
                    Layout.fillWidth: true
                    spacing: 6
                    Text {
                        text: S.tr2(S.rev, "app.name")
                        color: Theme.ink3
                        font.pixelSize: 12
                        font.weight: Font.Medium
                    }
                    Rectangle {
                        visible: root.snap.demo === true
                        radius: height / 2
                        color: Qt.rgba(0.96, 0.62, 0.04, Theme.dark ? 0.16 : 0.12)
                        implicitHeight: 18
                        implicitWidth: demoLabel.implicitWidth + 14
                        Text {
                            id: demoLabel
                            anchors.centerIn: parent
                            text: S.language.startsWith("zh") ? (S.language === "zh-Hans" ? "演示模式" : "示範模式") : S.language === "ja" ? "デモモード" : "Demo"
                            color: Theme.amber
                            font.pixelSize: 11
                            font.weight: Font.DemiBold
                        }
                    }
                    // UPDATES 4: a compact pill that opens the update window.
                    Rectangle {
                        visible: network.updateState === "available"
                        radius: height / 2
                        color: Qt.rgba(Theme.accent.r, Theme.accent.g, Theme.accent.b, Theme.dark ? 0.18 : 0.12)
                        implicitHeight: 18
                        implicitWidth: updateLabel.implicitWidth + 14
                        Text {
                            id: updateLabel
                            anchors.centerIn: parent
                            text: S.tr2(S.rev, "update.available.short").replace("%@", network.availableVersion)
                            color: Theme.accent
                            font.pixelSize: 11
                            font.weight: Font.DemiBold
                        }
                        TapHandler { onTapped: { root.dismissed(); network.showUpdate() } }
                        HoverHandler { cursorShape: Qt.PointingHandCursor }
                    }
                    Item { Layout.fillWidth: true }
                    // DESIGN 11: reporting is on (or being set up); a dot when the user must act.
                    IconButton {
                        visible: report.indicatorVisible
                        glyph: "broadcast"
                        label: report.indicatorTip
                        opacity: report.indicatorPaused ? 0.4 : 1
                        onClicked: {
                            root.dismissed()
                            report.showSettings()
                        }
                        ToolTip.visible: hovered
                        ToolTip.text: report.indicatorTip
                        Rectangle {
                            visible: report.indicatorAttention
                            width: 5
                            height: 5
                            radius: 2.5
                            color: Theme.amber
                            x: parent.width - 9
                            y: 5
                        }
                    }
                    IconButton {
                        glyph: "chart"
                        label: S.tr2(S.rev, "history.open")
                        onClicked: {
                            root.dismissed()
                            root.historyRequested()
                        }
                    }
                    // SHARE 7: the share window on the last card; a right-click lists the kinds.
                    IconButton {
                        glyph: "share"
                        label: S.tr2(S.rev, "share.menu")
                        onClicked: {
                            root.dismissed()
                            share.open("")
                        }
                        ToolTip.visible: hovered
                        ToolTip.text: label
                        TapHandler {
                            acceptedButtons: Qt.RightButton
                            onTapped: shareKinds.popup()
                        }
                    }
                    IconButton {
                        glyph: "gear"
                        label: S.tr2(S.rev, "menu.settings")
                        onClicked: {
                            root.dismissed()
                            root.settingsRequested()
                        }
                    }
                    IconButton {
                        id: info
                        glyph: "info"
                        label: S.tr2(S.rev, "metric.info")
                        onClicked: info.checked = !info.checked
                    }
                    IconButton {
                        glyph: "power"
                        label: S.tr2(S.rev, "menu.quit")
                        onClicked: report.quitApp()
                    }
                }
            }
        }

        // Fades the last visible line while more of the panel lies below.
        Rectangle {
            anchors.left: parent.left
            anchors.right: parent.right
            anchors.bottom: parent.bottom
            anchors.margins: 1
            height: 32
            bottomLeftRadius: root.flyout ? 13 : 0
            bottomRightRadius: root.flyout ? 13 : 0
            visible: scroller.interactive
            opacity: scroller.atYEnd ? 0 : 1
            Behavior on opacity { NumberAnimation { duration: 180 } }
            gradient: Gradient {
                GradientStop { position: 0; color: Qt.rgba(Theme.panel.r, Theme.panel.g, Theme.panel.b, 0) }
                GradientStop { position: 1; color: Theme.panel }
            }
        }
    }

    component StatCell: ColumnLayout {
        id: cell
        property string caption
        property string value
        property string unit
        Layout.fillWidth: true
        Layout.preferredWidth: 1
        spacing: 2
        Text {
            text: cell.caption
            color: Theme.ink2
            font.pixelSize: 12
            Layout.fillWidth: true
            elide: Text.ElideRight
        }
        Row {
            spacing: 4
            Text {
                id: statValue
                text: cell.value
                color: Theme.ink
                font.pixelSize: 18
                font.weight: Font.DemiBold
                font.features: Theme.tabular
            }
            Text {
                anchors.baseline: statValue.baseline
                text: cell.unit
                color: Theme.ink3
                font.pixelSize: 11
            }
        }
    }

    ShareKindsMenu {
        id: shareKinds
        header: true
        onChosen: root.dismissed()
    }
}
