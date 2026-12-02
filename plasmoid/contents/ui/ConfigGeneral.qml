import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

ConfigPageBase {
    id: root

    component WidthSpinBox: SpinBox {
        id: spin
        property string settingKey: ""
        from: 24
        to: 600
        stepSize: 5
        editable: true
        value: root.settings && spin.settingKey && root.settings[spin.settingKey] ? root.settings[spin.settingKey] : 170

        function commitValue(nextValue) {
            var clamped = Math.max(spin.from, Math.min(spin.to, Math.round(nextValue)))
            if (!root.settings || !spin.settingKey || root.settings[spin.settingKey] === clamped)
                return
            root.updateSettings(function(copy) { copy[spin.settingKey] = clamped })
        }

        function commitText() {
            var input = spin.contentItem
            if (!input || input.text === undefined)
                return
            var parsed = parseInt(String(input.text).trim(), 10)
            if (!isNaN(parsed))
                spin.commitValue(parsed)
        }

        onValueModified: commitValue(value)

        Connections {
            target: spin.contentItem
            ignoreUnknownSignals: true
            function onEditingFinished() {
                spin.commitText()
            }
        }
    }

    function saveConfig() {
        claudeWidthSpin.commitText()
        codexWidthSpin.commitText()
        antigravityWidthSpin.commitText()
        togglWidthSpin.commitText()
        jiraWidthSpin.commitText()
    }

    ColumnLayout {
        width: root.availableWidth
        spacing: 12
        enabled: root.settings !== null

        GroupBox {
            title: i18n("Show sections")
            Layout.fillWidth: true
            GridLayout {
                columns: 3
                anchors.fill: parent

                CheckBox { text: "Claude"; checked: root.settings ? root.settings.showClaude : false; onToggled: root.updateSettings(function(copy) { copy.showClaude = checked }) }
                WidthSpinBox { id: claudeWidthSpin; settingKey: "claudeWidth" }
                Label { text: i18n("Width") }

                CheckBox { text: "Codex"; checked: root.settings ? root.settings.showCodex : false; onToggled: root.updateSettings(function(copy) { copy.showCodex = checked }) }
                WidthSpinBox { id: codexWidthSpin; settingKey: "codexWidth" }
                Label { text: i18n("Width") }

                CheckBox { text: "Antigravity"; checked: root.settings ? root.settings.showAntigravity !== false : false; onToggled: root.updateSettings(function(copy) { copy.showAntigravity = checked }) }
                WidthSpinBox { id: antigravityWidthSpin; settingKey: "antigravityWidth" }
                Label { text: i18n("Width") }

                CheckBox { text: "Toggl Track"; checked: root.settings ? root.settings.showToggl : false; onToggled: root.updateSettings(function(copy) { copy.showToggl = checked }) }
                WidthSpinBox { id: togglWidthSpin; settingKey: "togglWidth" }
                Label { text: i18n("Width") }

                CheckBox { text: "JIRA"; checked: root.settings ? root.settings.showJira : false; onToggled: root.updateSettings(function(copy) { copy.showJira = checked }) }
                WidthSpinBox { id: jiraWidthSpin; settingKey: "jiraWidth" }
                Label { text: i18n("Width") }
            }
        }

        GroupBox {
            title: i18n("Behavior")
            Layout.fillWidth: true
            ColumnLayout {
                anchors.fill: parent
                CheckBox {
                    text: i18n("Show icons")
                    checked: root.settings ? root.settings.showIcons !== false : true
                    onToggled: root.updateSettings(function(copy) { copy.showIcons = checked })
                }
                CheckBox {
                    text: i18n("Threshold notifications (75%, 90%)")
                    checked: root.settings ? root.settings.notificationsEnabled : false
                    onToggled: root.updateSettings(function(copy) { copy.notificationsEnabled = checked })
                }
                CheckBox {
                    text: i18n("Notify on limit reset")
                    checked: root.settings ? root.settings.notifyOnReset : false
                    onToggled: root.updateSettings(function(copy) { copy.notifyOnReset = checked })
                }
                CheckBox {
                    text: i18n("Incognito mode")
                    checked: root.settings ? root.settings.incognitoMode : false
                    onToggled: root.updateSettings(function(copy) { copy.incognitoMode = checked })
                }
            }
        }
    }
}
