import QtQuick

Item {
    id: root
    property real value: 0
    property color fillColor: Style.green
    property string leftText: ""
    property string centerText: ""
    property string rightText: ""
    property int radius: 3
    property int fontSize: 9
    readonly property string displayText: {
        if (root.leftText !== "" && root.rightText !== "")
            return root.leftText + "  " + root.rightText
        if (root.leftText !== "")
            return root.leftText
        if (root.rightText !== "")
            return root.rightText
        return root.centerText
    }

    height: 12
    clip: true

    Rectangle {
        anchors.fill: parent
        color: Style.track
        radius: root.radius
    }

    Rectangle {
        anchors.left: parent.left
        anchors.top: parent.top
        anchors.bottom: parent.bottom
        width: Math.max(0, Math.min(parent.width, parent.width * Math.min(root.value, 100) / 100))
        color: root.fillColor
        radius: root.radius
    }

    Text {
        anchors.fill: parent
        anchors.leftMargin: 4
        anchors.rightMargin: 4
        visible: root.displayText !== ""
        text: root.displayText
        color: Style.text
        font.pixelSize: root.fontSize
        horizontalAlignment: Text.AlignHCenter
        verticalAlignment: Text.AlignVCenter
        elide: Text.ElideRight
        minimumPixelSize: 5
        fontSizeMode: Text.HorizontalFit
    }
}
