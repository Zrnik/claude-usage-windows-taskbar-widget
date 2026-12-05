pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import "../code/api.js" as Api

ScrollView {
    id: root

    property var pairing: null
    property var invitation: null
    property string refreshError: ""
    property string operationError: ""
    property bool refreshPending: false
    property bool operationPending: false
    property double now: 0
    readonly property string tailscaleAddress: pairing ? pairing.tailscaleAddress || "" : ""
    readonly property string selectedAddress: mode.currentValue === "tailscale"
        ? tailscaleAddress : directAddress.editText.trim()
    readonly property bool inviteExpired: !!invitation && now >= Date.parse(invitation.expiresAt)

    padding: 12
    contentWidth: availableWidth

    function validIpv4(address) {
        return /^(0|[1-9]\d{0,2})(\.(0|[1-9]\d{0,2})){3}$/.test(address)
            && address.split(".").every(function(octet) { return Number(octet) <= 255 })
    }

    function refresh() {
        if (refreshPending || operationPending)
            return

        refreshPending = true
        Api.request("GET", "/mobile/pairing", null, function(data, error) {
            if (!root)
                return
            root.refreshPending = false
            if (root.operationPending)
                return
            root.refreshError = error || ""
            if (!data || JSON.stringify(root.pairing) === JSON.stringify(data))
                return
            if (JSON.stringify(directAddress.model) !== JSON.stringify(data.directAddresses)) {
                var previousAddress = directAddress.editText
                directAddress.model = data.directAddresses
                if (previousAddress)
                    directAddress.editText = previousAddress
            }
            root.pairing = data
        })
    }

    function createInvitation() {
        operationError = ""
        operationPending = true
        var body = { mode: mode.currentValue, address: selectedAddress }
        Api.request("POST", "/mobile/pairing/invitations", body, function(data, error) {
            if (!root)
                return
            root.operationPending = false
            if (error) {
                root.operationError = i18n("Could not create pairing code. %1", error)
                return
            }
            root.now = Date.now()
            root.invitation = data
            if (root.visible)
                root.refresh()
        })
    }

    function revokeDevice(id) {
        operationError = ""
        operationPending = true
        Api.request("DELETE", "/mobile/pairing/devices/" + encodeURIComponent(id), null, function(data, error) {
            if (!root)
                return
            root.operationPending = false
            if (error) {
                root.operationError = i18n("Could not revoke access. %1", error)
                return
            }
            if (root.visible)
                root.refresh()
        })
    }

    Timer {
        running: root.visible
        repeat: true
        triggeredOnStart: true
        interval: 2000
        onTriggered: {
            root.now = Date.now()
            root.refresh()
        }
    }

    ColumnLayout {
        width: root.availableWidth
        spacing: 12

        GroupBox {
            title: i18n("Pair a phone")
            Layout.fillWidth: true

            ColumnLayout {
                width: parent.width
                enabled: root.pairing !== null && !root.operationPending

                RowLayout {
                    Layout.fillWidth: true
                    Label { text: i18n("Connection") }
                    ComboBox {
                        id: mode
                        Accessible.name: i18n("Connection")
                        textRole: "label"
                        valueRole: "value"
                        model: [
                            { label: i18n("Tailscale"), value: "tailscale" },
                            { label: i18n("Direct IP"), value: "direct" }
                        ]
                    }
                }

                Label {
                    Layout.fillWidth: true
                    visible: root.pairing !== null && mode.currentValue === "tailscale"
                    text: root.tailscaleAddress
                        ? i18n("Tailscale address %1", root.tailscaleAddress)
                        : i18n("No Tailscale IPv4 address found. Connect Tailscale or select Direct IP.")
                    textFormat: Text.PlainText
                    wrapMode: Text.Wrap
                }

                ColumnLayout {
                    Layout.fillWidth: true
                    visible: mode.currentValue === "direct"
                    Label { text: i18n("Direct IPv4 address") }
                    ComboBox {
                        id: directAddress
                        Accessible.name: i18n("Direct IPv4 address")
                        Layout.fillWidth: true
                        editable: true
                        inputMethodHints: Qt.ImhPreferNumbers
                        model: []
                    }
                    Label {
                        Layout.fillWidth: true
                        text: i18n("Select or enter an IPv4 address your phone can reach. If connecting over the internet, forward TCP port 43197 to this computer.")
                        wrapMode: Text.Wrap
                    }
                }

                Button {
                    text: i18n("Create pairing code")
                    enabled: root.validIpv4(root.selectedAddress)
                    onClicked: root.createInvitation()
                }
            }
        }

        ColumnLayout {
            Layout.fillWidth: true
            visible: root.invitation !== null

            Label {
                Layout.fillWidth: true
                text: root.inviteExpired ? i18n("Pairing code expired.")
                    : i18n("Scan this code in the Android app.")
                wrapMode: Text.Wrap
            }
            Image {
                Layout.alignment: Qt.AlignHCenter
                Layout.preferredWidth: Math.min(256, root.availableWidth)
                Layout.preferredHeight: Layout.preferredWidth
                visible: root.invitation !== null && !root.inviteExpired
                source: visible ? "data:image/png;base64," + root.invitation.qrPngBase64 : ""
                cache: false
                fillMode: Image.PreserveAspectFit
                smooth: false
            }
            Label {
                Layout.fillWidth: true
                visible: root.invitation !== null && !root.inviteExpired
                text: visible ? root.invitation.endpoint : ""
                textFormat: Text.PlainText
                wrapMode: Text.Wrap
            }
            Label {
                Layout.fillWidth: true
                visible: root.invitation !== null && !root.inviteExpired
                text: visible ? i18n("Expires at %1", Qt.formatTime(new Date(root.invitation.expiresAt), Qt.DefaultLocaleShortDate)) : ""
            }
        }

        GroupBox {
            title: i18n("Paired devices")
            Layout.fillWidth: true
            visible: root.pairing !== null

            ColumnLayout {
                width: parent.width

                Label {
                    text: i18n("No paired devices")
                    visible: devices.count === 0
                }

                Repeater {
                    id: devices
                    model: root.pairing ? root.pairing.devices : []
                    delegate: RowLayout {
                        id: deviceRow
                        required property var modelData
                        Layout.fillWidth: true

                        Label {
                            Layout.fillWidth: true
                            text: deviceRow.modelData.name
                            textFormat: Text.PlainText
                            elide: Text.ElideRight
                        }
                        Label {
                            text: deviceRow.modelData.mode === "tailscale" ? i18n("Tailscale") : i18n("Direct IP")
                        }
                        Button {
                            text: i18n("Revoke access")
                            enabled: !root.operationPending
                            onClicked: {
                                confirmRevoke.deviceId = deviceRow.modelData.id
                                confirmRevoke.deviceName = deviceRow.modelData.name
                                confirmRevoke.open()
                            }
                        }
                    }
                }
            }
        }

        Label {
            Layout.fillWidth: true
            visible: root.operationError.length > 0
            text: root.operationError
            textFormat: Text.PlainText
            wrapMode: Text.Wrap
        }
        Label {
            Layout.fillWidth: true
            visible: root.refreshError.length > 0
            text: i18n("Could not load mobile pairing. %1", root.refreshError)
            textFormat: Text.PlainText
            wrapMode: Text.Wrap
        }
    }

    Dialog {
        id: confirmRevoke
        property string deviceId: ""
        property string deviceName: ""
        anchors.centerIn: Overlay.overlay
        width: Math.min(350, root.width)
        title: i18n("Revoke device access?")
        modal: true
        standardButtons: Dialog.Ok | Dialog.Cancel
        onAccepted: root.revokeDevice(deviceId)

        Label {
            text: i18n("%1 will need to pair again to see usage.", confirmRevoke.deviceName)
            textFormat: Text.PlainText
            wrapMode: Text.Wrap
        }
    }
}
