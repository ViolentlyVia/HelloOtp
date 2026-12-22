import QtQuick
import QtQuick.Layouts
import QtQuick.Controls as QQC2
import org.kde.plasma.components as PlasmaComponents3
import org.kde.kirigami as Kirigami

// One account: its names on the left, the current code and a countdown ring on the right.
Item {
    id: row

    required property string accountId
    required property string title
    required property string subtitle
    required property string code
    required property int period
    property double now: Date.now()

    signal copyRequested(string accountId)

    readonly property double periodMs: Math.max(1, period) * 1000
    readonly property double leftMs: periodMs - (now % periodMs)
    readonly property bool expiring: leftMs <= 5000

    implicitHeight: content.implicitHeight + Kirigami.Units.smallSpacing * 2

    Rectangle {
        anchors.fill: parent
        radius: Kirigami.Units.smallSpacing
        color: Kirigami.Theme.highlightColor
        opacity: mouse.pressed ? 0.35 : mouse.containsMouse ? 0.2 : 0
    }

    RowLayout {
        id: content
        anchors.fill: parent
        anchors.leftMargin: Kirigami.Units.smallSpacing * 2
        anchors.rightMargin: Kirigami.Units.smallSpacing * 2
        spacing: Kirigami.Units.largeSpacing

        ColumnLayout {
            Layout.fillWidth: true
            spacing: 0

            PlasmaComponents3.Label {
                Layout.fillWidth: true
                text: row.title
                font.weight: Font.DemiBold
                elide: Text.ElideRight
            }
            PlasmaComponents3.Label {
                Layout.fillWidth: true
                visible: row.subtitle.length > 0
                text: row.subtitle
                font: Kirigami.Theme.smallFont
                opacity: 0.7
                elide: Text.ElideRight
            }
        }

        PlasmaComponents3.Label {
            text: row.code.length === 8 ? row.code.slice(0, 4) + " " + row.code.slice(4)
                : row.code.length === 6 ? row.code.slice(0, 3) + " " + row.code.slice(3) : row.code
            font.family: Kirigami.Theme.fixedWidthFont.family
            font.pointSize: Kirigami.Theme.defaultFont.pointSize * 1.45
            color: row.expiring ? Kirigami.Theme.neutralTextColor : Kirigami.Theme.textColor
        }

        Ring {
            Layout.preferredWidth: Kirigami.Units.iconSizes.small
            Layout.preferredHeight: Kirigami.Units.iconSizes.small
            thickness: 2.5
            fraction: row.leftMs / row.periodMs
            color: row.expiring ? Kirigami.Theme.neutralTextColor : Kirigami.Theme.highlightColor
        }
    }

    MouseArea {
        id: mouse
        anchors.fill: parent
        hoverEnabled: true
        cursorShape: Qt.PointingHandCursor
        onClicked: row.copyRequested(row.accountId)
    }

    QQC2.ToolTip.text: "Click to copy"
    QQC2.ToolTip.visible: mouse.containsMouse
    QQC2.ToolTip.delay: Kirigami.Units.toolTipDelay
}
