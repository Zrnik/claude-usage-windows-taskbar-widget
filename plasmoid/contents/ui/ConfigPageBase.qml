import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import "../code/api.js" as Api

ScrollView {
    id: root
    property var daemonState: null
    property var settings: daemonState ? daemonState.settings : null
    property int cfg_daemonPort: 43175
    property int cfg_daemonPortDefault: 43175
    property string title: ""
    signal loaded()

    padding: 12
    contentWidth: availableWidth

    Component.onCompleted: reload()

    function reload() {
        Api.loadState(function(data, error) {
            if (data) {
                root.daemonState = data
                root.loaded()
            }
        })
    }

    function cloneSettings() {
        return settings ? JSON.parse(JSON.stringify(settings)) : null
    }

    function applySavedSettings(data) {
        if (data && root.daemonState)
            root.daemonState = Object.assign({}, root.daemonState, { settings: data })
    }

    function updateSettings(mutator, callback) {
        var next = cloneSettings()
        if (!next) {
            if (callback)
                callback(null, "Settings not loaded")
            return
        }
        mutator(next)
        root.daemonState = Object.assign({}, root.daemonState, { settings: next })
        Api.saveSettings(next, function(data, error) {
            if (data)
                applySavedSettings(data)
            else
                reload()
            if (callback)
                callback(data, error)
        })
    }

    function save(callback) {
        var snapshot = cloneSettings()
        if (!snapshot) {
            if (callback)
                callback(null, "Settings not loaded")
            return
        }
        Api.saveSettings(snapshot, function(data, error) {
            if (data)
                applySavedSettings(data)
            else
                reload()
            if (callback)
                callback(data, error)
        })
    }
}
