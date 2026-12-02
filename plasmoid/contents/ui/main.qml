import QtQuick
import QtQuick.Layouts
import QtQuick.Controls
import org.kde.plasma.core as PlasmaCore
import org.kde.plasma.plasmoid
import org.kde.notification
import "../code/api.js" as Api
import "Format.js" as Format

PlasmoidItem {
    id: root
    property var daemonState: null
    property var activeTile: null
    property string activeKind: ""
    property int activeIndex: -1
    property var settingsListener: null
    property bool localUpdating: false
    property bool sawDaemonUpdating: false
    property string updateBaselineStartedAt: ""
    readonly property bool isUpdating: root.localUpdating || !!(root.daemonState && root.daemonState.updating === true)
    readonly property int fallbackPanelHeight: 36
    readonly property bool showIcons: !(root.daemonState && root.daemonState.settings && root.daemonState.settings.showIcons === false)
    readonly property bool togglVisible: !!(root.daemonState && root.daemonState.settings && root.daemonState.settings.showToggl === true)
    readonly property bool jiraVisible: {
        if (!root.daemonState || !root.daemonState.settings || !root.daemonState.settings.showJira)
            return false
        var s = root.daemonState.settings
        return !!((s.jiraUrl && s.jiraEmail && s.jiraApiTokenConfigured && s.jiraProjectKey) ||
            (root.daemonState.jira && root.daemonState.jira.usage))
    }
    readonly property var accountTilesModel: {
        if (!root.daemonState || !root.daemonState.accounts || !root.daemonState.settings)
            return [{
                index: -1,
                service: "claude",
                width: 170,
                bars: [{ value: 0, color: Style.green, centerText: "|" }],
                errorText: ""
            }]
        var out = []
        for (var i = 0; i < root.daemonState.accounts.length; i++) {
            var account = root.daemonState.accounts[i]
            if (account.service === "claude" && !root.daemonState.settings.showClaude)
                continue
            if (account.service === "codex" && !root.daemonState.settings.showCodex)
                continue
            if (account.service === "antigravity" && root.daemonState.settings.showAntigravity === false)
                continue
            var hidden = root.daemonState.settings.hiddenLimits || []
            var visibleLimits = account.usage && account.usage.limits ? account.usage.limits.filter(function(l) {
                return hidden.indexOf(l.label) < 0
            }) : []
            var bars = []
            var showText = visibleLimits.length <= 4
            if (visibleLimits.length === 0) {
                bars = [{
                    value: account.lastError ? 100 : 0,
                    color: account.lastError ? Style.maroon : Style.green,
                    centerText: account.lastError ? "Error" : (!account.usage ? "|" : "—")
                }]
            } else {
                for (var j = 0; j < visibleLimits.length; j++) {
                    bars.push({
                        value: visibleLimits[j].utilization,
                        color: Format.barColor(visibleLimits[j].utilization),
                        leftText: showText ? Math.round(visibleLimits[j].utilization) + "%" : "",
                        rightText: showText && Format.hasValidReset(visibleLimits[j].resetsAt) ? Format.resetTime(visibleLimits[j].resetsAt) : ""
                    })
                }
            }
            out.push({
                index: i,
                service: account.service,
                width: account.service === "codex"
                    ? (root.daemonState.settings.codexWidth || 170)
                    : account.service === "antigravity"
                        ? (root.daemonState.settings.antigravityWidth || 170)
                        : (root.daemonState.settings.claudeWidth || 170),
                bars: bars,
                errorText: account.lastError || ""
            })
        }
        if (out.length === 0 && !root.togglVisible && !root.jiraVisible) {
            out.push({
                index: -1,
                service: "claude",
                width: 170,
                bars: [{ value: 0, color: Style.green, centerText: "Setup" }],
                errorText: ""
            })
        }
        return out
    }
    readonly property var togglBarsModel: {
        var service = root.daemonState ? root.daemonState.toggl : null
        var usage = service ? service.usage : null
        if (!usage) {
            var label = service && service.lastError
                ? (service.lastError.toLowerCase().indexOf("rate limit") >= 0 ? "Rate limit" : "Toggl error")
                : "Toggl"
            return [{ value: service && service.lastError ? 100 : 0, color: service && service.lastError ? Style.maroon : Style.green, centerText: label }]
        }

        var earned = Number(usage.earnedCzk || 0)
        var target = Number(usage.targetCzk || 0)
        var monthlyPct = target > 0 ? Math.min(100, earned / target * 100) : 0
        var dailyTarget = togglRequiredHoursPerDay(usage)
        var today = togglTodayHours(usage)
        var todayPct = dailyTarget > 0 ? Math.min(100, today / dailyTarget * 100) : 0
        var incognito = root.daemonState && root.daemonState.settings && root.daemonState.settings.incognitoMode === true
        return [
            {
                value: monthlyPct,
                color: target > 0 && earned >= target ? Style.blue : Style.green,
                leftText: Math.round(monthlyPct) + "%",
                rightText: target > 0 ? Format.shortCzk(earned, incognito) + "/" + Format.shortCzk(target, incognito) : Format.shortCzk(earned, incognito)
            },
            {
                value: todayPct,
                color: today >= dailyTarget ? Style.blue : today >= dailyTarget * 0.5 ? Style.green : Style.orange,
                leftText: today.toFixed(1).replace(".0", "") + "h",
                rightText: "need " + dailyTarget.toFixed(1).replace(".0", "") + "h"
            }
        ]
    }
    readonly property int panelWidth: {
        if (!root.daemonState || !root.daemonState.settings)
            return 170
        var total = 0
        var tiles = root.accountTilesModel
        for (var i = 0; i < tiles.length; i++)
            total += Number(tiles[i].width || 0)
        if (root.togglVisible)
            total += Number(root.daemonState.settings.togglWidth || 170)
        if (root.jiraVisible)
            total += Number(root.daemonState.settings.jiraWidth || 170)
        return Math.max(1, total)
    }

    width: panelWidth
    implicitWidth: panelWidth
    implicitHeight: fallbackPanelHeight
    Layout.minimumWidth: panelWidth
    Layout.preferredWidth: panelWidth
    Layout.maximumWidth: panelWidth
    Layout.minimumHeight: 24
    Layout.preferredHeight: fallbackPanelHeight
    Layout.fillHeight: true
    Plasmoid.status: panelWidth > 1 ? PlasmaCore.Types.ActiveStatus : PlasmaCore.Types.PassiveStatus
    Plasmoid.contextualActions: [
        PlasmaCore.Action {
            text: i18n("Incognito mode")
            icon.name: "view-private"
            checkable: true
            checked: root.daemonState && root.daemonState.settings ? root.daemonState.settings.incognitoMode : false
            onTriggered: toggleIncognito()
        },
        PlasmaCore.Action {
            text: i18n("Refresh Toggl")
            icon.name: "view-refresh"
            enabled: root.togglVisible
            onTriggered: Api.refresh("toggl", pollState)
        },
        PlasmaCore.Action {
            text: root.isUpdating ? i18n("Aktualizuji…") : i18n("Aktualizovat")
            icon.name: "system-software-update"
            enabled: !root.isUpdating
            onTriggered: startUpdate()
        }
    ]
    preferredRepresentation: fullRepresentation
    fullRepresentation: Item {
        id: compactRoot
        width: root.panelWidth
        height: root.height > 0 ? root.height : root.fallbackPanelHeight
        implicitWidth: root.panelWidth
        implicitHeight: root.fallbackPanelHeight
        Layout.minimumWidth: root.panelWidth
        Layout.preferredWidth: root.panelWidth
        Layout.maximumWidth: root.panelWidth
        Layout.minimumHeight: 24
        Layout.preferredHeight: root.fallbackPanelHeight
        Layout.fillHeight: true

        Row {
            id: row
            width: root.panelWidth
            height: compactRoot.height
            spacing: 0
            opacity: root.isUpdating ? 0.22 : 1.0
            enabled: !root.isUpdating

            Repeater {
                model: root.accountTilesModel
                delegate: ServiceTile {
                    showIcon: root.showIcons
                    tileWidth: modelData.width
                    iconSource: modelData.service === "codex"
                        ? "../images/codex-logo.png"
                        : modelData.service === "antigravity"
                            ? "../images/antigravity-logo.png"
                            : "../images/claude-logo.png"
                    bars: modelData.bars
                    errorText: modelData.errorText
                    onHovered: function(tile) {
                        root.activeTile = tile
                        root.activeKind = "account"
                        root.activeIndex = modelData.index
                        popupLoader.sourceComponent = accountPopupComponent
                        popup.showFor(tile)
                    }
                    onUnhovered: function(tile) { popup.requestClose(tile) }
                    onForceRefresh: Api.refresh(modelData.service, pollState)
                }
            }

            ServiceTile {
                visible: root.togglVisible
                showIcon: root.showIcons
                tileWidth: root.daemonState && root.daemonState.settings ? root.daemonState.settings.togglWidth : 170
                iconSource: "../images/toggl-logo.png"
                bars: root.togglBarsModel
                errorText: root.daemonState && root.daemonState.toggl && !root.daemonState.toggl.usage ? root.daemonState.toggl.lastError || "" : ""
                onHovered: function(tile) {
                    root.activeTile = tile
                    root.activeKind = "toggl"
                    popupLoader.sourceComponent = togglPopupComponent
                    popup.showFor(tile)
                }
                onUnhovered: function(tile) { popup.requestClose(tile) }
                onForceRefresh: Api.refresh("toggl", pollState)
            }

            JiraTile {
                visible: root.jiraVisible
                showIcon: root.showIcons
                tileWidth: root.daemonState && root.daemonState.settings ? root.daemonState.settings.jiraWidth : 170
                data: root.daemonState && root.daemonState.jira ? root.daemonState.jira.usage : null
                errorText: root.daemonState && root.daemonState.jira ? root.daemonState.jira.lastError || "" : ""
                onHovered: function(tile) {
                    root.activeTile = tile
                    root.activeKind = "jira"
                    popupLoader.sourceComponent = jiraPopupComponent
                    popup.showFor(tile)
                }
                onUnhovered: function(tile) { popup.requestClose(tile) }
                onForceRefresh: Api.refresh("jira", pollState)
            }
        }

        Rectangle {
            id: updateOverlay
            anchors.fill: parent
            visible: root.isUpdating
            color: "#BF1C1C1C"
            radius: 4

            Row {
                anchors.centerIn: parent
                spacing: 6

                Item {
                    width: 16
                    height: 16
                    anchors.verticalCenter: parent.verticalCenter

                    Canvas {
                        id: spinnerCanvas
                        anchors.fill: parent
                        antialiasing: true
                        onVisibleChanged: if (visible) requestPaint()
                        Component.onCompleted: requestPaint()
                        onPaint: {
                            var ctx = getContext("2d")
                            ctx.reset()
                            var cx = width / 2
                            var cy = height / 2
                            var r = Math.min(cx, cy) - 2
                            ctx.lineWidth = 2.2
                            ctx.lineCap = "round"
                            ctx.strokeStyle = "#44FFFFFF"
                            ctx.beginPath()
                            ctx.arc(cx, cy, r, 0, Math.PI * 2)
                            ctx.stroke()
                            ctx.strokeStyle = Style.blue
                            ctx.beginPath()
                            ctx.arc(cx, cy, r, -Math.PI / 2, -Math.PI / 2 + Math.PI * 1.35)
                            ctx.stroke()
                        }

                        RotationAnimator {
                            target: spinnerCanvas
                            from: 0
                            to: 360
                            duration: 900
                            loops: Animation.Infinite
                            running: root.isUpdating
                        }
                    }
                }

                Text {
                    visible: compactRoot.width >= 96
                    anchors.verticalCenter: parent.verticalCenter
                    text: i18n("Aktualizuji…")
                    color: Style.text
                    font.pixelSize: 10
                    font.bold: true
                    elide: Text.ElideRight
                }
            }
        }

        Connections {
            target: root
            function onIsUpdatingChanged() {
                if (root.isUpdating)
                    popup.close()
            }
        }

        PopupShell {
            id: popup
            panelLocation: Plasmoid.location
            content: [
                Loader {
                    id: popupLoader
                    width: 260
                }
            ]
        }
    }

    Timer {
        interval: root.isUpdating ? 1000 : 15000
        running: true
        repeat: true
        onTriggered: pollState()
    }

    Component.onCompleted: {
        settingsListener = function(savedSettings) {
            if (savedSettings && root.daemonState) {
                root.daemonState = Object.assign({}, root.daemonState, { settings: savedSettings })
            }
            pollState()
        }
        Api.addSettingsListener(settingsListener)
        pollState()
    }

    Component.onDestruction: {
        if (settingsListener)
            Api.removeSettingsListener(settingsListener)
    }

    Notification {
        id: updateNotification
        componentName: "eu.zrnik.ai-usage-widget"
        eventId: "update"
        title: i18n("AI Usage Widget")
    }

    Component {
        id: accountPopupComponent
        ClaudeCodexPopup {
            account: root.daemonState && root.daemonState.accounts && root.activeIndex >= 0 && root.activeIndex < root.daemonState.accounts.length
                ? root.daemonState.accounts[root.activeIndex]
                : null
            daemonState: root.daemonState
        }
    }

    Component {
        id: togglPopupComponent
        TogglPopup {
            service: root.daemonState ? root.daemonState.toggl : null
            daemonState: root.daemonState
        }
    }

    Component {
        id: jiraPopupComponent
        JiraPopup {
            service: root.daemonState ? root.daemonState.jira : null
            daemonState: root.daemonState
        }
    }

    function pollState() {
        Api.loadState(function(data, error) {
            if (data) {
                var daemonRestarted = root.updateBaselineStartedAt !== "" && data.startedAt && String(data.startedAt) !== root.updateBaselineStartedAt
                if (data.updating === true)
                    root.sawDaemonUpdating = true
                root.daemonState = data
                if (root.localUpdating && data.updating !== true && (daemonRestarted || root.sawDaemonUpdating)) {
                    root.localUpdating = false
                    root.sawDaemonUpdating = false
                    root.updateBaselineStartedAt = ""
                    if (data.updateError) {
                        updateNotification.text = i18n("Aktualizace selhala: %1", data.updateError)
                        updateNotification.sendEvent()
                    } else if (daemonRestarted) {
                        updateNotification.text = i18n("Aktualizace dokončena (v%1).", data.version || "")
                        updateNotification.sendEvent()
                    }
                }
            }
        })
    }

    function toggleIncognito() {
        if (!root.daemonState || !root.daemonState.settings)
            return
        var next = JSON.parse(JSON.stringify(root.daemonState.settings))
        next.incognitoMode = !next.incognitoMode
        root.daemonState = Object.assign({}, root.daemonState, { settings: next })
        Api.saveSettings(next, function(data, error) {
            if (data && root.daemonState)
                root.daemonState = Object.assign({}, root.daemonState, { settings: data })
            pollState()
        })
    }

    function startUpdate() {
        if (root.isUpdating)
            return
        root.updateBaselineStartedAt = root.daemonState && root.daemonState.startedAt ? String(root.daemonState.startedAt) : ""
        root.sawDaemonUpdating = false
        root.localUpdating = true
        updateNotification.text = i18n("Stahuji a instaluji aktualizaci…")
        updateNotification.sendEvent()
        Api.update(function(data, error) {
            if (error) {
                root.localUpdating = false
                root.sawDaemonUpdating = false
                root.updateBaselineStartedAt = ""
                updateNotification.text = i18n("Aktualizaci se nepodařilo spustit: %1", error)
                updateNotification.sendEvent()
                return
            }
            root.sawDaemonUpdating = true
            updateNotification.text = i18n("Aktualizace běží. Pokud se zobrazí výzva, potvrď oprávnění.")
            updateNotification.sendEvent()
            pollState()
        })
    }

    function togglTodayHours(usage) {
        if (!usage || !usage.dailyBreakdown)
            return 0
        var today = new Date().toDateString()
        for (var i = 0; i < usage.dailyBreakdown.length; i++) {
            if (new Date(usage.dailyBreakdown[i].date).toDateString() === today)
                return Number(usage.dailyBreakdown[i].hours || 0)
        }
        return 0
    }

    function togglRequiredHoursPerDay(usage) {
        if (!usage || Number(usage.targetCzk || 0) <= 0)
            return 8
        var remaining = Math.max(0, Number(usage.targetCzk || 0) - Number(usage.earnedCzk || 0))
        var monthStart = new Date(usage.monthStart)
        var monthEnd = new Date(usage.monthResetsAt)
        var workdays = 0
        for (var d = new Date(monthStart); d < monthEnd; d.setDate(d.getDate() + 1)) {
            if (d.getDay() !== 0 && d.getDay() !== 6)
                workdays++
        }
        var impliedRate = workdays > 0 ? Number(usage.targetCzk || 0) / (workdays * 8.0) : 0
        var remainingDays = 0
        for (var r = new Date(); r < monthEnd; r.setDate(r.getDate() + 1)) {
            if (r.getDay() !== 0 && r.getDay() !== 6)
                remainingDays++
        }
        return impliedRate > 0 && remainingDays > 0 ? remaining / (impliedRate * remainingDays) : 8
    }
}
